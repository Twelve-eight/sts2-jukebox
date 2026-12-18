using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.TestSupport;
using SpireJukebox.Audio;
using SpireJukebox.Core;

namespace SpireJukebox.Patches;

/// <summary>
/// Harmony observers & volume hooks on NAudioManager, NRunMusicController (including UpdateCustomTrack /
/// UpdateMusicParameter / UpdateTrack / TriggerEliteSecondPhase for dynamic boss & room phase tracking),
/// and optional zero-dependency reflection hooks on BaseLib.Audio.ModAudio (PlaySound + UpdateVolumes)
/// and BaseLib.Utils.FmodAudio (PlayMusic).
/// </summary>
internal static class AudioMonitorPatches
{
    private static readonly FieldInfo? RunMusicCurrentTrackField =
        AccessTools.Field(typeof(NRunMusicController), "_currentTrack");

    private static PropertyInfo? _modSoundFileProp;
    private static PropertyInfo? _modSoundTypeProp;
    private static bool _baseLibHookInstalled;
    private static bool _baseLibFmodHookInstalled;

    internal static void InstallAll(Harmony harmony)
    {
        foreach (var patchType in new[]
                 {
                     typeof(NAudioPlayMusicPatch),
                     typeof(NAudioPlayLoopMusicPatch),
                     typeof(NAudioPlayOneShotGameOverPatch),
                     typeof(NAudioStopLoopMusicPatch),
                     typeof(NAudioStopMusicPatch),
                     typeof(NAudioSetBgmVolPatch),
                     typeof(NAudioSetMasterVolPatch),
                     typeof(NAudioUpdateMusicParamPatch),
                     typeof(RunMusicUpdateMusicPatch),
                     typeof(RunMusicPlayCustomPatch),
                     typeof(RunMusicUpdateCustomTrackPatch),
                     typeof(RunMusicUpdateMusicParamPatch),
                     typeof(RunMusicUpdateTrackParamPatch),
                     typeof(RunMusicTriggerEliteSecondPhasePatch),
                     typeof(RunMusicToggleMerchantTrackPatch),
                     typeof(RunMusicStopCustomPatch),
                     typeof(RunMusicStopMusicPatch)
                 })
        {
            try
            {
                harmony.CreateClassProcessor(patchType).Patch();
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] Harmony patch failed for {patchType.Name}: {ex.Message}");
            }
        }

