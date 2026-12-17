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
    private FieldInfo? _baseLibActiveMusicField;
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

    public void SetBaseLibActiveMusicField(FieldInfo? activeMusicField)
    {
        lock (_modAudioGate)
        {
            _baseLibActiveMusicField = activeMusicField;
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

    public void MuteOrScaleModAudio(bool muted, float trackMultiplier, float rawBgmVolume)
    {
        var targets = new List<AudioStreamPlayer>();
        FieldInfo? activeMusicField;
        lock (_modAudioGate)
        {
            if (_activeModAudioPlayer != null
                && _activeModAudioPlayer.TryGetTarget(out var tracked)
                && GodotObject.IsInstanceValid(tracked))
            {
                targets.Add(tracked);
            }
            activeMusicField = _baseLibActiveMusicField;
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

        if (targets.Count == 0)
            return;

        float targetDb = muted
            ? -80f
            : LocalAudioEngine.LinearToDbSafe(LocalVolumeMath.ComputeGodotFallbackLinear(rawBgmVolume, trackMultiplier));

        foreach (var player in targets)
        {
            try
            {
                player.VolumeDb = Math.Clamp(targetDb, -80f, 12f);
            }
            catch
            {
                // Ignore if player freed between checks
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
