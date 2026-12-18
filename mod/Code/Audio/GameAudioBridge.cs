using System.Collections;
using System.Diagnostics;
using System.Reflection;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Saves;
using SpireJukebox.Core;

namespace SpireJukebox.Audio;

/// <summary>
/// Bridges SpireJukebox's pure controller to StS2's NAudioManager, SaveManager.SettingsSave,
/// optional BaseLib.Audio.ModAudio players, and verified native UI click/hover SFX.
/// Never mutates SettingsSave.VolumeBgm.
/// </summary>
internal sealed class GameAudioBridge : IGameAudioHost
{
    public const string SfxUiClick = "event:/sfx/ui/clicks/ui_click";
    public const string SfxUiHover = "event:/sfx/ui/clicks/ui_hover";
    public const string SfxUiBack = "event:/sfx/ui/clicks/ui_back";
    public const string SfxUiCheckOn = "event:/sfx/ui/clicks/ui_checkbox_on";
    public const string SfxUiCheckOff = "event:/sfx/ui/clicks/ui_checkbox_off";

    [ThreadStatic]
    private static int _suppressBgmHookDepth;

    private readonly object _modAudioGate = new();
    private WeakReference<AudioStreamPlayer>? _activeModAudioPlayer;
    private readonly List<(WeakReference<GodotObject> Sound, float BaseVol, bool IsBusRouted)> _activeModFmodSounds = [];
    private FieldInfo? _baseLibActiveMusicField;
    private FieldInfo? _baseLibVolumeModDbField;
    private FieldInfo? _baseLibCurrentTweenField;
    private long _lastHoverSfxTicks;
    private string? _resolvedClickSfx;

    public static bool IsSuppressingBgmHook => _suppressBgmHookDepth > 0;

    public float GetSettingsBgmVolume()
    {
        try
        {
            var settings = SaveManager.Instance?.SettingsSave;
            if (settings != null)
                return Math.Clamp(settings.VolumeBgm, 0f, JukeboxConfigData.MaxTrackVolume);
        }
        catch
        {
            // SaveManager may not be initialized yet
        }
        return float.NaN;
    }

    public float GetSettingsMasterVolume()
    {
        try
        {
            var settings = SaveManager.Instance?.SettingsSave;
            if (settings != null)
                return Math.Clamp(settings.VolumeMaster, 0f, JukeboxConfigData.MaxTrackVolume);
        }
        catch
        {
            // SaveManager may not be initialized yet
        }
        return float.NaN;
    }