        TryInstallOptionalBaseLibHook(harmony);
        TryInstallOptionalBaseLibFmodAudioHook(harmony);
    }

    internal static void TryInstallOptionalBaseLibHook(Harmony harmony)
    {
        if (_baseLibHookInstalled)
            return;

        try
        {
            var modAudioType = AccessTools.TypeByName("BaseLib.Audio.ModAudio");
            if (modAudioType == null)
                return;

            var activeMusicField = modAudioType.GetField("_activeMusic", BindingFlags.NonPublic | BindingFlags.Static);
            var volumeModDbField = modAudioType.GetField("VolumeModDb", BindingFlags.Public | BindingFlags.Static);
            var extType = AccessTools.TypeByName("BaseLib.Extensions.AudioStreamPlayerExtensions");
            var currentTweenField = extType?.GetField("CurrentTween", BindingFlags.Public | BindingFlags.Static);
            SpireJukeboxRuntime.GameAudioBridge?.SetBaseLibReflectionFields(activeMusicField, volumeModDbField, currentTweenField);

            var playSoundMethod = modAudioType
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "PlaySound" && m.GetParameters().Length >= 1);

            if (playSoundMethod != null)
            {
                var modSoundType = playSoundMethod.GetParameters()[0].ParameterType;
                _modSoundFileProp = modSoundType.GetProperty("File", BindingFlags.Public | BindingFlags.Instance);
                _modSoundTypeProp = modSoundType.GetProperty("SoundType", BindingFlags.Public | BindingFlags.Instance);

                var playPostfix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(BaseLibPlaySoundPostfix));
                if (playPostfix != null)
                {
                    harmony.Patch(playSoundMethod, postfix: new HarmonyMethod(playPostfix));
                }
            }

            var updateVolumesMethod = modAudioType.GetMethod("UpdateVolumes", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
            var updatePostfix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(BaseLibUpdateVolumesPostfix));
            if (updateVolumesMethod != null && updatePostfix != null)
            {
                harmony.Patch(updateVolumesMethod, postfix: new HarmonyMethod(updatePostfix));
            }

            if (extType != null)
            {
                var fadeInMethod = extType
                    .GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "FadeIn" && m.GetParameters().Length >= 1 && m.GetParameters()[0].ParameterType == typeof(AudioStreamPlayer));
                var fadeInPostfix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(BaseLibFadeInPostfix));
                if (fadeInMethod != null && fadeInPostfix != null)
                {
                    harmony.Patch(fadeInMethod, postfix: new HarmonyMethod(fadeInPostfix));
                }
            }

            _baseLibHookInstalled = true;
            Log.Info("[SpireJukebox] Optional BaseLib.Audio.ModAudio reflection monitors (PlaySound + UpdateVolumes + FadeIn) enabled.");
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireJukebox] Optional BaseLib.Audio.ModAudio monitor skipped: {ex.Message}");
        }
    }

    private static void BaseLibPlaySoundPostfix(object? __0, object? __result)
    {
        try
        {
            if (TestMode.IsOn || __0 == null || _modSoundTypeProp == null || _modSoundFileProp == null)
                return;

            string? soundTypeName = _modSoundTypeProp.GetValue(__0)?.ToString();
            if (!string.Equals(soundTypeName, "Music", StringComparison.Ordinal))
                return;

            string? file = _modSoundFileProp.GetValue(__0) as string;
            if (string.IsNullOrWhiteSpace(file))
                return;

            if (__result is not AudioStreamPlayer player || !GodotObject.IsInstanceValid(player))
                return;

            SpireJukeboxRuntime.GameAudioBridge?.RegisterModAudioPlayer(player);
            SpireJukeboxRuntime.Controller?.OnGameTrackStarted(file, TrackSourceKind.GameModAudio);
        }
        catch
        {
            // Never disrupt BaseLib audio playback
        }
    }

    internal static void TryInstallOptionalBaseLibFmodAudioHook(Harmony harmony)
    {
        if (_baseLibFmodHookInstalled)
            return;

        try
        {
            var fmodAudioType = AccessTools.TypeByName("BaseLib.Utils.FmodAudio");
            if (fmodAudioType == null)
                return;

            var playMusicMethod = fmodAudioType
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m =>
                {
                    if (m.Name != "PlayMusic") return false;
                    var ps = m.GetParameters();
                    return ps.Length >= 1 && ps[0].ParameterType == typeof(string);
                });

            var playPostfix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(BaseLibFmodAudioPlayMusicPostfix));
            if (playMusicMethod != null && playPostfix != null)
            {
                harmony.Patch(playMusicMethod, postfix: new HarmonyMethod(playPostfix));
                _baseLibFmodHookInstalled = true;
                Log.Info("[SpireJukebox] Optional BaseLib.Utils.FmodAudio.PlayMusic reflection monitor enabled.");
            }

            var createEventMethod = fmodAudioType.GetMethod("CreateEventInstance", BindingFlags.Public | BindingFlags.Static, [typeof(string)]);
            var createEventPostfix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(BaseLibFmodCreateEventPostfix));
            if (createEventMethod != null && createEventPostfix != null)
            {
                harmony.Patch(createEventMethod, postfix: new HarmonyMethod(createEventPostfix));
            }

            var setBusVolMethod = fmodAudioType.GetMethod("SetBusVolume", BindingFlags.Public | BindingFlags.Static, [typeof(string), typeof(float)]);
            var setBusVolPrefix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(BaseLibFmodSetBusVolumePrefix));
            if (setBusVolMethod != null && setBusVolPrefix != null)
            {
                harmony.Patch(setBusVolMethod, prefix: new HarmonyMethod(setBusVolPrefix));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireJukebox] Optional BaseLib.Utils.FmodAudio monitor skipped: {ex.Message}");
        }
    }

    private static void BaseLibFmodCreateEventPostfix(string? __0, object? __result)
    {
        try
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(__0) || __result is not GodotObject ev || !GodotObject.IsInstanceValid(ev))
                return;

            if (!__0.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase)
                && __0.IndexOf("music", StringComparison.OrdinalIgnoreCase) < 0)
                return;

            SpireJukeboxRuntime.GameAudioBridge?.RegisterModFmodMusic(ev, 1f, isBusRouted: true);
            SpireJukeboxRuntime.Controller?.OnGameTrackStarted(__0, TrackSourceKind.GameModAudio);
        }
        catch
        {
            // Never disrupt BaseLib FmodAudio event creation
        }
    }

    private static void BaseLibFmodSetBusVolumePrefix(string? __0, ref float __1)
    {
        try
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(__0))
                return;

            var ctrl = SpireJukeboxRuntime.Controller;
            if (ctrl != null
                && ctrl.IsLocalAudioActive
                && string.Equals(__0, "bus:/master/music", StringComparison.OrdinalIgnoreCase))
            {
                __1 = 0f;
            }
        }
        catch
        {
            // Never disrupt BaseLib FmodAudio bus control
        }
    }

    private static void BaseLibFmodAudioPlayMusicPostfix(object?[]? __args, object? __result)
    {
        try
        {
            if (TestMode.IsOn || __result is not GodotObject sound || !GodotObject.IsInstanceValid(sound))
                return;

            string? file = __args is { Length: >= 1 } ? __args[0] as string : null;
            if (string.IsNullOrWhiteSpace(file))
                return;

            float baseVol = __args is { Length: >= 2 } && __args[1] is float f && !float.IsNaN(f) && !float.IsInfinity(f)
                ? Math.Clamp(f, 0f, JukeboxConfigData.MaxTrackVolume)
                : 1f;

            SpireJukeboxRuntime.GameAudioBridge?.RegisterModFmodMusic(sound, baseVol, isBusRouted: false);
            SpireJukeboxRuntime.Controller?.OnGameTrackStarted(file, TrackSourceKind.GameModAudio);
        }
        catch
        {
            // Never disrupt BaseLib FmodAudio playback
        }
    }

    private static void BaseLibFadeInPostfix(AudioStreamPlayer? __0)
    {
        try
        {
            if (TestMode.IsOn || __0 == null || !GodotObject.IsInstanceValid(__0))
                return;

            var ctrl = SpireJukeboxRuntime.Controller;
            if (ctrl == null)
                return;

            // Kill any FadeIn tween overwriting Jukebox mute or custom per-track volume (W29f SJ-M1)
            ctrl.OnExternalModAudioVolumesUpdated();
        }
        catch
        {
            // Never disrupt BaseLib FadeIn
        }
    }

    private static void BaseLibUpdateVolumesPostfix()
    {
        try
        {
            if (TestMode.IsOn)
                return;

            SpireJukeboxRuntime.Controller?.OnExternalModAudioVolumesUpdated();
        }
        catch
        {
            // Never disrupt BaseLib volume updates
        }
    }

    private static string? ReadRunCurrentTrack(NRunMusicController? instance)
    {
        if (instance == null || RunMusicCurrentTrackField == null)
            return null;
        try
        {
            return RunMusicCurrentTrackField.GetValue(instance) as string;
        }
        catch
        {
            return null;
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.PlayMusic), typeof(string))]
    private static class NAudioPlayMusicPatch
    {
        private static void Postfix(string music, bool __runOriginal)
        {
            // Guard against double notification when BaseLib's PlayResourcePatch redirects res:// to ModAudio.PlaySound
            if (TestMode.IsOn || !__runOriginal || string.IsNullOrWhiteSpace(music))
                return;

            try
            {
                var kind = music.StartsWith("event:/", StringComparison.OrdinalIgnoreCase)
                    ? TrackSourceKind.GameFmod
                    : TrackSourceKind.GameModAudio;
                SpireJukeboxRuntime.Controller?.OnGameTrackStarted(music, kind);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioPlayMusicPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.PlayLoop), typeof(string), typeof(bool))]
    private static class NAudioPlayLoopMusicPatch
    {
        private static void Postfix(string path)
        {
            // Only observe music events played via PlayLoop (e.g. event:/music/byrdlett_evolution_music), ignoring SFX/ambience loops.
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(path))
                return;

            if (!path.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                SpireJukeboxRuntime.Controller?.OnGameTrackStarted(path, TrackSourceKind.GameFmod);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioPlayLoopMusicPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.PlayOneShot),
        typeof(string), typeof(Dictionary<string, float>), typeof(float))]
    private static class NAudioPlayOneShotGameOverPatch
    {
        private static bool Prefix(string path, ref float volume)
        {
            if (TestMode.IsOn
                || !string.Equals(path, "event:/temp/sfx/game_over", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            try
            {
                var ctrl = SpireJukeboxRuntime.Controller;
                if (ctrl == null)
                    return true;

                if (ctrl.IsLocalAudioActive)
                    return false;

                float trackVol = ctrl.ConfigStore.GetTrackVolume(path);
                volume = Math.Clamp(volume * trackVol, 0f, JukeboxConfigData.MaxTrackVolume);
                ctrl.OnGameTrackStarted(path, TrackSourceKind.GameFmod);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioPlayOneShotGameOverPatch error: {ex.Message}");
            }

            return true;
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.StopLoop), typeof(string))]
    private static class NAudioStopLoopMusicPatch
    {
        private static void Postfix(string path)
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(path))
                return;

            if (!path.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase))
                return;

            try
            {
                var ctrl = SpireJukeboxRuntime.Controller;
                if (ctrl?.CurrentGameTrack != null
                    && string.Equals(ctrl.CurrentGameTrack.TrackId, JukeboxConfigStore.NormalizeTrackKey(path), StringComparison.Ordinal))
                {
                    ctrl.OnGameTrackStopped();
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioStopLoopMusicPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.StopMusic))]
    private static class NAudioStopMusicPatch
    {
        private static void Postfix()
        {
            if (TestMode.IsOn)
                return;

            try
            {
                SpireJukeboxRuntime.Controller?.OnGameTrackStopped();
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioStopMusicPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.SetBgmVol), typeof(float))]
    private static class NAudioSetBgmVolPatch
    {
        private static void Prefix(ref float volume)
        {
            if (TestMode.IsOn || GameAudioBridge.IsSuppressingBgmHook)
                return;

            try
            {
                var controller = SpireJukeboxRuntime.Controller;
                if (controller != null)
                {
                    volume = controller.ComputeEffectiveGameBgmVolumeForHook(volume);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioSetBgmVolPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.SetMasterVol), typeof(float))]
    private static class NAudioSetMasterVolPatch
    {
        private static void Postfix(float volume)
        {
            if (TestMode.IsOn)
                return;

            try
            {
                SpireJukeboxRuntime.Controller?.OnMasterVolumeChanged(volume);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioSetMasterVolPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NAudioManager), nameof(NAudioManager.UpdateMusicParameter), typeof(string), typeof(string))]
    private static class NAudioUpdateMusicParamPatch
    {
        private static void Postfix(string parameter, string value)
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(value))
                return;

            try
            {
                SpireJukeboxRuntime.Controller?.OnGameTrackVariantUpdated(parameter, value);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] NAudioUpdateMusicParamPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.UpdateMusic))]
    private static class RunMusicUpdateMusicPatch
    {
        private static void Postfix(NRunMusicController __instance)
        {
            if (TestMode.IsOn)
                return;

            try
            {
                string? track = ReadRunCurrentTrack(__instance);
                if (!string.IsNullOrWhiteSpace(track))
                {
                    SpireJukeboxRuntime.Controller?.OnGameTrackStarted(track, TrackSourceKind.GameFmod);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicUpdateMusicPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.PlayCustomMusic), typeof(string))]
    private static class RunMusicPlayCustomPatch
    {
        private static void Postfix(string customMusic)
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(customMusic))
                return;

            try
            {
                var kind = customMusic.StartsWith("event:/", StringComparison.OrdinalIgnoreCase)
                    ? TrackSourceKind.GameFmod
                    : TrackSourceKind.GameModAudio;
                SpireJukeboxRuntime.Controller?.OnGameTrackStarted(customMusic, kind);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicPlayCustomPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.UpdateCustomTrack), typeof(string), typeof(float))]
    private static class RunMusicUpdateCustomTrackPatch
    {
        private static void Postfix(string customTrack, float label)
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(customTrack))
                return;

            try
            {
                // UpdateCustomTrack updates the active Boss track's FMOD phase parameter without changing _currentTrack.
                SpireJukeboxRuntime.Controller?.OnGameTrackPhaseUpdated(customTrack, label);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicUpdateCustomTrackPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.UpdateMusicParameter), typeof(string), typeof(float))]
    private static class RunMusicUpdateMusicParamPatch
    {
        private static void Postfix(string label, float trackIndex)
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(label))
                return;

            try
            {
                SpireJukeboxRuntime.Controller?.OnGameTrackPhaseUpdated(label, trackIndex);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicUpdateMusicParamPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.UpdateTrack), typeof(string), typeof(float))]
    private static class RunMusicUpdateTrackParamPatch
    {
        private static void Postfix(NRunMusicController __instance, string label, float trackIndex)
        {
            if (TestMode.IsOn || string.IsNullOrWhiteSpace(label))
                return;

            try
            {
                var ctrl = SpireJukeboxRuntime.Controller;
                if (ctrl == null)
                    return;

                string? actTrack = ReadRunCurrentTrack(__instance);
                if (ctrl.CurrentGameTrack == null && !string.IsNullOrWhiteSpace(actTrack))
                {
                    ctrl.OnGameTrackStarted(actTrack, TrackSourceKind.GameFmod);
                }

                // Only apply Act-level Progress parameters when the active track is the Act's regular track (not a Boss track).
                ctrl.OnGameTrackPhaseUpdated(label, trackIndex, expectedTrackRawPath: actTrack);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicUpdateTrackParamPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.TriggerEliteSecondPhase))]
    private static class RunMusicTriggerEliteSecondPhasePatch
    {
        private static void Postfix(NRunMusicController __instance)
        {
            if (TestMode.IsOn)
                return;

            try
            {
                var ctrl = SpireJukeboxRuntime.Controller;
                if (ctrl == null)
                    return;

                string? actTrack = ReadRunCurrentTrack(__instance);
                if (ctrl.CurrentGameTrack == null && !string.IsNullOrWhiteSpace(actTrack))
                {
                    ctrl.OnGameTrackStarted(actTrack, TrackSourceKind.GameFmod);
                }

                ctrl.OnGameTrackPhaseUpdated("Progress", 8f, expectedTrackRawPath: actTrack);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicTriggerEliteSecondPhasePatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.ToggleMerchantTrack))]
    private static class RunMusicToggleMerchantTrackPatch
    {
        private static void Postfix(NRunMusicController __instance)
        {
            if (TestMode.IsOn)
                return;

            try
            {
                var ctrl = SpireJukeboxRuntime.Controller;
                if (ctrl == null)
                    return;

                string? actTrack = ReadRunCurrentTrack(__instance);
                if (string.IsNullOrWhiteSpace(actTrack))
                    return;

                bool currentlyLeaving = ctrl.CurrentGameTrack?.VariantNote is "离开商店" or "Merchant End";
                ctrl.OnGameTrackPhaseUpdated("Progress", currentlyLeaving ? 2f : 9f, expectedTrackRawPath: actTrack);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicToggleMerchantTrackPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.StopCustomMusic))]
    private static class RunMusicStopCustomPatch
    {
        private static void Postfix(NRunMusicController __instance)
        {
            if (TestMode.IsOn)
                return;

            try
            {
                string? track = ReadRunCurrentTrack(__instance);
                if (!string.IsNullOrWhiteSpace(track))
                {
                    SpireJukeboxRuntime.Controller?.OnGameTrackStarted(track, TrackSourceKind.GameFmod);
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicStopCustomPatch error: {ex.Message}");
            }
        }
    }

    [HarmonyPatch(typeof(NRunMusicController), nameof(NRunMusicController.StopMusic))]
    private static class RunMusicStopMusicPatch
    {
        private static void Postfix()
        {
            if (TestMode.IsOn)
                return;

            try
            {
                SpireJukeboxRuntime.Controller?.OnGameTrackStopped();
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] RunMusicStopMusicPatch error: {ex.Message}");
            }
        }
    }
}
