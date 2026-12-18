using System.Text.Json.Serialization;

namespace SpireJukebox.Core;

public enum TrackSourceKind
{
    GameFmod = 0,
    GameModAudio = 1,
    LocalFile = 2
}

public enum PlaybackMode
{
    GameBgm = 0,
    LocalPlaylist = 1
}

public enum LoopMode
{
    RepeatAll = 0,
    RepeatOne = 1,
    Shuffle = 2
}

public enum CornerAnchor
{
    BottomLeft = 0,
    TopLeft = 1,
    TopRight = 2,
    BottomRight = 3
}

public sealed record AudioTagMetadata(string? Title, string? Artist)
{
    public static readonly AudioTagMetadata Empty = new(null, null);

    public string FormatDisplayTitle(string fallbackFileName)
    {
        string cleanTitle = string.IsNullOrWhiteSpace(Title) ? fallbackFileName : Title.Trim();
        if (string.IsNullOrWhiteSpace(Artist))
        {
            return cleanTitle;
        }
        return $"{cleanTitle} - {Artist.Trim()}";
    }
}

public sealed record JukeboxTrackInfo(
    string TrackId,
    string DisplayTitle,
    string RawPath,
    TrackSourceKind SourceKind,
    string? Artist = null,
    string? VariantNote = null);

public sealed record ToastDisplayData(
    string TitleLine,
    string PathLine,
    string FullPath,
    string SourceTag,
    TrackSourceKind SourceKind,
    float DurationSeconds);

public sealed record AsciiBridgeResult(
    string SafePath,
    bool UsedBridge,
    bool IsHardLink,
    bool IsTemporaryCopy);

public static class LocalVolumeMath
{
    /// <summary>
    /// FMOD Core streaming sounds bypass StS2's Studio master bus, so FMOD applies Master * Bgm * TrackMultiplier.
    /// </summary>
    public static float ComputeFmodLinear(float masterVol, float bgmVol, float trackMult)
    {
        float m = ClampNonNegative(masterVol);
        float b = ClampNonNegative(bgmVol);
        float t = ClampNonNegative(trackMult);
        return Math.Clamp(m * b * t, 0f, JukeboxConfigData.MaxTrackVolume);
    }

    /// <summary>
    /// Godot fallback AudioStreamPlayer routes through StS2's "Master" bus, which ALREADY applies VolumeMaster.
    /// Applying masterVol again would double-attenuate; therefore Godot fallback applies only Bgm * TrackMultiplier.
    /// </summary>
    public static float ComputeGodotFallbackLinear(float bgmVol, float trackMult)
    {
        float b = ClampNonNegative(bgmVol);
        float t = ClampNonNegative(trackMult);
        return Math.Clamp(b * t, 0f, JukeboxConfigData.MaxTrackVolume);
    }

    private static float ClampNonNegative(float v) =>
        float.IsNaN(v) || float.IsInfinity(v) || v < 0f ? 0f : v;
}

public sealed class JukeboxConfigData
{
    public const int CurrentSchemaVersion = 1;
    public const float MinTrackVolume = 0.0f;
    public const float MaxTrackVolume = 1.5f;
    public const float DefaultTrackVolume = 1.0f;
    public const float DefaultToastDurationSeconds = 5.0f;

    [JsonPropertyName("schema_version")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("corner")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CornerAnchor Corner { get; set; } = CornerAnchor.BottomLeft;

    [JsonPropertyName("offset_x")]
    public float OffsetX { get; set; } = 0f;

    [JsonPropertyName("offset_y")]
    public float OffsetY { get; set; } = 0f;

    [JsonPropertyName("playback_mode")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PlaybackMode PlaybackMode { get; set; } = PlaybackMode.GameBgm;

    [JsonPropertyName("loop_mode")]
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public LoopMode LoopMode { get; set; } = LoopMode.RepeatAll;

    [JsonPropertyName("toast_enabled")]
    public bool ToastEnabled { get; set; } = true;

    [JsonPropertyName("toast_duration_seconds")]
    public float ToastDurationSeconds { get; set; } = DefaultToastDurationSeconds;

    [JsonPropertyName("music_folders")]
    public List<string> MusicFolders { get; set; } = [];

    [JsonPropertyName("last_local_track")]
    public string? LastLocalTrack { get; set; }

    [JsonPropertyName("track_volumes")]
    public Dictionary<string, float> TrackVolumes { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("favorite_tracks")]
    public List<string> FavoriteTrackIds { get; set; } = [];

    [JsonPropertyName("track_links")]
    public Dictionary<string, string> TrackLinks { get; set; } = new(StringComparer.Ordinal);
}

public sealed record TrackExternalLink(
    string Url,
    string LabelZh,
    string LabelEn,
    bool IsExactTrackLink);

public interface ILocalAudioBackend
{
    string ActiveEngineName { get; }
    bool IsPlaying { get; }
    bool IsPaused { get; }
    bool PlayFile(string filePath, float masterVol, float bgmVol, float trackMult, out string? error);
    void Stop();
    void SetPaused(bool paused);
    void SetVolumeFactors(float masterVol, float bgmVol, float trackMult);
    bool PollTrackEnded();
}

public interface IGameAudioHost
{
    float GetSettingsBgmVolume();
    float GetSettingsMasterVolume();
    void ApplyEffectiveGameBgmVolume(float effectiveVolume);
    void MuteOrScaleModAudio(bool muted, float trackMultiplier, float rawBgmVolume);
}
