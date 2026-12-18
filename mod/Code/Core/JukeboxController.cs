namespace SpireJukebox.Core;

/// <summary>
/// Pure C# orchestration state machine for SpireJukebox:
/// - Tracks captured Game/Mod BGM and local music library
/// - Manages GameBgm <-> LocalPlaylist mode switching, auto-muting & restoring game audio without touching SettingsSave
/// - Passes exact live (master, bgm, trackMult) factors to ILocalAudioBackend (preventing Godot double-Master scaling)
/// - Enforces consecutive short-play (< 1.5s) auto-advance circuit breaker to avoid infinite corrupt-file churn
/// - Handles playlist navigation (Prev/Next/RepeatAll/RepeatOne/Shuffle) and emits GalGame Now-Playing toasts
/// </summary>
public sealed class JukeboxController
{
    private const int MaxCapturedGameTracks = 64;
    public const double ShortPlayThresholdSeconds = 1.5;
    public const int ShortPlayCircuitBreakerLimit = 3;

    private readonly JukeboxConfigStore _configStore;
    private readonly ILocalAudioBackend _localBackend;
    private readonly IGameAudioHost _gameAudioHost;
    private readonly Func<bool> _isChineseProvider;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Random _rng;
    private readonly Action<string>? _logInfo;
    private readonly Action<string>? _logWarn;

    private readonly List<JukeboxTrackInfo> _localTracks = [];
    private readonly List<JukeboxTrackInfo> _capturedGameTracks = [];
    private readonly List<int> _shuffleHistory = [];
    private readonly HashSet<string> _toastedPhaseNotes = new(StringComparer.Ordinal);
    private string? _activePrimaryPhaseNote;
    private string? _activeAuxPhaseNote;

    private float _lastObservedGameBgmVol;
    private float _lastObservedMasterVol;
    private bool _hasObservedGameBgmVol;
    private bool _hasObservedMasterVol;

    private DateTimeOffset _lastLocalPlayStartUtc = DateTimeOffset.MinValue;
    private int _consecutiveShortEnds;

    public JukeboxConfigStore ConfigStore => _configStore;
    public JukeboxConfigData Config => _configStore.Data;
    public ILocalAudioBackend LocalBackend => _localBackend;

    public PlaybackMode Mode => _configStore.Data.PlaybackMode;
    public LoopMode LoopMode => _configStore.Data.LoopMode;

    public JukeboxTrackInfo? CurrentGameTrack { get; private set; }
    public JukeboxTrackInfo? CurrentLocalTrack =>
        CurrentLocalIndex >= 0 && CurrentLocalIndex < _localTracks.Count
            ? _localTracks[CurrentLocalIndex]
            : null;
    public int CurrentLocalIndex { get; private set; } = -1;
    public string? LastError { get; private set; }
    public int ConsecutiveShortEnds => _consecutiveShortEnds;

    public IReadOnlyList<JukeboxTrackInfo> LocalTracks => _localTracks;
    public IReadOnlyList<JukeboxTrackInfo> CapturedGameTracks => _capturedGameTracks;

    /// <summary>
    /// True when local playback is actively running and audible (which automatically mutes game BGM).
    /// </summary>
    public bool IsLocalAudioActive =>
        Mode == PlaybackMode.LocalPlaylist && _localBackend.IsPlaying && !_localBackend.IsPaused;

    /// <summary>
    /// True when either local music is actively playing or a game track is currently active (drives vinyl spin animation).
    /// </summary>
    public bool IsAnyMusicPlaying =>
        IsLocalAudioActive || (Mode == PlaybackMode.GameBgm && CurrentGameTrack != null);

    public JukeboxTrackInfo? ActiveDisplayTrack =>
        Mode == PlaybackMode.LocalPlaylist
            ? (CurrentLocalTrack ?? CurrentGameTrack)
            : (CurrentGameTrack ?? CurrentLocalTrack);

    public event Action<ToastDisplayData>? ToastRequested;
    public event Action<JukeboxTrackInfo>? ActiveTrackChanged;
    public event Action? StateChanged;

