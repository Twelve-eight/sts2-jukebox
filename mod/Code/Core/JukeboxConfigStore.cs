using System.Text;
using System.Text.Json;

namespace SpireJukebox.Core;

/// <summary>
/// Manages normalization, clamping, and atomic JSON persistence of SpireJukebox configuration
/// including per-track independent volume multipliers (0.0 ~ 1.5, default 1.0).
/// </summary>
public sealed class JukeboxConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    private readonly object _gate = new();
    private readonly string _configPath;
    private readonly Action<string>? _warnLogger;

    public JukeboxConfigData Data { get; private set; }
    public string ConfigPath => _configPath;

    public JukeboxConfigStore(string configPath, Action<string>? warnLogger = null)
    {
        _configPath = configPath ?? throw new ArgumentNullException(nameof(configPath));
        _warnLogger = warnLogger;
        Data = new JukeboxConfigData();
    }

    public static string NormalizeTrackKey(string? rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
            return string.Empty;

        string s = rawKey.Trim().Replace('\\', '/');

        // Preserve double slashes in schemes like res:// or user:// while collapsing accidental repeats
        string prefix = string.Empty;
        string rest = s;
        int schemeIdx = s.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx >= 0)
        {
            prefix = s.Substring(0, schemeIdx + 3);
            rest = s.Substring(schemeIdx + 3);
        }
        else if (s.StartsWith("event:/", StringComparison.OrdinalIgnoreCase))
        {
            prefix = "event:/";
            rest = s.Substring("event:/".Length);
        }

        while (rest.Contains("//", StringComparison.Ordinal))
        {
            rest = rest.Replace("//", "/", StringComparison.Ordinal);
        }

        string combined = prefix + rest;

        // Trim trailing slash except bare drive roots like "d:/"
        while (combined.Length > 1 && combined.EndsWith('/') && !(combined.Length == 3 && combined[1] == ':'))
        {
            combined = combined.Substring(0, combined.Length - 1);
        }

        return combined.ToLowerInvariant();
    }

    public static float ClampTrackVolume(float volume)
    {
        if (float.IsNaN(volume) || float.IsInfinity(volume))
            return JukeboxConfigData.DefaultTrackVolume;

        float clamped = Math.Clamp(volume, JukeboxConfigData.MinTrackVolume, JukeboxConfigData.MaxTrackVolume);
        return MathF.Round(clamped, 3);
    }

    public static string NormalizeFolderPath(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return string.Empty;

        string trimmed = folderPath.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(trimmed))
            return string.Empty;

        try
        {
            string full = Path.GetFullPath(trimmed);
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return trimmed.TrimEnd('\\', '/');
        }
    }

    public float GetTrackVolume(string? rawTrackKey)
    {
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return JukeboxConfigData.DefaultTrackVolume;

        lock (_gate)
        {
            return Data.TrackVolumes.TryGetValue(key, out float vol)
                ? ClampTrackVolume(vol)
                : JukeboxConfigData.DefaultTrackVolume;
        }
    }

    public bool HasCustomTrackVolume(string? rawTrackKey)
    {
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return false;

        lock (_gate)
        {
            return Data.TrackVolumes.ContainsKey(key);
        }
    }

    public float SetTrackVolume(string? rawTrackKey, float volume, bool saveImmediately = true)
    {
        float clamped = ClampTrackVolume(volume);
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return clamped;

        lock (_gate)
        {
            if (MathF.Abs(clamped - JukeboxConfigData.DefaultTrackVolume) < 0.001f)
            {
                Data.TrackVolumes.Remove(key);
                clamped = JukeboxConfigData.DefaultTrackVolume;
            }
            else
            {
                Data.TrackVolumes[key] = clamped;
            }
        }

        if (saveImmediately)
            Save();

        return clamped;
    }

    public bool IsFavorite(string? rawTrackKey)
    {
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return false;

        lock (_gate)
        {
            return Data.FavoriteTrackIds.Contains(key, StringComparer.Ordinal);
        }
    }

    public int GetFavoriteCount()
    {
        lock (_gate)
        {
            return Data.FavoriteTrackIds.Count;
        }
    }

    public bool ToggleFavorite(string? rawTrackKey, bool saveImmediately = true)
    {
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return false;

        bool nowFavorite;
        lock (_gate)
        {
            int idx = Data.FavoriteTrackIds.FindIndex(x => string.Equals(x, key, StringComparison.Ordinal));
            if (idx >= 0)
            {
                Data.FavoriteTrackIds.RemoveAt(idx);
                nowFavorite = false;
            }
            else
            {
                Data.FavoriteTrackIds.Add(key);
                nowFavorite = true;
            }
        }

        if (saveImmediately)
            Save();

        return nowFavorite;
    }

    public string? GetCustomTrackLink(string? rawTrackKey)
    {
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return null;

        lock (_gate)
        {
            return Data.TrackLinks.TryGetValue(key, out string? url)
                ? GameTrackCatalog.TrySanitizeExternalUrl(url)
                : null;
        }
    }

    public bool SetCustomTrackLink(string? rawTrackKey, string? rawUrl, bool saveImmediately = true)
    {
        string key = NormalizeTrackKey(rawTrackKey);
        if (key.Length == 0)
            return false;

        string? safeUrl = string.IsNullOrWhiteSpace(rawUrl) ? null : GameTrackCatalog.TrySanitizeExternalUrl(rawUrl);
        if (!string.IsNullOrWhiteSpace(rawUrl) && safeUrl == null)
            return false;

        lock (_gate)
        {
            if (safeUrl == null)
            {
                Data.TrackLinks.Remove(key);
            }
            else
            {
                Data.TrackLinks[key] = safeUrl;
            }
        }

        if (saveImmediately)
            Save();

        return true;
    }

    public bool AddMusicFolder(string? folderPath, bool saveImmediately = true)
    {
        string normalized = NormalizeFolderPath(folderPath);
        if (normalized.Length == 0)
            return false;

        bool added = false;
        lock (_gate)
        {
            bool exists = Data.MusicFolders.Any(f =>
                string.Equals(NormalizeFolderPath(f), normalized, StringComparison.OrdinalIgnoreCase));
            if (!exists)
            {
                Data.MusicFolders.Add(normalized);
                added = true;
            }
        }

        if (added && saveImmediately)
            Save();

        return added;
    }

    public bool RemoveMusicFolder(string? folderPath, bool saveImmediately = true)
    {
        string normalized = NormalizeFolderPath(folderPath);
        if (normalized.Length == 0)
            return false;

        bool removed;
        lock (_gate)
        {
            int before = Data.MusicFolders.Count;
            Data.MusicFolders.RemoveAll(f =>
                string.Equals(NormalizeFolderPath(f), normalized, StringComparison.OrdinalIgnoreCase));
            removed = Data.MusicFolders.Count != before;
        }

        if (removed && saveImmediately)
            Save();

        return removed;
    }

    public void Load(string? defaultMusicFolder = null)
    {
        JukeboxConfigData loaded;
        if (File.Exists(_configPath))
        {
            try
            {
                string json = File.ReadAllText(_configPath, Encoding.UTF8);
                loaded = JsonSerializer.Deserialize<JukeboxConfigData>(json, JsonOptions)
                    ?? throw new JsonException("Deserialized null config object.");
            }
            catch (Exception ex)
            {
                TryBackupCorruptConfig();
                _warnLogger?.Invoke($"[SpireJukebox] Config load failed (corrupt file backed up), using defaults: {ex.Message}");
                loaded = new JukeboxConfigData();
            }
        }
        else
        {
            loaded = new JukeboxConfigData();
        }

        SanitizeInPlace(loaded, defaultMusicFolder);

        lock (_gate)
        {
            Data = loaded;
        }
    }

    private void TryBackupCorruptConfig()
    {
        try
        {
            if (!File.Exists(_configPath))
                return;

            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            string bakPath = $"{_configPath}.corrupt.{stamp}.bak";
            File.Copy(_configPath, bakPath, overwrite: true);
        }
        catch
        {
            // Best-effort backup; never crash startup
        }
    }

    public bool Save()
    {
        lock (_gate)
        {
            string? tmpPath = null;
            try
            {
                string? dir = Path.GetDirectoryName(_configPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                Data.SchemaVersion = JukeboxConfigData.CurrentSchemaVersion;
                string json = JsonSerializer.Serialize(Data, JsonOptions);

                tmpPath = $"{_configPath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(tmpPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                File.Move(tmpPath, _configPath, overwrite: true);
                return true;
            }
            catch (Exception ex)
            {
                if (tmpPath != null)
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { /* ignore */ }
                }
                _warnLogger?.Invoke($"[SpireJukebox] Config save failed: {ex.Message}");
                return false;
            }
        }
    }

    private static void SanitizeInPlace(JukeboxConfigData cfg, string? defaultMusicFolder)
    {
        cfg.SchemaVersion = JukeboxConfigData.CurrentSchemaVersion;
        if (!Enum.IsDefined(cfg.Corner))
            cfg.Corner = CornerAnchor.BottomLeft;
        if (!Enum.IsDefined(cfg.PlaybackMode))
            cfg.PlaybackMode = PlaybackMode.GameBgm;
        if (!Enum.IsDefined(cfg.LoopMode))
            cfg.LoopMode = LoopMode.RepeatAll;

        if (float.IsNaN(cfg.ToastDurationSeconds) || float.IsInfinity(cfg.ToastDurationSeconds))
            cfg.ToastDurationSeconds = JukeboxConfigData.DefaultToastDurationSeconds;
        else
            cfg.ToastDurationSeconds = Math.Clamp(cfg.ToastDurationSeconds, 1.0f, 30.0f);

        if (float.IsNaN(cfg.OffsetX) || float.IsInfinity(cfg.OffsetX)) cfg.OffsetX = 0f;
        if (float.IsNaN(cfg.OffsetY) || float.IsInfinity(cfg.OffsetY)) cfg.OffsetY = 0f;

        // Normalize and deduplicate per-track volume map
        var cleanVolumes = new Dictionary<string, float>(StringComparer.Ordinal);
        if (cfg.TrackVolumes != null)
        {
            foreach (var kv in cfg.TrackVolumes)
            {
                string normKey = NormalizeTrackKey(kv.Key);
                if (normKey.Length == 0)
                    continue;
                float clamped = ClampTrackVolume(kv.Value);
                if (MathF.Abs(clamped - JukeboxConfigData.DefaultTrackVolume) >= 0.001f)
                {
                    cleanVolumes[normKey] = clamped;
                }
            }
        }
        cfg.TrackVolumes = cleanVolumes;

        // Normalize and deduplicate favorite track IDs while preserving user order
        var cleanFavorites = new List<string>();
        var seenFavs = new HashSet<string>(StringComparer.Ordinal);
        if (cfg.FavoriteTrackIds != null)
        {
            foreach (string rawFav in cfg.FavoriteTrackIds)
            {
                string normFav = NormalizeTrackKey(rawFav);
                if (normFav.Length > 0 && seenFavs.Add(normFav))
                {
                    cleanFavorites.Add(normFav);
                }
            }
        }
        cfg.FavoriteTrackIds = cleanFavorites;

        // Normalize custom per-track external links (strictly https:// only)
        var cleanLinks = new Dictionary<string, string>(StringComparer.Ordinal);
        if (cfg.TrackLinks != null)
        {
            foreach (var kv in cfg.TrackLinks)
            {
                string normKey = NormalizeTrackKey(kv.Key);
                string? safeUrl = GameTrackCatalog.TrySanitizeExternalUrl(kv.Value);
                if (normKey.Length > 0 && safeUrl != null)
                {
                    cleanLinks[normKey] = safeUrl;
                }
            }
        }
        cfg.TrackLinks = cleanLinks;

        // Normalize and deduplicate folder list
        var cleanFolders = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(defaultMusicFolder))
        {
            string normDef = NormalizeFolderPath(defaultMusicFolder);
            if (normDef.Length > 0 && seen.Add(normDef))
                cleanFolders.Add(normDef);
        }

        if (cfg.MusicFolders != null)
        {
            foreach (string raw in cfg.MusicFolders)
            {
                string norm = NormalizeFolderPath(raw);
                if (norm.Length > 0 && seen.Add(norm))
                    cleanFolders.Add(norm);
            }
        }
        cfg.MusicFolders = cleanFolders;
    }
}
