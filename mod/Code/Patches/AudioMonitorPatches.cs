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
/// Harmony observers & volume hooks on NAudioManager, NRunMusicController (including UpdateTrack / UpdateCustomTrack),
/// and optional zero-dependency reflection hooks on BaseLib.Audio.ModAudio (PlaySound + UpdateVolumes).
/// </summary>
internal static class AudioMonitorPatches
{
    private static readonly FieldInfo? RunMusicCurrentTrackField =
        AccessTools.Field(typeof(NRunMusicController), "_currentTrack");

    private static PropertyInfo? _modSoundFileProp;
    private static PropertyInfo? _modSoundTypeProp;
    private static bool _baseLibHookInstalled;

    internal static void InstallAll(Harmony harmony)
    {
        foreach (var patchType in new[]
                 {
                     typeof(NAudioPlayMusicPatch),
                     typeof(NAudioStopMusicPatch),
                     typeof(NAudioSetBgmVolPatch),
                     typeof(NAudioSetMasterVolPatch),
                     typeof(NAudioUpdateMusicParamPatch),
                     typeof(RunMusicUpdateMusicPatch),
                     typeof(RunMusicPlayCustomPatch),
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

        InstallRunMusicTrackTransitionHooks(harmony);
        TryInstallOptionalBaseLibHook(harmony);
    }

    /// <summary>
    /// Dynamically hooks NRunMusicController.UpdateTrack and UpdateCustomTrack (if present in the host build)
    /// to stay synced with in-run room/phase track transitions without breaking if overloads differ across versions.
    /// </summary>
    private static void InstallRunMusicTrackTransitionHooks(Harmony harmony)
    {
        var postfix = AccessTools.Method(typeof(AudioMonitorPatches), nameof(RunMusicTrackTransitionPostfix));
        if (postfix == null)
            return;

        foreach (string methodName in new[] { "UpdateTrack", "UpdateCustomTrack" })
        {
            try
            {
                var methods = typeof(NRunMusicController)
                    .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .Where(m => m.Name == methodName && !m.IsAbstract && !m.IsGenericMethod);

                foreach (var method in methods)
                {
                    harmony.Patch(method, postfix: new HarmonyMethod(postfix));
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] Optional {methodName} hook skipped: {ex.Message}");
            }
        }
    }

    private static void RunMusicTrackTransitionPostfix(NRunMusicController __instance)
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
            Log.Warn($"[SpireJukebox] RunMusicTrackTransitionPostfix error: {ex.Message}");
        }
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
            SpireJukeboxRuntime.GameAudioBridge?.SetBaseLibActiveMusicField(activeMusicField);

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

            _baseLibHookInstalled = true;
            Log.Info("[SpireJukebox] Optional BaseLib.Audio.ModAudio reflection monitors (PlaySound + UpdateVolumes) enabled.");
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

            if (__result is AudioStreamPlayer player && GodotObject.IsInstanceValid(player))
            {
                SpireJukeboxRuntime.GameAudioBridge?.RegisterModAudioPlayer(player);
            }

            SpireJukeboxRuntime.Controller?.OnGameTrackStarted(file, TrackSourceKind.GameModAudio);
        }
        catch
        {
            // Never disrupt BaseLib audio playback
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