    public void ApplyEffectiveGameBgmVolume(float effectiveVolume)
    {
        var manager = NAudioManager.Instance;
        if (manager == null || !GodotObject.IsInstanceValid(manager))
            return;

        float clamped = Math.Clamp(effectiveVolume, 0f, JukeboxConfigData.MaxTrackVolume);
        _suppressBgmHookDepth++;
        try
        {
            manager.SetBgmVol(clamped);
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireJukebox] ApplyEffectiveGameBgmVolume({clamped:F2}) failed: {ex.Message}");
        }
        finally
        {
            _suppressBgmHookDepth--;
        }
    }

    public void SetBaseLibReflectionFields(FieldInfo? activeMusicField, FieldInfo? volumeModDbField, FieldInfo? currentTweenField)
    {
        lock (_modAudioGate)
        {
            _baseLibActiveMusicField = activeMusicField;
            _baseLibVolumeModDbField = volumeModDbField;
            _baseLibCurrentTweenField = currentTweenField;
        }
    }

    public void RegisterModAudioPlayer(AudioStreamPlayer player)
    {
        if (player == null || !GodotObject.IsInstanceValid(player))
            return;

        lock (_modAudioGate)
        {
            _activeModAudioPlayer = new WeakReference<AudioStreamPlayer>(player);
        }
    }

    public void RegisterModFmodMusic(GodotObject sound, float baseVolume, bool isBusRouted = false)
    {
        if (sound == null || !GodotObject.IsInstanceValid(sound))
            return;

        float safeBase = float.IsNaN(baseVolume) || float.IsInfinity(baseVolume)
            ? 1f
            : Math.Clamp(baseVolume, 0f, JukeboxConfigData.MaxTrackVolume);

        lock (_modAudioGate)
        {
            for (int i = _activeModFmodSounds.Count - 1; i >= 0; i--)
            {
                if (!_activeModFmodSounds[i].Sound.TryGetTarget(out var existing)
                    || !GodotObject.IsInstanceValid(existing)
                    || ReferenceEquals(existing, sound))
                {
                    _activeModFmodSounds.RemoveAt(i);
                }
            }
            if (_activeModFmodSounds.Count >= 8)
            {
                _activeModFmodSounds.RemoveAt(0);
            }
            _activeModFmodSounds.Add((new WeakReference<GodotObject>(sound), safeBase, isBusRouted));
        }
    }

    public void MuteOrScaleModAudio(bool muted, float trackMultiplier, float rawBgmVolume)
    {
        var targets = new List<AudioStreamPlayer>();
        var fmodTargets = new List<(GodotObject Sound, float BaseVol, bool IsBusRouted)>();
        FieldInfo? activeMusicField;
        FieldInfo? volumeModDbField;
        FieldInfo? currentTweenField;
        lock (_modAudioGate)
        {
            if (_activeModAudioPlayer != null
                && _activeModAudioPlayer.TryGetTarget(out var tracked)
                && GodotObject.IsInstanceValid(tracked))
            {
                targets.Add(tracked);
            }
            for (int i = _activeModFmodSounds.Count - 1; i >= 0; i--)
            {
                if (_activeModFmodSounds[i].Sound.TryGetTarget(out var fmodObj)
                    && GodotObject.IsInstanceValid(fmodObj))
                {
                    var rec = _activeModFmodSounds[i];
                    fmodTargets.Add((fmodObj, rec.BaseVol, rec.IsBusRouted));
                }
                else
                {
                    _activeModFmodSounds.RemoveAt(i);
                }
            }
            activeMusicField = _baseLibActiveMusicField;
            volumeModDbField = _baseLibVolumeModDbField;
            currentTweenField = _baseLibCurrentTweenField;
        }

        if (activeMusicField != null)
        {
            try
            {
                if (activeMusicField.GetValue(null) is IEnumerable list)
                {
                    foreach (object? item in list)
                    {
                        if (item is AudioStreamPlayer p && GodotObject.IsInstanceValid(p) && !targets.Contains(p))
                        {
                            targets.Add(p);
                        }
                    }
                }
            }
            catch
            {
                // Ignore reflection errors if BaseLib internals change
            }
        }

        if (targets.Count > 0)
        {
            object? volModSpireField = null;
            MethodInfo? volModGetter = null;
            object? tweenSpireField = null;
            MethodInfo? tweenGetter = null;
            try
            {
                volModSpireField = volumeModDbField?.GetValue(null);
                volModGetter = volModSpireField?.GetType().GetMethod("get_Item", [typeof(AudioStreamPlayer)]);
                tweenSpireField = currentTweenField?.GetValue(null);
                tweenGetter = tweenSpireField?.GetType().GetMethod("get_Item", [typeof(AudioStreamPlayer)]);
            }
            catch
            {
                // Ignore reflection failures and fall back gracefully
            }

            float scaledLinear = Math.Clamp(rawBgmVolume * trackMultiplier, 0f, JukeboxConfigData.MaxTrackVolume);
            float fallbackDb = LocalAudioEngine.LinearToDbSafe(LocalVolumeMath.ComputeGodotFallbackLinear(rawBgmVolume, trackMultiplier));

            foreach (var player in targets)
            {
                try
                {
                    if (tweenSpireField != null && tweenGetter != null)
                    {
                        if (tweenGetter.Invoke(tweenSpireField, [player]) is Tween activeTween && GodotObject.IsInstanceValid(activeTween))
                        {
                            activeTween.Kill();
                        }
                    }

                    if (muted)
                    {
                        player.VolumeDb = -80f;
                        continue;
                    }

                    float targetDb = fallbackDb;
                    if (volModSpireField != null
                        && volModGetter != null
                        && volModGetter.Invoke(volModSpireField, [player]) is Func<float, float> modDbFn)
                    {
                        float computed = modDbFn(scaledLinear);
                        if (!float.IsNaN(computed) && !float.IsInfinity(computed))
                        {
                            targetDb = computed;
                        }
                    }

                    player.VolumeDb = Math.Clamp(targetDb, -80f, 12f);
                }
                catch
                {
                    // Ignore if player freed between checks
                }
            }
        }

        float curMaster = GetSettingsMasterVolume();
        float curBgm = float.IsNaN(rawBgmVolume) ? GetSettingsBgmVolume() : rawBgmVolume;
        float safeMaster = float.IsNaN(curMaster) ? 1f : Math.Clamp(curMaster, 0f, JukeboxConfigData.MaxTrackVolume);
        float safeBgm = float.IsNaN(curBgm) ? 1f : Math.Clamp(curBgm, 0f, JukeboxConfigData.MaxTrackVolume);
        foreach (var (fmodSound, baseVol, isBusRouted) in fmodTargets)
        {
            try
            {
                // Studio FmodEventInstances already route through bus:/master/music (scale only by trackMultiplier);
                // raw FmodSound instances bypass Studio buses and must scale by Master * Bgm * trackMultiplier (W29f SJ-M2).
                float targetFmodVol = muted
                    ? 0f
                    : isBusRouted
                        ? Math.Clamp(baseVol * trackMultiplier, 0f, JukeboxConfigData.MaxTrackVolume)
                        : Math.Clamp(baseVol * safeMaster * safeBgm * trackMultiplier, 0f, JukeboxConfigData.MaxTrackVolume);
                fmodSound.Call("set_volume", targetFmodVol);
            }
            catch
            {
                // Ignore if FmodSound instance was released
            }
        }
    }

    public void PlayUiClick() => TryPlayUiSfx(ResolveClickEvent(), 0.9f);
    public void PlayUiBack() => TryPlayUiSfx(SfxUiBack, 0.9f);
    public void PlayUiToggle(bool enabled) => TryPlayUiSfx(enabled ? SfxUiCheckOn : SfxUiCheckOff, 0.85f);

    public void PlayUiHover()
    {
        long now = Stopwatch.GetTimestamp();
        long minInterval = (long)(0.065 * Stopwatch.Frequency);
        if (now - _lastHoverSfxTicks < minInterval)
            return;
        _lastHoverSfxTicks = now;
        TryPlayUiSfx(SfxUiHover, 0.55f);
    }

    private string ResolveClickEvent()
    {
        if (_resolvedClickSfx != null)
            return _resolvedClickSfx;

        string[] candidates = [SfxUiClick, SfxUiCheckOn, SfxUiHover];
        try
        {
            if (Engine.HasSingleton("FmodServer"))
            {
                var server = Engine.GetSingleton("FmodServer");
                if (server != null && GodotObject.IsInstanceValid(server))
                {
                    foreach (string c in candidates)
                    {
                        if (server.Call("check_event_path", c).AsBool())
                        {
                            _resolvedClickSfx = c;
                            return c;
                        }
                    }
                }
            }
        }
        catch
        {
            // Fall back to verified sts2.dll event path
        }

        _resolvedClickSfx = SfxUiClick;
        return _resolvedClickSfx;
    }

    private static void TryPlayUiSfx(string eventPath, float volume)
    {
        try
        {
            var manager = NAudioManager.Instance;
            if (manager != null && GodotObject.IsInstanceValid(manager))
            {
                manager.PlayOneShot(eventPath, volume);
            }
        }
        catch
        {
            // UI sound must never disrupt player actions
        }
    }
}
