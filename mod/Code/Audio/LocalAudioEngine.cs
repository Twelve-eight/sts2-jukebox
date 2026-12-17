using System.Diagnostics;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using SpireJukebox.Core;

namespace SpireJukebox.Audio;

/// <summary>
/// Dual-engine local audio player:
/// 1. Primary: StS2 FmodServer GDExtension streaming (`load_file_as_music` + `create_sound_instance`)
///    with AsciiPathBridge (same-volume 0-byte NTFS hard link or auto-cleaned single-slot temp copy).
///    Applies Master * Bgm * TrackMultiplier.
/// 2. Automatic Fallback: Godot 4.5 native AudioStreamPlayer on "Master" bus (supports .mp3 / .ogg / .wav,
///    full Unicode paths, capped at 96 MB for raw buffer fallback).
///    Applies Bgm * TrackMultiplier only (since StS2's Master bus already applies VolumeMaster).
/// </summary>
internal sealed class LocalAudioEngine : ILocalAudioBackend, IDisposable
{
    private const double FmodStartGraceSeconds = 0.65;
    private const long MaxGodotBufferReadBytes = 96L * 1024 * 1024;

    private readonly string? _preferredAsciiCacheDir;
    private Node? _godotHostNode;

    // FMOD state
    private GodotObject? _fmodServer;
    private bool _fmodLookupAttempted;
    private GodotObject? _fmodSound;
    private string? _fmodLoadedPath;
    private string? _activeTempCopyPath;
    private long _fmodStartTicks;

    // Godot fallback state
    private AudioStreamPlayer? _godotPlayer;
    private volatile bool _godotTrackFinished;

    private bool _isPlaying;
    private bool _isPaused;
    private float _masterVol = 1.0f;
    private float _bgmVol = 0.5f;
    private float _trackMult = 1.0f;
    private string _activeEngineName = "None";

    public string ActiveEngineName => _activeEngineName;
    public bool IsPlaying => _isPlaying;
    public bool IsPaused => _isPaused;

    public LocalAudioEngine(string? preferredAsciiCacheDir)
    {
        _preferredAsciiCacheDir = preferredAsciiCacheDir;
    }

    public void AttachGodotHost(Node hostNode)
    {
        _godotHostNode = hostNode;
    }

    public bool PlayFile(string filePath, float masterVol, float bgmVol, float trackMult, out string? error)
    {
        error = null;
        Stop();

        _masterVol = Math.Clamp(masterVol, 0f, JukeboxConfigData.MaxTrackVolume);
        _bgmVol = Math.Clamp(bgmVol, 0f, JukeboxConfigData.MaxTrackVolume);
        _trackMult = Math.Clamp(trackMult, 0f, JukeboxConfigData.MaxTrackVolume);

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            error = $"音频文件不存在 / File not found: {filePath}";
            return false;
        }

        // 1. Primary engine: FmodServer streaming (supports mp3/ogg/wav/flac; applies Master * Bgm * TrackMult)
        float fmodLinear = LocalVolumeMath.ComputeFmodLinear(_masterVol, _bgmVol, _trackMult);
        if (TryPlayViaFmod(filePath, fmodLinear, out string? fmodErr))
        {
            _activeEngineName = "FMOD";
            _isPlaying = true;
            _isPaused = false;
            return true;
        }

        Log.Warn($"[SpireJukebox] FMOD local load failed for '{filePath}' ({fmodErr}); attempting Godot AudioStreamPlayer fallback.");

        // 2. Automatic fallback: Godot 4.5 native AudioStreamPlayer (Master bus already scales by VolumeMaster -> apply Bgm * TrackMult only!)
        float godotLinear = LocalVolumeMath.ComputeGodotFallbackLinear(_bgmVol, _trackMult);
        if (TryPlayViaGodot(filePath, godotLinear, out string? godotErr))
        {
            _activeEngineName = "Godot";
            _isPlaying = true;
            _isPaused = false;
            return true;
        }