    public JukeboxController(
        JukeboxConfigStore configStore,
        ILocalAudioBackend localBackend,
        IGameAudioHost gameAudioHost,
        Func<bool>? isChineseProvider = null,
        Random? rng = null,
        Action<string>? logInfo = null,
        Action<string>? logWarn = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));
        _localBackend = localBackend ?? throw new ArgumentNullException(nameof(localBackend));
        _gameAudioHost = gameAudioHost ?? throw new ArgumentNullException(nameof(gameAudioHost));
        _isChineseProvider = isChineseProvider ?? (() => true);
        _rng = rng ?? new Random();
        _logInfo = logInfo;
        _logWarn = logWarn;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public int ScanLocalFolders()
    {
        string? prevTrackKey = CurrentLocalTrack != null
            ? JukeboxConfigStore.NormalizeTrackKey(CurrentLocalTrack.RawPath)
            : JukeboxConfigStore.NormalizeTrackKey(Config.LastLocalTrack);

        var discovered = new List<JukeboxTrackInfo>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false
        };

        foreach (string rawFolder in Config.MusicFolders.ToArray())
        {
            string folder = JukeboxConfigStore.NormalizeFolderPath(rawFolder);
            if (folder.Length == 0 || !Directory.Exists(folder))
                continue;

            try
            {
                var files = Directory.EnumerateFiles(folder, "*.*", enumOptions)
                    .Where(AudioTagReader.IsSupportedAudioFile)
                    .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

                foreach (string file in files)
                {
                    string fullPath = Path.GetFullPath(file);
                    if (!seenFiles.Add(fullPath))
                        continue;

                    string displayTitle = AudioTagReader.ReadDisplayTitle(fullPath, out string? artist);
                    string trackId = JukeboxConfigStore.NormalizeTrackKey(fullPath);
                    discovered.Add(new JukeboxTrackInfo(
                        TrackId: trackId,
                        DisplayTitle: displayTitle,
                        RawPath: fullPath,
                        SourceKind: TrackSourceKind.LocalFile,
                        Artist: artist));
                }
            }
            catch (Exception ex)
            {
                _logWarn?.Invoke($"[SpireJukebox] Failed scanning folder '{folder}': {ex.Message}");
            }
        }

        _localTracks.Clear();
        _localTracks.AddRange(discovered);

        CurrentLocalIndex = -1;
        if (!string.IsNullOrEmpty(prevTrackKey))
        {
            for (int i = 0; i < _localTracks.Count; i++)
            {
                if (string.Equals(_localTracks[i].TrackId, prevTrackKey, StringComparison.Ordinal))
                {
                    CurrentLocalIndex = i;
                    break;
                }
            }
        }

        if (CurrentLocalIndex < 0 && _localTracks.Count > 0)
            CurrentLocalIndex = 0;

        NotifyStateChanged();
        return _localTracks.Count;
    }

    public IReadOnlyList<JukeboxTrackInfo> FilterLocalTracks(string? query, bool favoritesOnly = false)
    {
        IEnumerable<JukeboxTrackInfo> source = favoritesOnly
            ? _localTracks.Where(t => _configStore.IsFavorite(t.TrackId))
            : _localTracks;

        if (string.IsNullOrWhiteSpace(query))
            return source is IReadOnlyList<JukeboxTrackInfo> list ? list : source.ToList();

        string q = query.Trim();
        return source
            .Where(t =>
                t.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (t.Artist != null && t.Artist.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                t.RawPath.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    public IReadOnlyList<JukeboxTrackInfo> FilterGameTracks(string? query, bool includeVanillaCatalog = true, bool favoritesOnly = false)
    {
        bool isZh = SafeIsChinese();
        var merged = new List<JukeboxTrackInfo>(_capturedGameTracks.Count + 24);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var track in _capturedGameTracks)
        {
            if (seen.Add(track.TrackId))
            {
                string resolvedTitle = track.SourceKind == TrackSourceKind.GameFmod
                    ? GameTrackCatalog.ResolveGameTrackTitle(track.RawPath, isZh)
                    : track.DisplayTitle;
                merged.Add(track with { DisplayTitle = resolvedTitle });
            }
        }

        if (includeVanillaCatalog)
        {
            foreach (var entry in GameTrackCatalog.GetVanillaCatalog())
            {
                string id = JukeboxConfigStore.NormalizeTrackKey(entry.EventPath);
                if (seen.Add(id))
                {
                    merged.Add(new JukeboxTrackInfo(
                        TrackId: id,
                        DisplayTitle: entry.OfficialName,
                        RawPath: entry.EventPath,
                        SourceKind: TrackSourceKind.GameFmod));
                }
            }
        }

        IEnumerable<JukeboxTrackInfo> filtered = favoritesOnly
            ? merged.Where(t => _configStore.IsFavorite(t.TrackId))
            : merged;

        if (string.IsNullOrWhiteSpace(query))
            return filtered is IReadOnlyList<JukeboxTrackInfo> list ? list : filtered.ToList();

        string q = query.Trim();
        return filtered
            .Where(t =>
            {
                if (t.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    t.RawPath.Contains(q, StringComparison.OrdinalIgnoreCase))
                    return true;

                string? scZh = GameTrackCatalog.ResolveTriggerScenario(t.RawPath, isChinese: true);
                if (scZh != null && scZh.Contains(q, StringComparison.OrdinalIgnoreCase))
                    return true;

                string? scEn = GameTrackCatalog.ResolveTriggerScenario(t.RawPath, isChinese: false);
                return scEn != null && scEn.Contains(q, StringComparison.OrdinalIgnoreCase);
            })
            .ToList();
    }

    public bool IsFavorite(string? trackId) => _configStore.IsFavorite(trackId);

    public bool ToggleFavorite(string? trackId)
    {
        bool nowFav = _configStore.ToggleFavorite(trackId, saveImmediately: true);
        NotifyStateChanged();
        return nowFav;
    }

    public IReadOnlyList<JukeboxTrackInfo> FilterAllFavoriteTracks(string? query)
    {
        var favLocal = FilterLocalTracks(query, favoritesOnly: true);
        var favGame = FilterGameTracks(query, includeVanillaCatalog: true, favoritesOnly: true);
        var merged = new List<JukeboxTrackInfo>(favLocal.Count + favGame.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var t in favLocal)
        {
            if (seen.Add(t.TrackId)) merged.Add(t);
        }
        foreach (var t in favGame)
        {
            if (seen.Add(t.TrackId)) merged.Add(t);
        }

        // Surface persisted favorite IDs whose local file or un-captured mod track is currently offline,
        // so the ★ Fav(N) count matches the list and users can still inspect or unfavorite them.
        bool isZh = SafeIsChinese();
        string? q = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
        foreach (string favId in _configStore.Data.FavoriteTrackIds.ToArray())
        {
            if (!seen.Add(favId))
                continue;

            var kind = favId.StartsWith("event:/", StringComparison.OrdinalIgnoreCase)
                ? TrackSourceKind.GameFmod
                : (favId.StartsWith("res://", StringComparison.OrdinalIgnoreCase) || favId.StartsWith("user://", StringComparison.OrdinalIgnoreCase)
                    ? TrackSourceKind.GameModAudio
                    : TrackSourceKind.LocalFile);

            string title = kind == TrackSourceKind.LocalFile
                ? Path.GetFileNameWithoutExtension(favId)
                : GameTrackCatalog.ResolveGameTrackTitle(favId, isZh);
            if (string.IsNullOrWhiteSpace(title))
                title = favId;

            if (q != null
                && !title.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !favId.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            merged.Add(new JukeboxTrackInfo(
                TrackId: favId,
                DisplayTitle: title,
                RawPath: favId,
                SourceKind: kind));
        }

        return merged;
    }

    public TrackExternalLink? ResolveExternalLink(JukeboxTrackInfo? track)
    {
        if (track == null)
            return null;

        string? customUrl = _configStore.GetCustomTrackLink(track.TrackId);
        if (customUrl != null)
        {
            return new TrackExternalLink(
                Url: customUrl,
                LabelZh: "打开绑定链接",
                LabelEn: "Open Track Link",
                IsExactTrackLink: true);
        }

        string? officialTrackUrl = GameTrackCatalog.ResolveOfficialTrackUrl(track.RawPath);
        if (officialTrackUrl != null)
        {
            return new TrackExternalLink(
                Url: officialTrackUrl,
                LabelZh: "官方原声链接",
                LabelEn: "Official OST Link",
                IsExactTrackLink: true);
        }

        if (track.SourceKind == TrackSourceKind.GameFmod)
        {
            return new TrackExternalLink(
                Url: GameTrackCatalog.OfficialComposerBandcampUrl,
                LabelZh: "作曲家 Clark Aboud 官方页（StS2 独立 OST 尚未上架）",
                LabelEn: "Composer Clark Aboud Official Bandcamp (StS2 OST not yet released)",
                IsExactTrackLink: false);
        }

        return null;
    }

    public void OnGameTrackStarted(string? rawPath, TrackSourceKind sourceKind = TrackSourceKind.GameFmod, string? variantNote = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return;

        string cleanRaw = rawPath.Trim();
        string trackId = JukeboxConfigStore.NormalizeTrackKey(cleanRaw);
        bool isZh = SafeIsChinese();
        string title = GameTrackCatalog.ResolveGameTrackTitle(cleanRaw, isZh);

        bool isSameTrack = CurrentGameTrack != null
            && string.Equals(CurrentGameTrack.TrackId, trackId, StringComparison.Ordinal);

        if (!isSameTrack)
        {
            _activePrimaryPhaseNote = variantNote;
            _activeAuxPhaseNote = null;
            _toastedPhaseNotes.Clear();
        }
        else if (!string.IsNullOrWhiteSpace(variantNote))
        {
            _activePrimaryPhaseNote = variantNote;
        }

        string? composedNote = ComposePhaseNote(_activePrimaryPhaseNote, _activeAuxPhaseNote);
        bool sameTrackAndVariant = isSameTrack
            && string.Equals(CurrentGameTrack!.VariantNote, composedNote, StringComparison.Ordinal);

        var trackInfo = new JukeboxTrackInfo(
            TrackId: trackId,
            DisplayTitle: title,
            RawPath: cleanRaw,
            SourceKind: sourceKind,
            Artist: null,
            VariantNote: composedNote);

        CurrentGameTrack = trackInfo;
        RecordCapturedGameTrack(trackInfo);

        ReapplyGameAudioVolume();

        if (!sameTrackAndVariant && !IsLocalAudioActive)
        {
            EmitToastIfEnabled(trackInfo);
        }

        // Only notify active display change when game audio is actually in foreground (avoid hijacking local mode slider).
        if (!IsLocalAudioActive)
        {
            ActiveTrackChanged?.Invoke(trackInfo);
        }
        NotifyStateChanged();
    }

    public void OnGameTrackVariantUpdated(string? parameter, string? value)
    {
        if (CurrentGameTrack == null || string.IsNullOrWhiteSpace(value))
            return;

        string? note = GameTrackCatalog.FormatStringParameterNote(parameter, value, SafeIsChinese(), out bool shouldToast);
        if (string.IsNullOrWhiteSpace(note))
            return;

        ApplyPrimaryPhaseNote(note, shouldToast);
    }

    public void OnGameTrackPhaseUpdated(string? parameter, float value, string? expectedTrackRawPath = null)
    {
        if (CurrentGameTrack == null)
            return;

        // Guard against global Act "Progress" updates clobbering a custom Boss/Event track's phase note.
        if (!string.IsNullOrWhiteSpace(expectedTrackRawPath))
        {
            string expectedId = JukeboxConfigStore.NormalizeTrackKey(expectedTrackRawPath);
            if (!string.Equals(CurrentGameTrack.TrackId, expectedId, StringComparison.Ordinal))
                return;
        }

        string? note = GameTrackCatalog.FormatPhaseParameterNote(parameter, value, SafeIsChinese(), out bool shouldToast);

        // Auxiliary overlays (ringing / beckon / kaiser_crab_direction) are tracked separately so clearing them
        // restores the underlying Boss phase cleanly without clobbering or triggering duplicate P2 toasts.
        if (GameTrackCatalog.IsAuxiliaryPhaseParameter(parameter))
        {
            if (string.Equals(_activeAuxPhaseNote, note, StringComparison.Ordinal))
                return;

            _activeAuxPhaseNote = note;
            CommitComposedPhaseNote(shouldToast: false, toastKey: null);
            return;
        }

        if (string.IsNullOrWhiteSpace(note))
            return;

        ApplyPrimaryPhaseNote(note, shouldToast);
    }

    private void ApplyPrimaryPhaseNote(string note, bool shouldToast)
    {
        if (CurrentGameTrack == null || string.Equals(_activePrimaryPhaseNote, note, StringComparison.Ordinal))
            return;

        _activePrimaryPhaseNote = note;
        CommitComposedPhaseNote(shouldToast, toastKey: note);
    }

    private void CommitComposedPhaseNote(bool shouldToast, string? toastKey)
    {
        if (CurrentGameTrack == null)
            return;

        string? composed = ComposePhaseNote(_activePrimaryPhaseNote, _activeAuxPhaseNote);
        if (string.Equals(CurrentGameTrack.VariantNote, composed, StringComparison.Ordinal))
            return;

        CurrentGameTrack = CurrentGameTrack with { VariantNote = composed };
        RecordCapturedGameTrack(CurrentGameTrack);

        if (shouldToast && !IsLocalAudioActive && !string.IsNullOrWhiteSpace(toastKey) && _toastedPhaseNotes.Add(toastKey))
        {
            EmitToastIfEnabled(CurrentGameTrack);
        }

        NotifyStateChanged();
    }

    private static string? ComposePhaseNote(string? primary, string? aux)
    {
        bool hasP = !string.IsNullOrWhiteSpace(primary);
        bool hasA = !string.IsNullOrWhiteSpace(aux);
        if (hasP && hasA) return $"{primary!.Trim()} · {aux!.Trim()}";
        if (hasP) return primary!.Trim();
        if (hasA) return aux!.Trim();
        return null;
    }

    public void OnGameTrackStopped()
    {
        if (CurrentGameTrack == null)
            return;

        CurrentGameTrack = null;
        _activePrimaryPhaseNote = null;
        _activeAuxPhaseNote = null;
        _toastedPhaseNotes.Clear();

        // Reset FMOD BGM bus multiplier back to 100% baseline so a previous track's custom gain does not leak
        if (!IsLocalAudioActive)
        {
            ReapplyGameAudioVolume();
        }

        NotifyStateChanged();
    }

    /// <summary>
    /// Called from Harmony Prefix on NAudioManager.SetBgmVol(ref float volume).
    /// Passes the live incoming BGM value directly to local playback and BaseLib ModAudio (never reading stale SettingsSave).
    /// </summary>
    public float ComputeEffectiveGameBgmVolumeForHook(float incomingRawGameBgmVol)
    {
        float safeIncoming = float.IsNaN(incomingRawGameBgmVol) || float.IsInfinity(incomingRawGameBgmVol)
            ? GetCurrentRawBgmVolume()
            : incomingRawGameBgmVol;
        float rawBgm = Math.Clamp(safeIncoming, 0f, JukeboxConfigData.MaxTrackVolume);
        _lastObservedGameBgmVol = rawBgm;
        _hasObservedGameBgmVol = true;

        float master = GetCurrentRawMasterVolume();
        if (_localBackend.IsPlaying)
        {
            float localMult = _configStore.GetTrackVolume(CurrentLocalTrack?.TrackId);
            _localBackend.SetVolumeFactors(master, rawBgm, localMult);
        }

        float gameTrackMult = CurrentGameTrack != null
            ? _configStore.GetTrackVolume(CurrentGameTrack.TrackId)
            : JukeboxConfigData.DefaultTrackVolume;
        _gameAudioHost.MuteOrScaleModAudio(IsLocalAudioActive, gameTrackMult, rawBgm);

        if (IsLocalAudioActive)
            return 0f;

        return ComputeEffectiveGameVolume(rawBgm);
    }

    /// <summary>
    /// Called from Harmony Postfix on NAudioManager.SetMasterVol(float volume).
    /// Passes the live incoming Master value directly to local playback and keeps BaseLib ModAudio synced.
    /// </summary>
    public void OnMasterVolumeChanged(float incomingMasterVol)
    {
        float safeIncoming = float.IsNaN(incomingMasterVol) || float.IsInfinity(incomingMasterVol)
            ? GetCurrentRawMasterVolume()
            : incomingMasterVol;
        float rawMaster = Math.Clamp(safeIncoming, 0f, JukeboxConfigData.MaxTrackVolume);
        _lastObservedMasterVol = rawMaster;
        _hasObservedMasterVol = true;

        float bgm = GetCurrentRawBgmVolume();
        if (_localBackend.IsPlaying)
        {
            float localMult = _configStore.GetTrackVolume(CurrentLocalTrack?.TrackId);
            _localBackend.SetVolumeFactors(rawMaster, bgm, localMult);
        }

        float gameTrackMult = CurrentGameTrack != null
            ? _configStore.GetTrackVolume(CurrentGameTrack.TrackId)
            : JukeboxConfigData.DefaultTrackVolume;
        _gameAudioHost.MuteOrScaleModAudio(IsLocalAudioActive, gameTrackMult, bgm);
    }

    /// <summary>
    /// Called from optional reflection Postfix on BaseLib.Audio.ModAudio.UpdateVolumes() so BaseLib never
    /// overrides SpireJukebox's mute state or per-track multiplier.
    /// </summary>
    public void OnExternalModAudioVolumesUpdated()
    {
        float bgm = GetCurrentRawBgmVolume();
        float gameTrackMult = CurrentGameTrack != null
            ? _configStore.GetTrackVolume(CurrentGameTrack.TrackId)
            : JukeboxConfigData.DefaultTrackVolume;
        _gameAudioHost.MuteOrScaleModAudio(IsLocalAudioActive, gameTrackMult, bgm);
    }

    public void SwitchMode(PlaybackMode targetMode, bool autoPlayLocalIfAvailable = true)
    {
        if (Mode == targetMode)
        {
            if (targetMode == PlaybackMode.LocalPlaylist && !_localBackend.IsPlaying && autoPlayLocalIfAvailable && _localTracks.Count > 0)
            {
                PlayLocalIndex(CurrentLocalIndex >= 0 ? CurrentLocalIndex : 0);
            }
            return;
        }

        Config.PlaybackMode = targetMode;
        _configStore.Save();

        if (targetMode == PlaybackMode.GameBgm)
        {
            _consecutiveShortEnds = 0;
            if (_localBackend.IsPlaying)
            {
                _localBackend.Stop();
            }
            LastError = null;
            ReapplyGameAudioVolume();
            if (CurrentGameTrack != null)
            {
                EmitToastIfEnabled(CurrentGameTrack);
            }
        }
        else
        {
            if (autoPlayLocalIfAvailable && _localTracks.Count > 0)
            {
                int idx = CurrentLocalIndex >= 0 && CurrentLocalIndex < _localTracks.Count ? CurrentLocalIndex : 0;
                PlayLocalIndex(idx);
                return;
            }
            ReapplyGameAudioVolume();
        }

        NotifyStateChanged();
    }

    public bool PlayLocalIndex(int index) => PlayLocalIndexInternal(index, isManualTrigger: true, pushHistoryFromIndex: null);

    public bool PlayLocalById(string trackId)
    {
        string norm = JukeboxConfigStore.NormalizeTrackKey(trackId);
        for (int i = 0; i < _localTracks.Count; i++)
        {
            if (string.Equals(_localTracks[i].TrackId, norm, StringComparison.Ordinal))
                return PlayLocalIndexInternal(i, isManualTrigger: true, pushHistoryFromIndex: null);
        }
        return false;
    }

    public void ToggleLocalPlayPause()
    {
        if (_localTracks.Count == 0)
        {
            LastError = SafeIsChinese() ? "本地歌单为空，请先在音乐目录中放入音频文件。" : "Local playlist is empty.";
            NotifyStateChanged();
            return;
        }

        if (Mode != PlaybackMode.LocalPlaylist || !_localBackend.IsPlaying)
        {
            PlayLocalIndexInternal(CurrentLocalIndex >= 0 ? CurrentLocalIndex : 0, isManualTrigger: true, pushHistoryFromIndex: null);
            return;
        }

        bool nextPaused = !_localBackend.IsPaused;
        _localBackend.SetPaused(nextPaused);
        if (!nextPaused)
        {
            _consecutiveShortEnds = 0;
            _lastLocalPlayStartUtc = _utcNowProvider();
        }

        ReapplyGameAudioVolume();
        NotifyStateChanged();
    }

    public void StopLocalPlaybackAndRestoreGameBgm()
    {
        _consecutiveShortEnds = 0;
        if (_localBackend.IsPlaying)
        {
            _localBackend.Stop();
        }
        ReapplyGameAudioVolume();
        NotifyStateChanged();
    }

    public bool PlayNextLocal(bool fromTrackAutoEnd = false)
    {
        if (_localTracks.Count == 0)
            return false;

        int originIndex = CurrentLocalIndex;

        if (fromTrackAutoEnd && LoopMode == LoopMode.RepeatOne && originIndex >= 0)
        {
            return PlayLocalIndexInternal(originIndex, isManualTrigger: false, pushHistoryFromIndex: null);
        }

        int maxAttempts = Math.Min(_localTracks.Count, 5);
        int candidate = originIndex;

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            candidate = PickNextIndex(candidate);
            int? historyOrigin = originIndex >= 0 && candidate != originIndex ? originIndex : null;
            if (PlayLocalIndexInternal(candidate, isManualTrigger: !fromTrackAutoEnd, pushHistoryFromIndex: historyOrigin))
                return true;
        }

        return false;
    }

    public bool PlayPreviousLocal()
    {
        if (_localTracks.Count == 0)
            return false;

        if (LoopMode == LoopMode.Shuffle && _shuffleHistory.Count > 0)
        {
            int prevIdx = _shuffleHistory[_shuffleHistory.Count - 1];
            if (prevIdx >= 0 && prevIdx < _localTracks.Count)
            {
                if (PlayLocalIndexInternal(prevIdx, isManualTrigger: true, pushHistoryFromIndex: null))
                {
                    _shuffleHistory.RemoveAt(_shuffleHistory.Count - 1);
                    return true;
                }
                return false;
            }
            _shuffleHistory.RemoveAt(_shuffleHistory.Count - 1);
        }

        int target = CurrentLocalIndex <= 0 ? _localTracks.Count - 1 : CurrentLocalIndex - 1;
        return PlayLocalIndexInternal(target, isManualTrigger: true, pushHistoryFromIndex: null);
    }

    public LoopMode CycleLoopMode()
    {
        Config.LoopMode = Config.LoopMode switch
        {
            LoopMode.RepeatAll => LoopMode.RepeatOne,
            LoopMode.RepeatOne => LoopMode.Shuffle,
            _ => LoopMode.RepeatAll
        };
        _configStore.Save();
        NotifyStateChanged();
        return Config.LoopMode;
    }

    public float SetTrackVolume(string? rawTrackKey, float volume, bool saveImmediately = true)
    {
        float applied = _configStore.SetTrackVolume(rawTrackKey, volume, saveImmediately);
        string norm = JukeboxConfigStore.NormalizeTrackKey(rawTrackKey);

        if (CurrentLocalTrack != null && string.Equals(CurrentLocalTrack.TrackId, norm, StringComparison.Ordinal) && _localBackend.IsPlaying)
        {
            _localBackend.SetVolumeFactors(GetCurrentRawMasterVolume(), GetCurrentRawBgmVolume(), applied);
        }

        if (CurrentGameTrack != null && string.Equals(CurrentGameTrack.TrackId, norm, StringComparison.Ordinal))
        {
            ReapplyGameAudioVolume();
        }

        if (saveImmediately)
        {
            NotifyStateChanged();
        }
        return applied;
    }

    public void Tick()
    {
        if (!IsLocalAudioActive)
            return;

        if (!_localBackend.PollTrackEnded())
            return;

        double playedSeconds = _lastLocalPlayStartUtc == DateTimeOffset.MinValue
            ? ShortPlayThresholdSeconds
            : (_utcNowProvider() - _lastLocalPlayStartUtc).TotalSeconds;

        if (playedSeconds < ShortPlayThresholdSeconds)
        {
            _consecutiveShortEnds++;
            if (_consecutiveShortEnds >= ShortPlayCircuitBreakerLimit)
            {
                _localBackend.Stop();
                LastError = SafeIsChinese()
                    ? $"连续 {_consecutiveShortEnds} 首曲目播放不足 {ShortPlayThresholdSeconds:F1}s 即结束，已熔断自动切歌（请检查音频文件是否损坏）。"
                    : $"Auto-advance halted after {_consecutiveShortEnds} tracks ended in <{ShortPlayThresholdSeconds:F1}s (check audio files).";
                _logWarn?.Invoke($"[SpireJukebox] Short-play circuit breaker tripped: {LastError}");
                ReapplyGameAudioVolume();
                NotifyStateChanged();
                return;
            }
        }
        else
        {
            _consecutiveShortEnds = 0;
        }

        PlayNextLocal(fromTrackAutoEnd: true);
    }

    public float ComputeEffectiveGameVolume(float? overrideRawBgm = null)
    {
        float rawBgm = overrideRawBgm ?? GetCurrentRawBgmVolume();
        float trackMult = CurrentGameTrack != null
            ? _configStore.GetTrackVolume(CurrentGameTrack.TrackId)
            : JukeboxConfigData.DefaultTrackVolume;
        return Math.Clamp(rawBgm * trackMult, 0f, JukeboxConfigData.MaxTrackVolume);
    }

    public float ComputeEffectiveLocalVolume(
        string? overrideTrackId = null,
        float? overrideRawBgm = null,
        float? overrideRawMaster = null)
    {
        float master = overrideRawMaster ?? GetCurrentRawMasterVolume();
        float bgm = overrideRawBgm ?? GetCurrentRawBgmVolume();
        string? trackKey = overrideTrackId ?? CurrentLocalTrack?.TrackId;
        float trackMult = _configStore.GetTrackVolume(trackKey);
        return LocalVolumeMath.ComputeFmodLinear(master, bgm, trackMult);
    }

    public void ReapplyGameAudioVolume(float? overrideRawBgm = null)
    {
        float rawBgm = overrideRawBgm ?? GetCurrentRawBgmVolume();

        if (IsLocalAudioActive)
        {
            _gameAudioHost.ApplyEffectiveGameBgmVolume(0f);
            _gameAudioHost.MuteOrScaleModAudio(muted: true, 0f, rawBgm);
            return;
        }

        float effective = ComputeEffectiveGameVolume(rawBgm);
        float trackMult = CurrentGameTrack != null
            ? _configStore.GetTrackVolume(CurrentGameTrack.TrackId)
            : JukeboxConfigData.DefaultTrackVolume;
        _gameAudioHost.ApplyEffectiveGameBgmVolume(effective);
        _gameAudioHost.MuteOrScaleModAudio(muted: false, trackMult, rawBgm);
    }

    private bool PlayLocalIndexInternal(int index, bool isManualTrigger, int? pushHistoryFromIndex)
    {
        if (_localTracks.Count == 0)
        {
            LastError = SafeIsChinese() ? "本地歌单为空，请先添加音乐目录并扫描。" : "Local playlist is empty.";
            NotifyStateChanged();
            return false;
        }

        int wrapped = ((index % _localTracks.Count) + _localTracks.Count) % _localTracks.Count;
        var track = _localTracks[wrapped];

        float master = GetCurrentRawMasterVolume();
        float bgm = GetCurrentRawBgmVolume();
        float trackMult = _configStore.GetTrackVolume(track.TrackId);

        if (!_localBackend.PlayFile(track.RawPath, master, bgm, trackMult, out string? error))
        {
            LastError = error ?? (SafeIsChinese() ? "音频解码失败" : "Audio playback failed");
            _logWarn?.Invoke($"[SpireJukebox] Failed playing '{track.RawPath}': {LastError}");
            ReapplyGameAudioVolume();
            NotifyStateChanged();
            return false;
        }

        // Only commit mode, index, shuffle history & disk config AFTER playback actually succeeded!
        if (pushHistoryFromIndex.HasValue && pushHistoryFromIndex.Value >= 0 && pushHistoryFromIndex.Value != wrapped)
        {
            _shuffleHistory.Add(pushHistoryFromIndex.Value);
            if (_shuffleHistory.Count > 64)
                _shuffleHistory.RemoveAt(0);
        }

        if (isManualTrigger)
            _consecutiveShortEnds = 0;

        _lastLocalPlayStartUtc = _utcNowProvider();
        Config.PlaybackMode = PlaybackMode.LocalPlaylist;
        CurrentLocalIndex = wrapped;
        Config.LastLocalTrack = track.RawPath;
        _configStore.Save();

        LastError = null;
        ReapplyGameAudioVolume();
        EmitToastIfEnabled(track);
        ActiveTrackChanged?.Invoke(track);
        _logInfo?.Invoke($"[SpireJukebox] Playing local track ({_localBackend.ActiveEngineName}): {track.RawPath}");
        NotifyStateChanged();
        return true;
    }

    private float GetCurrentRawBgmVolume()
    {
        float settingsVal = _gameAudioHost.GetSettingsBgmVolume();
        if (!float.IsNaN(settingsVal) && settingsVal >= 0f)
            return settingsVal;
        return _hasObservedGameBgmVol ? _lastObservedGameBgmVol : 0.5f;
    }

    private float GetCurrentRawMasterVolume()
    {
        float settingsVal = _gameAudioHost.GetSettingsMasterVolume();
        if (!float.IsNaN(settingsVal) && settingsVal >= 0f)
            return settingsVal;
        return _hasObservedMasterVol ? _lastObservedMasterVol : 1.0f;
    }

    private int PickNextIndex(int fromIndex)
    {
        if (_localTracks.Count <= 1)
            return 0;

        if (LoopMode == LoopMode.Shuffle)
        {
            int next;
            int guard = 0;
            do
            {
                next = _rng.Next(_localTracks.Count);
                guard++;
            } while (next == fromIndex && guard < 16);
            return next;
        }

        return (fromIndex + 1) % _localTracks.Count;
    }

    private void RecordCapturedGameTrack(JukeboxTrackInfo track)
    {
        _capturedGameTracks.RemoveAll(t => string.Equals(t.TrackId, track.TrackId, StringComparison.Ordinal));
        _capturedGameTracks.Insert(0, track);
        if (_capturedGameTracks.Count > MaxCapturedGameTracks)
        {
            _capturedGameTracks.RemoveRange(MaxCapturedGameTracks, _capturedGameTracks.Count - MaxCapturedGameTracks);
        }
    }

    private void EmitToastIfEnabled(JukeboxTrackInfo track)
    {
        if (!Config.ToastEnabled)
            return;

        var toast = GameTrackCatalog.BuildToastData(track, SafeIsChinese(), Config.ToastDurationSeconds);
        ToastRequested?.Invoke(toast);
    }

    private bool SafeIsChinese()
    {
        try { return _isChineseProvider(); }
        catch { return true; }
    }

    private void NotifyStateChanged() => StateChanged?.Invoke();
}