        _activeEngineName = "None";
        _isPlaying = false;
        _isPaused = false;
        error = $"FMOD: {fmodErr ?? "unavailable"} | Godot: {godotErr ?? "unavailable"}";
        return false;
    }

    public void Stop()
    {
        _isPlaying = false;
        _isPaused = false;
        _godotTrackFinished = false;
        _activeEngineName = "None";

        ReleaseFmodSound();
        StopGodotPlayer();
    }

    public void SetPaused(bool paused)
    {
        if (!_isPlaying)
            return;

        _isPaused = paused;

        if (_fmodSound != null && GodotObject.IsInstanceValid(_fmodSound))
        {
            try
            {
                _fmodSound.Call("set_paused", paused);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] FMOD set_paused failed: {ex.Message}");
            }
        }

        if (_godotPlayer != null && GodotObject.IsInstanceValid(_godotPlayer))
        {
            _godotPlayer.StreamPaused = paused;
        }
    }

    public void SetVolumeFactors(float masterVol, float bgmVol, float trackMult)
    {
        _masterVol = Math.Clamp(masterVol, 0f, JukeboxConfigData.MaxTrackVolume);
        _bgmVol = Math.Clamp(bgmVol, 0f, JukeboxConfigData.MaxTrackVolume);
        _trackMult = Math.Clamp(trackMult, 0f, JukeboxConfigData.MaxTrackVolume);

        if (_fmodSound != null && GodotObject.IsInstanceValid(_fmodSound))
        {
            try
            {
                float fmodLinear = LocalVolumeMath.ComputeFmodLinear(_masterVol, _bgmVol, _trackMult);
                _fmodSound.Call("set_volume", fmodLinear);
            }
            catch (Exception ex)
            {
                Log.Warn($"[SpireJukebox] FMOD set_volume failed: {ex.Message}");
            }
        }

        if (_godotPlayer != null && GodotObject.IsInstanceValid(_godotPlayer))
        {
            float godotLinear = LocalVolumeMath.ComputeGodotFallbackLinear(_bgmVol, _trackMult);
            _godotPlayer.VolumeDb = LinearToDbSafe(godotLinear);
        }
    }

    public bool PollTrackEnded()
    {
        if (!_isPlaying || _isPaused)
            return false;

        if (_godotTrackFinished)
        {
            _godotTrackFinished = false;
            _isPlaying = false;
            _activeEngineName = "None";
            StopGodotPlayer();
            return true;
        }

        if (_fmodSound != null)
        {
            if (!GodotObject.IsInstanceValid(_fmodSound))
            {
                _isPlaying = false;
                _activeEngineName = "None";
                ReleaseFmodSound();
                return true;
            }

            double elapsed = (Stopwatch.GetTimestamp() - _fmodStartTicks) / (double)Stopwatch.Frequency;
            if (elapsed < FmodStartGraceSeconds)
                return false;

            try
            {
                bool stillPlaying = _fmodSound.Call("is_playing").AsBool();
                if (!stillPlaying)
                {
                    _isPlaying = false;
                    _activeEngineName = "None";
                    ReleaseFmodSound();
                    return true;
                }
            }
            catch
            {
                _isPlaying = false;
                _activeEngineName = "None";
                ReleaseFmodSound();
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        Stop();
        AsciiPathBridge.CleanupAllTempCopies(_preferredAsciiCacheDir);

        if (_godotPlayer != null && GodotObject.IsInstanceValid(_godotPlayer))
        {
            _godotPlayer.QueueFree();
        }
        _godotPlayer = null;
    }

    private GodotObject? GetFmodServer()
    {
        if (_fmodServer != null && GodotObject.IsInstanceValid(_fmodServer))
            return _fmodServer;

        if (_fmodLookupAttempted)
            return null;

        _fmodLookupAttempted = true;
        try
        {
            if (Engine.HasSingleton("FmodServer"))
            {
                _fmodServer = Engine.GetSingleton("FmodServer");
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"[SpireJukebox] FmodServer singleton lookup failed: {ex.Message}");
            _fmodServer = null;
        }

        return _fmodServer;
    }

    private bool TryPlayViaFmod(string originalPath, float linearVolume, out string? error)
    {
        error = null;
        var server = GetFmodServer();
        if (server == null)
        {
            error = "FmodServer singleton unavailable";
            return false;
        }

        var bridge = AsciiPathBridge.EnsureAsciiSafePath(originalPath, _preferredAsciiCacheDir, out string? bridgeErr);
        if (bridge == null)
        {
            error = bridgeErr ?? "ASCII path bridge failed";
            return false;
        }

        if (bridge.IsTemporaryCopy)
        {
            _activeTempCopyPath = bridge.SafePath;
        }

        string fmodPath = bridge.SafePath.Replace('\\', '/');

        try
        {
            // Verify load_file_as_music returned a valid GodotObject (FmodFile) before tracking _fmodLoadedPath
            Variant loadResult = server.Call("load_file_as_music", fmodPath);
            if (loadResult.VariantType != Variant.Type.Object)
            {
                ReleaseFmodSound();
                error = $"load_file_as_music returned {loadResult.VariantType}";
                return false;
            }

            var loadedFileObj = loadResult.AsGodotObject();
            if (loadedFileObj == null || !GodotObject.IsInstanceValid(loadedFileObj))
            {
                ReleaseFmodSound();
                error = "load_file_as_music returned invalid/null object";
                return false;
            }

            _fmodLoadedPath = fmodPath;

            Variant instResult = server.Call("create_sound_instance", fmodPath);
            var soundObj = instResult.VariantType == Variant.Type.Object ? instResult.AsGodotObject() : null;
            if (soundObj == null || !GodotObject.IsInstanceValid(soundObj))
            {
                ReleaseFmodSound();
                error = $"create_sound_instance returned null (bridged={bridge.UsedBridge}, hardlink={bridge.IsHardLink})";
                return false;
            }

            // Assign _fmodSound BEFORE invoking methods so any exception cleanly releases the handle in catch!
            _fmodSound = soundObj;

            if (soundObj.HasMethod("set_loop_count"))
            {
                soundObj.Call("set_loop_count", 0);
            }

            soundObj.Call("set_volume", linearVolume);
            soundObj.Call("play");
            soundObj.Call("set_volume", linearVolume);

            _fmodStartTicks = Stopwatch.GetTimestamp();
            return true;
        }
        catch (Exception ex)
        {
            ReleaseFmodSound();
            error = ex.Message;
            return false;
        }
    }

    private void ReleaseFmodSound()
    {
        if (_fmodSound != null)
        {
            try
            {
                if (GodotObject.IsInstanceValid(_fmodSound))
                {
                    _fmodSound.Call("stop");
                    _fmodSound.Call("release");
                }
            }
            catch
            {
                // Ignore teardown errors
            }
            _fmodSound = null;
        }

        if (_fmodLoadedPath != null && _fmodServer != null && GodotObject.IsInstanceValid(_fmodServer))
        {
            try
            {
                _fmodServer.Call("unload_file", _fmodLoadedPath);
            }
            catch
            {
                // Ignore unload errors
            }
        }
        _fmodLoadedPath = null;

        if (_activeTempCopyPath != null)
        {
            AsciiPathBridge.TryDeleteTempCopy(_activeTempCopyPath);
            _activeTempCopyPath = null;
        }
    }

    private bool TryPlayViaGodot(string filePath, float linearVolume, out string? error)
    {
        error = null;
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".flac")
        {
            error = "Godot 4.5 native fallback does not decode .flac (requires FMOD)";
            return false;
        }

        AudioStream? stream = LoadGodotAudioStream(filePath, ext, out string? loadErr);
        if (stream == null)
        {
            error = loadErr ?? $"Unsupported or invalid audio stream ({ext})";
            return false;
        }

        Node? parent = _godotHostNode;
        if (parent == null || !GodotObject.IsInstanceValid(parent))
        {
            parent = (Engine.GetMainLoop() as SceneTree)?.Root;
        }

        if (parent == null)
        {
            error = "No SceneTree host available for AudioStreamPlayer";
            return false;
        }

        try
        {
            if (_godotPlayer == null || !GodotObject.IsInstanceValid(_godotPlayer))
            {
                _godotPlayer = new AudioStreamPlayer
                {
                    Name = "SpireJukeboxFallbackPlayer",
                    Bus = "Master"
                };
                _godotPlayer.Finished += OnGodotStreamFinished;
                parent.AddChild(_godotPlayer);
            }
            else if (_godotPlayer.GetParent() == null)
            {
                parent.AddChild(_godotPlayer);
            }

            _godotTrackFinished = false;
            _godotPlayer.Stream = stream;
            _godotPlayer.StreamPaused = false;
            _godotPlayer.VolumeDb = LinearToDbSafe(linearVolume);
            _godotPlayer.Play();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static AudioStream? LoadGodotAudioStream(string filePath, string ext, out string? error)
    {
        error = null;
        try
        {
            switch (ext)
            {
                case ".mp3":
                {
                    var mp3 = AudioStreamMP3.LoadFromFile(filePath);
                    if (mp3 == null)
                    {
                        byte[]? bytes = ReadCappedBytes(filePath, out error);
                        if (bytes == null) return null;
                        mp3 = AudioStreamMP3.LoadFromBuffer(bytes);
                    }
                    if (mp3 != null) mp3.Loop = false;
                    return mp3;
                }
                case ".ogg":
                {
                    var ogg = AudioStreamOggVorbis.LoadFromFile(filePath);
                    if (ogg == null)
                    {
                        byte[]? bytes = ReadCappedBytes(filePath, out error);
                        if (bytes == null) return null;
                        ogg = AudioStreamOggVorbis.LoadFromBuffer(bytes);
                    }
                    if (ogg != null) ogg.Loop = false;
                    return ogg;
                }
                case ".wav":
                {
                    var wav = AudioStreamWav.LoadFromFile(filePath);
                    if (wav == null)
                    {
                        byte[]? bytes = ReadCappedBytes(filePath, out error);
                        if (bytes == null) return null;
                        wav = AudioStreamWav.LoadFromBuffer(bytes);
                    }
                    if (wav != null) wav.LoopMode = AudioStreamWav.LoopModeEnum.Disabled;
                    return wav;
                }
                default:
                    error = $"Unsupported audio format: {ext}";
                    return null;
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static byte[]? ReadCappedBytes(string filePath, out string? error)
    {
        error = null;
        var fi = new FileInfo(filePath);
        if (fi.Length <= 0)
        {
            error = "Audio file is empty (0 bytes)";
            return null;
        }
        if (fi.Length > MaxGodotBufferReadBytes)
        {
            error = $"Audio file ({fi.Length / (1024 * 1024)} MB) exceeds 96 MB Godot fallback buffer limit";
            return null;
        }
        return File.ReadAllBytes(filePath);
    }

    private void OnGodotStreamFinished()
    {
        if (_isPlaying && !_isPaused)
        {
            _godotTrackFinished = true;
        }
    }

    private void StopGodotPlayer()
    {
        if (_godotPlayer != null && GodotObject.IsInstanceValid(_godotPlayer))
        {
            try
            {
                _godotPlayer.Stop();
                _godotPlayer.StreamPaused = false;
                _godotPlayer.Stream = null;
            }
            catch
            {
                // Ignore teardown errors
            }
        }
    }

    internal static float LinearToDbSafe(float linear)
    {
        if (linear <= 0.0001f)
            return -80f;
        return Mathf.LinearToDb(linear);
    }
}
