using Godot;
using SpireJukebox.Audio;
using SpireJukebox.Core;

namespace SpireJukebox.UI;

/// <summary>
/// Expandable native StS2-styled Jukebox Player Panel:
/// - Mode switch (Game BGM / Local Playlist) & 4-corner anchor selector
/// - Now-Playing card with spinning mini vinyl + source badge + hover full path
/// - Per-track independent volume slider (0% ~ 150%) with instant audio apply & JSON persistence
/// - Local playback transport (Prev / Play-Pause / Next / LoopMode / Rescan)
/// - Folder management (add/paste absolute path, remove folder chips)
/// - Live search filter & scrollable track list
/// </summary>
internal sealed partial class JukeboxPanel : PanelContainer
{
    public const float PanelWidth = 448f;
    public const float PanelHeight = 628f;

    private readonly JukeboxController _controller;
    private readonly GameAudioBridge _audioBridge;
    private readonly ImageTexture _miniVinylTex;

    private bool _isZh = true;
    private bool _suppressUiEvents;
    private bool _isDraggingVolumeSlider;
    private string? _inspectedTrackId;
    private string _searchQuery = string.Empty;
    private bool _favoritesOnly;
    private string _statusMessage = string.Empty;
    private bool _statusIsError;
    private float _pendingVolumeSaveTimer = -1f;

    // Cached track-row styles (reused across RebuildTrackList calls)
    private StyleBoxFlat _rowStylePlaying = null!;
    private StyleBoxFlat _rowStyleInspected = null!;
    private StyleBoxFlat _rowStyleNormal = null!;

    // Header
    private Label _headerTitleLabel = null!;
    private Button[] _cornerButtons = null!;
    private Button _resetOffsetButton = null!;
    private Button _closeButton = null!;

    // Mode & Toast row
    private Button _gameModeButton = null!;
    private Button _localModeButton = null!;
    private Button _toastSettingButton = null!;

    // Now-Playing card
    private TextureRect _miniVinylRect = null!;
    private Label _nowTitleLabel = null!;
    private Label _nowPathLabel = null!;
    private Label _nowBadgeLabel = null!;

    // Per-track volume, favorite, scenario & official link controls
    private Label _volTargetLabel = null!;
    private HSlider _volSlider = null!;
    private Label _volPercentLabel = null!;
    private Button _volResetButton = null!;
    private Button _volFavoriteButton = null!;
    private Button _volLinkButton = null!;
    private Label _volScenarioLabel = null!;

    // Transport controls
    private HBoxContainer _transportRow = null!;
    private Button _prevButton = null!;
    private Button _playPauseButton = null!;
    private Button _nextButton = null!;
    private Button _loopModeButton = null!;
    private Button _rescanButton = null!;

    // Local folder management
    private VBoxContainer _folderSection = null!;
    private LineEdit _folderInput = null!;
    private Button _addFolderButton = null!;
    private HFlowContainer _folderChipsContainer = null!;

    // Search & Track list
    private LineEdit _searchInput = null!;
    private Button _favoritesFilterButton = null!;
    private Label _listCountLabel = null!;
    private VBoxContainer _trackListBox = null!;
    private Label _statusFooterLabel = null!;

    public event Action<CornerAnchor>? CornerSelected;
    public event Action? ResetOffsetRequested;
    public event Action? CloseRequested;
    public event Action? LayoutInvalidated;

    public JukeboxPanel(JukeboxController controller, GameAudioBridge audioBridge, ImageTexture miniVinylTex)
    {
        _controller = controller;
        _audioBridge = audioBridge;
        _miniVinylTex = miniVinylTex;
    }

    public override void _Ready()
    {
        Name = "SpireJukeboxPanel";
        Theme = JukeboxTheme.CreateTheme();
        CustomMinimumSize = new Vector2(PanelWidth, PanelHeight);
        Size = new Vector2(PanelWidth, PanelHeight);
        MouseFilter = MouseFilterEnum.Stop;

        AddThemeStyleboxOverride("panel", JukeboxTheme.MakeBox(
            bgColor: JukeboxTheme.BgDeep,
            borderColor: JukeboxTheme.Gold,
            borderWidth: 2,
            cornerRadius: 10,
            padH: 14,
            padV: 12,
            shadowSize: 16));

        _rowStylePlaying = JukeboxTheme.MakeBox(JukeboxTheme.SurfaceSelected, JukeboxTheme.Gold, 1, 5, 8, 4);
        _rowStyleInspected = JukeboxTheme.MakeBox(JukeboxTheme.SurfaceHover, JukeboxTheme.GoldSubtle, 1, 5, 8, 4);
        _rowStyleNormal = JukeboxTheme.MakeBox(new Color(0.135f, 0.143f, 0.157f, 0.92f), null, 0, 5, 8, 4);

        var root = new VBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddThemeConstantOverride("separation", 9);
        AddChild(root);

        BuildHeaderBar(root);
        BuildModeAndToastBar(root);
        BuildNowPlayingCard(root);
        BuildTrackVolumeBar(root);
        BuildTransportBar(root);
        BuildFolderManager(root);
        BuildSearchAndList(root);
        BuildStatusFooter(root);

        RefreshAll();
    }

    public override void _Process(double delta)
    {
        if (_pendingVolumeSaveTimer > 0f)
        {
            _pendingVolumeSaveTimer -= (float)delta;
            if (_pendingVolumeSaveTimer <= 0f)
            {
                _pendingVolumeSaveTimer = -1f;
                _controller.ConfigStore.Save();
                if (Visible)
                    RefreshAll();
            }
        }

        if (!Visible)
            return;

        if (_controller.IsAnyMusicPlaying && _miniVinylRect != null)
        {
            _miniVinylRect.PivotOffset = _miniVinylRect.Size * 0.5f;
            _miniVinylRect.Rotation += (float)delta * 1.25f;
        }
    }

    public override void _ExitTree()
    {
        if (_pendingVolumeSaveTimer > 0f)
        {
            _pendingVolumeSaveTimer = -1f;
            _controller.ConfigStore.Save();
        }
    }

    public void RefreshAll()
    {
        _isZh = JukeboxTheme.IsChineseRuntime();
        _suppressUiEvents = true;
        try
        {
            RefreshHeaderAndModes();
            RefreshNowPlayingCard();
            RefreshVolumeControls();
            RefreshTransportControls();
            RefreshFolderChips();
            RebuildTrackList();
            RefreshStatusFooter();
        }
        finally
        {
            _suppressUiEvents = false;
        }

        LayoutInvalidated?.Invoke();
    }

    public void OnActiveTrackChanged()
    {
        // When a new song starts playing, follow it unless the user is actively dragging the volume slider
        if (!_isDraggingVolumeSlider)
        {
            _inspectedTrackId = null;
        }
        RefreshAll();
    }

    private void BuildHeaderBar(VBoxContainer parent)
    {
        var bar = new HBoxContainer();
        bar.AddThemeConstantOverride("separation", 5);
        parent.AddChild(bar);

        _headerTitleLabel = new Label
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center
        };
        _headerTitleLabel.AddThemeFontSizeOverride("font_size", 17);
        _headerTitleLabel.AddThemeColorOverride("font_color", JukeboxTheme.GoldBright);
        bar.AddChild(_headerTitleLabel);

        string[] glyphs = ["↙", "↖", "↗", "↘"];
        CornerAnchor[] corners = [CornerAnchor.BottomLeft, CornerAnchor.TopLeft, CornerAnchor.TopRight, CornerAnchor.BottomRight];
        _cornerButtons = new Button[4];
        for (int i = 0; i < 4; i++)
        {
            var anchor = corners[i];
            var btn = CreateActionButton(glyphs[i], 30, 28, () => CornerSelected?.Invoke(anchor));
            _cornerButtons[i] = btn;
            bar.AddChild(btn);
        }

        _resetOffsetButton = CreateActionButton("⌖", 30, 28, () => ResetOffsetRequested?.Invoke());
        bar.AddChild(_resetOffsetButton);

        _closeButton = CreateActionButton("×", 30, 28, () =>
        {
            _audioBridge.PlayUiBack();
            CloseRequested?.Invoke();
        }, playDefaultClick: false);
        bar.AddChild(_closeButton);
    }

    private void BuildModeAndToastBar(VBoxContainer parent)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row);

        _gameModeButton = CreateActionButton("", 0, 30, () =>
        {
            _inspectedTrackId = null;
            _controller.SwitchMode(PlaybackMode.GameBgm);
        });
        _gameModeButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_gameModeButton);

        _localModeButton = CreateActionButton("", 0, 30, () =>
        {
            _inspectedTrackId = null;
            _controller.SwitchMode(PlaybackMode.LocalPlaylist);
        });
        _localModeButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_localModeButton);

        _toastSettingButton = CreateActionButton("", 92, 30, CycleToastDuration, playDefaultClick: false);
        row.AddChild(_toastSettingButton);
    }

    private void BuildNowPlayingCard(VBoxContainer parent)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", JukeboxTheme.MakeBox(
            bgColor: JukeboxTheme.Surface,
            borderColor: JukeboxTheme.GoldSubtle,
            borderWidth: 1,
            cornerRadius: 8,
            padH: 10,
            padV: 8));
        parent.AddChild(card);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        card.AddChild(row);

        _miniVinylRect = new TextureRect
        {
            Texture = _miniVinylTex,
            CustomMinimumSize = new Vector2(42, 42),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        row.AddChild(_miniVinylRect);

        var infoCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        infoCol.AddThemeConstantOverride("separation", 2);
        row.AddChild(infoCol);

        var topLine = new HBoxContainer();
        topLine.AddThemeConstantOverride("separation", 6);
        infoCol.AddChild(topLine);

        _nowTitleLabel = new Label
        {
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _nowTitleLabel.AddThemeFontSizeOverride("font_size", 15);
        _nowTitleLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextPrimary);
        topLine.AddChild(_nowTitleLabel);

        _nowBadgeLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _nowBadgeLabel.AddThemeFontSizeOverride("font_size", 11);
        _nowBadgeLabel.AddThemeColorOverride("font_color", JukeboxTheme.GoldBright);
        topLine.AddChild(_nowBadgeLabel);

        _nowPathLabel = new Label
        {
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        _nowPathLabel.AddThemeFontSizeOverride("font_size", 11);
        _nowPathLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
        infoCol.AddChild(_nowPathLabel);
    }

    private void BuildTrackVolumeBar(VBoxContainer parent)
    {
        var box = new PanelContainer();
        box.AddThemeStyleboxOverride("panel", JukeboxTheme.MakeBox(
            bgColor: new Color(0.110f, 0.118f, 0.129f, 0.96f),
            borderColor: JukeboxTheme.GoldSubtle,
            borderWidth: 1,
            cornerRadius: 7,
            padH: 10,
            padV: 7));
        parent.AddChild(box);

        var col = new VBoxContainer();
        col.AddThemeConstantOverride("separation", 4);
        box.AddChild(col);

        var labelRow = new HBoxContainer();
        col.AddChild(labelRow);

        _volTargetLabel = new Label
        {
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _volTargetLabel.AddThemeFontSizeOverride("font_size", 12);
        _volTargetLabel.AddThemeColorOverride("font_color", JukeboxTheme.Gold);
        labelRow.AddChild(_volTargetLabel);

        _volPercentLabel = new Label
        {
            CustomMinimumSize = new Vector2(48, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _volPercentLabel.AddThemeFontSizeOverride("font_size", 12);
        labelRow.AddChild(_volPercentLabel);

        var sliderRow = new HBoxContainer();
        sliderRow.AddThemeConstantOverride("separation", 8);
        col.AddChild(sliderRow);

        _volSlider = new HSlider
        {
            MinValue = 0,
            MaxValue = 150,
            Step = 1,
            Value = 100,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _volSlider.DragStarted += () => _isDraggingVolumeSlider = true;
        _volSlider.ValueChanged += OnVolumeSliderChanged;
        _volSlider.DragEnded += OnVolumeSliderDragEnded;
        sliderRow.AddChild(_volSlider);

        _volResetButton = CreateActionButton("100%", 50, 26, ResetSelectedTrackVolume);
        sliderRow.AddChild(_volResetButton);

        _volFavoriteButton = CreateActionButton("☆", 30, 26, ToggleSelectedTrackFavorite);
        sliderRow.AddChild(_volFavoriteButton);

        _volLinkButton = CreateActionButton("↗", 30, 26, OpenSelectedTrackExternalLink);
        sliderRow.AddChild(_volLinkButton);

        _volScenarioLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MaxLinesVisible = 3,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        _volScenarioLabel.AddThemeFontSizeOverride("font_size", 11);
        _volScenarioLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
        col.AddChild(_volScenarioLabel);
    }

    private void BuildTransportBar(VBoxContainer parent)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 6);
        parent.AddChild(row);
        _transportRow = row;

        _prevButton = CreateActionButton("⏮", 44, 32, () => _controller.PlayPreviousLocal());
        row.AddChild(_prevButton);

        _playPauseButton = CreateActionButton("▶", 74, 32, () => _controller.ToggleLocalPlayPause());
        row.AddChild(_playPauseButton);

        _nextButton = CreateActionButton("⏭", 44, 32, () => _controller.PlayNextLocal());
        row.AddChild(_nextButton);

        _loopModeButton = CreateActionButton("", 0, 32, () => _controller.CycleLoopMode());
        _loopModeButton.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(_loopModeButton);

        _rescanButton = CreateActionButton("", 72, 32, () =>
        {
            int count = _controller.ScanLocalFolders();
            SetStatus(
                JukeboxTheme.T(_isZh, $"扫描完成：共发现 {count} 首本地音频", $"Scan complete: {count} local tracks"),
                isError: false);
            RefreshAll();
        });
        row.AddChild(_rescanButton);
    }

    private void BuildFolderManager(VBoxContainer parent)
    {
        _folderSection = new VBoxContainer();
        _folderSection.AddThemeConstantOverride("separation", 5);
        parent.AddChild(_folderSection);

        var addRow = new HBoxContainer();
        addRow.AddThemeConstantOverride("separation", 6);
        _folderSection.AddChild(addRow);

        _folderInput = new LineEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClearButtonEnabled = true
        };
        _folderInput.TextSubmitted += _ => TryAddFolderFromInput();
        addRow.AddChild(_folderInput);

        _addFolderButton = CreateActionButton("", 74, 30, TryAddFolderFromInput);
        addRow.AddChild(_addFolderButton);

        _folderChipsContainer = new HFlowContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _folderChipsContainer.AddThemeConstantOverride("h_separation", 5);
        _folderChipsContainer.AddThemeConstantOverride("v_separation", 4);
        _folderSection.AddChild(_folderChipsContainer);
    }

    private void BuildSearchAndList(VBoxContainer parent)
    {
        var searchRow = new HBoxContainer();
        searchRow.AddThemeConstantOverride("separation", 8);
        parent.AddChild(searchRow);

        _searchInput = new LineEdit
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClearButtonEnabled = true
        };
        _searchInput.TextChanged += text =>
        {
            _searchQuery = text ?? string.Empty;
            RebuildTrackList();
        };
        searchRow.AddChild(_searchInput);

        _favoritesFilterButton = CreateActionButton("★", 78, 30, () =>
        {
            _favoritesOnly = !_favoritesOnly;
            RefreshAll();
        });
        searchRow.AddChild(_favoritesFilterButton);

        _listCountLabel = new Label
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _listCountLabel.AddThemeFontSizeOverride("font_size", 12);
        _listCountLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
        searchRow.AddChild(_listCountLabel);

        var listFrame = new PanelContainer
        {
            CustomMinimumSize = new Vector2(0, 148),
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        listFrame.AddThemeStyleboxOverride("panel", JukeboxTheme.MakeBox(
            bgColor: new Color(0.092f, 0.098f, 0.110f, 0.96f),
            borderColor: JukeboxTheme.GoldSubtle,
            borderWidth: 1,
            cornerRadius: 7,
            padH: 6,
            padV: 6));
        parent.AddChild(listFrame);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        listFrame.AddChild(scroll);

        _trackListBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _trackListBox.AddThemeConstantOverride("separation", 4);
        scroll.AddChild(_trackListBox);
    }

    private void BuildStatusFooter(VBoxContainer parent)
    {
        _statusFooterLabel = new Label
        {
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        _statusFooterLabel.AddThemeFontSizeOverride("font_size", 11);
        _statusFooterLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
        parent.AddChild(_statusFooterLabel);
    }

    private void RefreshHeaderAndModes()
    {
        _headerTitleLabel.Text = JukeboxTheme.T(_isZh, "♪ 尖塔唱片机", "♪ SpireJukebox");

        string[] cornerTips = _isZh
            ? ["停靠左下角", "停靠左上角", "停靠右上角", "停靠右下角"]
            : ["Dock Bottom-Left", "Dock Top-Left", "Dock Top-Right", "Dock Bottom-Right"];
        CornerAnchor[] corners = [CornerAnchor.BottomLeft, CornerAnchor.TopLeft, CornerAnchor.TopRight, CornerAnchor.BottomRight];
        for (int i = 0; i < 4; i++)
        {
            _cornerButtons[i].TooltipText = cornerTips[i];
            bool active = _controller.Config.Corner == corners[i];
            ApplyHighlightButtonStyle(_cornerButtons[i], active);
        }

        _resetOffsetButton.TooltipText = JukeboxTheme.T(_isZh, "重置拖动偏移", "Reset drag offset");
        _closeButton.TooltipText = JukeboxTheme.T(_isZh, "收起播放器", "Collapse player");

        _gameModeButton.Text = JukeboxTheme.T(_isZh, "游戏原声模式", "Game BGM");
        _localModeButton.Text = JukeboxTheme.T(_isZh, "本地歌单模式", "Local Playlist");
        ApplyHighlightButtonStyle(_gameModeButton, _controller.Mode == PlaybackMode.GameBgm);
        ApplyHighlightButtonStyle(_localModeButton, _controller.Mode == PlaybackMode.LocalPlaylist);

        if (_controller.Config.ToastEnabled)
        {
            int sec = (int)MathF.Round(_controller.Config.ToastDurationSeconds);
            _toastSettingButton.Text = JukeboxTheme.T(_isZh, $"浮窗 {sec}s", $"Toast {sec}s");
        }
        else
        {
            _toastSettingButton.Text = JukeboxTheme.T(_isZh, "浮窗 关", "Toast Off");
        }
        _toastSettingButton.TooltipText = JukeboxTheme.T(_isZh, "切换切歌浮窗停留时间或关闭", "Cycle Now-Playing toast duration");
    }

    private void RefreshNowPlayingCard()
    {
        var active = _controller.ActiveDisplayTrack;
        if (active == null)
        {
            _nowTitleLabel.Text = JukeboxTheme.T(_isZh, "当前无播放曲目", "No Track Playing");
            _nowPathLabel.Text = JukeboxTheme.T(_isZh, "等待游戏切歌或选择本地音乐...", "Waiting for game BGM or local track...");
            _nowPathLabel.TooltipText = string.Empty;
            _nowBadgeLabel.Text = _controller.Mode == PlaybackMode.LocalPlaylist
                ? JukeboxTheme.T(_isZh, "本地待机", "IDLE")
                : JukeboxTheme.T(_isZh, "原声待机", "IDLE");
            return;
        }

        string title = string.IsNullOrWhiteSpace(active.VariantNote)
            ? active.DisplayTitle
            : $"{active.DisplayTitle} ({active.VariantNote})";
        _nowTitleLabel.Text = title;
        _nowTitleLabel.TooltipText = title;
        _nowPathLabel.Text = GameTrackCatalog.FormatPathForDisplay(active.RawPath, 54);
        _nowPathLabel.TooltipText = active.RawPath;

        if (active.SourceKind == TrackSourceKind.LocalFile)
        {
            if (_controller.IsLocalAudioActive)
            {
                _nowBadgeLabel.Text = $"[{_controller.LocalBackend.ActiveEngineName}]";
                _nowBadgeLabel.AddThemeColorOverride("font_color", JukeboxTheme.AccentGreen);
            }
            else if (_controller.LocalBackend.IsPlaying && _controller.LocalBackend.IsPaused)
            {
                _nowBadgeLabel.Text = JukeboxTheme.T(_isZh, "已暂停 · 恢复原声", "PAUSED");
                _nowBadgeLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
            }
            else
            {
                _nowBadgeLabel.Text = JukeboxTheme.T(_isZh, "本地未播放", "STOPPED");
                _nowBadgeLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
            }
        }
        else if (active.SourceKind == TrackSourceKind.GameModAudio)
        {
            _nowBadgeLabel.Text = _controller.IsLocalAudioActive
                ? JukeboxTheme.T(_isZh, "模组原声 · 已静音", "MOD (MUTED)")
                : JukeboxTheme.T(_isZh, "模组原声", "MOD BGM");
            _nowBadgeLabel.AddThemeColorOverride("font_color",
                _controller.IsLocalAudioActive ? JukeboxTheme.TextMuted : JukeboxTheme.GoldBright);
        }
        else
        {
            _nowBadgeLabel.Text = _controller.IsLocalAudioActive
                ? JukeboxTheme.T(_isZh, "游戏原声 · 已静音", "GAME (MUTED)")
                : JukeboxTheme.T(_isZh, "游戏原声", "GAME BGM");
            _nowBadgeLabel.AddThemeColorOverride("font_color",
                _controller.IsLocalAudioActive ? JukeboxTheme.TextMuted : JukeboxTheme.GoldBright);
        }
    }

    private void RefreshVolumeControls()
    {
        var target = ResolveVolumeTargetTrack();
        if (target == null)
        {
            _volTargetLabel.Text = JukeboxTheme.T(_isZh, "单曲独立音量（请先播放或选中曲目）", "Per-Track Volume (select a track)");
            _volSlider.Editable = false;
            _volResetButton.Disabled = true;
            _volFavoriteButton.Disabled = true;
            _volFavoriteButton.Text = "☆";
            _volFavoriteButton.TooltipText = string.Empty;
            ApplyHighlightButtonStyle(_volFavoriteButton, false);
            _volLinkButton.Disabled = true;
            _volLinkButton.TooltipText = string.Empty;
            ApplyHighlightButtonStyle(_volLinkButton, false);
            _volScenarioLabel.Text = JukeboxTheme.T(_isZh, "点击列表曲目可查看触发场景、阶段切换、收藏或外链", "Select any track to inspect trigger scenario, phases, favorite or link");
            _volSlider.SetValueNoSignal(100);
            _volPercentLabel.Text = "100%";
            _volPercentLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
            return;
        }

        float vol = _controller.ConfigStore.GetTrackVolume(target.TrackId);
        int pct = (int)MathF.Round(vol * 100f);
        bool isCustom = _controller.ConfigStore.HasCustomTrackVolume(target.TrackId);
        bool isFav = _controller.IsFavorite(target.TrackId);
        TrackExternalLink? extLink = _controller.ResolveExternalLink(target);
        string? scenario = GameTrackCatalog.ResolveTriggerScenario(target.RawPath, _isZh);

        string shortTitle = target.DisplayTitle.Length > 24
            ? target.DisplayTitle.Substring(0, 23) + "…"
            : target.DisplayTitle;
        string customTag = isCustom ? JukeboxTheme.T(_isZh, " [已记忆]", " [Saved]") : string.Empty;
        _volTargetLabel.Text = JukeboxTheme.T(_isZh, $"单曲音量 · {shortTitle}{customTag}", $"Track Vol · {shortTitle}{customTag}");
        _volTargetLabel.TooltipText = scenario != null
            ? $"{target.DisplayTitle}\n{scenario}\n{target.RawPath}"
            : $"{target.DisplayTitle}\n{target.RawPath}";

        _volSlider.Editable = true;
        _volResetButton.Disabled = !isCustom;
        _volSlider.SetValueNoSignal(pct);
        _volPercentLabel.Text = $"{pct}%";
        _volPercentLabel.AddThemeColorOverride("font_color", isCustom ? JukeboxTheme.GoldBright : JukeboxTheme.TextPrimary);

        _volFavoriteButton.Disabled = false;
        _volFavoriteButton.Text = isFav ? "★" : "☆";
        _volFavoriteButton.TooltipText = isFav
            ? JukeboxTheme.T(_isZh, "取消收藏当前曲目", "Remove from favorites")
            : JukeboxTheme.T(_isZh, "收藏当前曲目", "Add to favorites");
        ApplyHighlightButtonStyle(_volFavoriteButton, isFav);

        _volLinkButton.Disabled = extLink == null;
        _volLinkButton.TooltipText = extLink != null
            ? $"{JukeboxTheme.T(_isZh, extLink.LabelZh, extLink.LabelEn)}\n{extLink.Url}"
            : JukeboxTheme.T(_isZh, "当前曲目暂无外链（可在 config.json 的 track_links 中配置 https:// 链接）", "No external link (add https:// URL under track_links in config.json)");
        ApplyHighlightButtonStyle(_volLinkButton, extLink?.IsExactTrackLink == true);

        if (scenario != null)
        {
            _volScenarioLabel.Text = JukeboxTheme.T(_isZh, $"触发场景：{scenario}", $"Trigger: {scenario}");
            _volScenarioLabel.TooltipText = scenario;
        }
        else if (target.SourceKind == TrackSourceKind.LocalFile)
        {
            _volScenarioLabel.Text = JukeboxTheme.T(_isZh,
                $"本地路径：{GameTrackCatalog.FormatPathForDisplay(target.RawPath, 54)}",
                $"Path: {GameTrackCatalog.FormatPathForDisplay(target.RawPath, 54)}");
            _volScenarioLabel.TooltipText = target.RawPath;
        }
        else
        {
            _volScenarioLabel.Text = JukeboxTheme.T(_isZh, $"资源事件：{target.RawPath}", $"Event: {target.RawPath}");
            _volScenarioLabel.TooltipText = target.RawPath;
        }
    }

    private void RefreshTransportControls()
    {
        bool isLocalPlaying = _controller.IsLocalAudioActive;
        _playPauseButton.Text = isLocalPlaying ? "⏸" : "▶";
        _playPauseButton.TooltipText = isLocalPlaying
            ? JukeboxTheme.T(_isZh, "暂停本地音乐（自动恢复游戏原声）", "Pause local music (restores game BGM)")
            : JukeboxTheme.T(_isZh, "播放本地歌单（自动静音游戏原声）", "Play local playlist (mutes game BGM)");

        _prevButton.TooltipText = JukeboxTheme.T(_isZh, "上一首", "Previous track");
        _nextButton.TooltipText = JukeboxTheme.T(_isZh, "下一首", "Next track");

        _loopModeButton.Text = _controller.LoopMode switch
        {
            LoopMode.RepeatOne => JukeboxTheme.T(_isZh, "🔂 单曲循环", "🔂 Repeat One"),
            LoopMode.Shuffle => JukeboxTheme.T(_isZh, "🔀 随机播放", "🔀 Shuffle"),
            _ => JukeboxTheme.T(_isZh, "🔁 列表循环", "🔁 Repeat All")
        };

        _rescanButton.Text = JukeboxTheme.T(_isZh, "↻ 扫描", "↻ Scan");
        _rescanButton.TooltipText = JukeboxTheme.T(_isZh, "重新扫描所有本地音乐目录", "Rescan local music folders");

        _transportRow.Visible = _controller.Mode == PlaybackMode.LocalPlaylist || _favoritesOnly;
        _folderSection.Visible = _controller.Mode == PlaybackMode.LocalPlaylist && !_favoritesOnly;
        _folderInput.PlaceholderText = JukeboxTheme.T(_isZh, "粘贴本地绝对目录路径，如 D:\\Music", "Paste absolute folder path...");
        _addFolderButton.Text = JukeboxTheme.T(_isZh, "+ 添加", "+ Add");
        _searchInput.PlaceholderText = _favoritesOnly
            ? JukeboxTheme.T(_isZh, "搜索收藏曲目（游戏原声 + 本地）...", "Search favorites (game + local)...")
            : (_controller.Mode == PlaybackMode.LocalPlaylist
                ? JukeboxTheme.T(_isZh, "搜索本地曲名 / 歌手 / 路径...", "Search local title / artist / path...")
                : JukeboxTheme.T(_isZh, "搜索曲名 / 首领中文名(如女王、墨灵) / 触发场景...", "Search track / boss / trigger scenario..."));

        int favCount = _controller.ConfigStore.GetFavoriteCount();
        _favoritesFilterButton.Text = JukeboxTheme.T(_isZh, $"★ 收藏({favCount})", $"★ Fav({favCount})");
        _favoritesFilterButton.TooltipText = _favoritesOnly
            ? JukeboxTheme.T(_isZh, "点击返回全部曲目列表", "Show all tracks")
            : JukeboxTheme.T(_isZh, "仅查看所有已收藏的曲目（游戏原声 + 本地音乐）", "Show only favorited tracks (game + local)");
        ApplyHighlightButtonStyle(_favoritesFilterButton, _favoritesOnly);
    }

    private void RefreshFolderChips()
    {
        foreach (Node child in _folderChipsContainer.GetChildren())
        {
            _folderChipsContainer.RemoveChild(child);
            child.QueueFree();
        }

        if (!_folderSection.Visible)
            return;

        foreach (string folder in _controller.Config.MusicFolders.ToArray())
        {
            string labelName = Path.GetFileName(folder);
            if (string.IsNullOrWhiteSpace(labelName))
                labelName = folder;
            if (labelName.Length > 20)
                labelName = labelName.Substring(0, 19) + "…";

            var chip = new PanelContainer();
            chip.AddThemeStyleboxOverride("panel", JukeboxTheme.MakeBox(
                bgColor: JukeboxTheme.Surface,
                borderColor: JukeboxTheme.GoldSubtle,
                borderWidth: 1,
                cornerRadius: 5,
                padH: 7,
                padV: 2));
            chip.TooltipText = folder;

            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 4);
            chip.AddChild(row);

            var lbl = new Label { Text = $"📁 {labelName}" };
            lbl.AddThemeFontSizeOverride("font_size", 11);
            lbl.AddThemeColorOverride("font_color", JukeboxTheme.TextPrimary);
            row.AddChild(lbl);

            string folderCapture = folder;
            var removeBtn = new Button
            {
                Text = "×",
                Flat = true,
                CustomMinimumSize = new Vector2(18, 18),
                TooltipText = JukeboxTheme.T(_isZh, "移除此目录", "Remove folder")
            };
            removeBtn.AddThemeFontSizeOverride("font_size", 12);
            removeBtn.Pressed += () =>
            {
                _audioBridge.PlayUiBack();
                _controller.ConfigStore.RemoveMusicFolder(folderCapture);
                _controller.ScanLocalFolders();
                SetStatus(JukeboxTheme.T(_isZh, $"已移除目录：{labelName}", $"Removed folder: {labelName}"), false);
                RefreshAll();
            };
            row.AddChild(removeBtn);

            _folderChipsContainer.AddChild(chip);
        }
    }

    private void RebuildTrackList()
    {
        foreach (Node child in _trackListBox.GetChildren())
        {
            _trackListBox.RemoveChild(child);
            child.QueueFree();
        }

        bool isLocal = _controller.Mode == PlaybackMode.LocalPlaylist;
        IReadOnlyList<JukeboxTrackInfo> tracks = _favoritesOnly
            ? _controller.FilterAllFavoriteTracks(_searchQuery)
            : (isLocal
                ? _controller.FilterLocalTracks(_searchQuery)
                : _controller.FilterGameTracks(_searchQuery));

        _listCountLabel.Text = JukeboxTheme.T(_isZh, $"{tracks.Count} 首", $"{tracks.Count}");

        if (tracks.Count == 0)
        {
            bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);
            string emptyText = hasSearch
                ? JukeboxTheme.T(_isZh,
                    $"未找到匹配「{_searchQuery.Trim()}」的曲目。",
                    $"No tracks match \"{_searchQuery.Trim()}\".")
                : (_favoritesOnly
                    ? JukeboxTheme.T(_isZh,
                        "收藏夹还是空的。\n点击任意曲目右侧的 ☆ 即可收藏。",
                        "No favorite tracks yet.\nClick ☆ next to any track to bookmark it.")
                    : (isLocal
                        ? JukeboxTheme.T(_isZh,
                            "未找到音频文件。\n可将 .mp3/.ogg/.wav/.flac 放入上方目录，\n或粘贴自定义文件夹路径后点击「+ 添加」。",
                            "No local tracks found.\nPlace .mp3/.ogg/.wav/.flac files in a folder above\nor paste a folder path and click + Add.")
                        : JukeboxTheme.T(_isZh, "没有匹配的游戏原声曲目。", "No matching game BGM tracks.")));

            var emptyLbl = new Label
            {
                Text = emptyText,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                HorizontalAlignment = HorizontalAlignment.Center,
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            emptyLbl.AddThemeFontSizeOverride("font_size", 12);
            emptyLbl.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
            _trackListBox.AddChild(emptyLbl);
            return;
        }

        string? activeLocalId = _controller.CurrentLocalTrack?.TrackId;
        string? activeGameId = _controller.CurrentGameTrack?.TrackId;
        string? inspectedId = ResolveVolumeTargetTrack()?.TrackId;

        foreach (var track in tracks)
        {
            bool trackIsLocal = track.SourceKind == TrackSourceKind.LocalFile;
            bool isPlayingThis = trackIsLocal
                ? (_controller.IsLocalAudioActive && string.Equals(track.TrackId, activeLocalId, StringComparison.Ordinal))
                : (!_controller.IsLocalAudioActive && string.Equals(track.TrackId, activeGameId, StringComparison.Ordinal));
            bool isInspected = string.Equals(track.TrackId, inspectedId, StringComparison.Ordinal);
            bool isFav = _controller.IsFavorite(track.TrackId);
            bool hasCustomVol = _controller.ConfigStore.HasCustomTrackVolume(track.TrackId);
            int volPct = (int)MathF.Round(_controller.ConfigStore.GetTrackVolume(track.TrackId) * 100f);

            bool hasPhases = !trackIsLocal && GameTrackCatalog.HasDynamicPhases(track.RawPath);
            string? rowScenario = !trackIsLocal ? GameTrackCatalog.ResolveTriggerScenario(track.RawPath, _isZh) : null;

            string prefix = isPlayingThis ? "▶ " : (isInspected ? "◆ " : "♪ ");
            string kindPrefix = _favoritesOnly
                ? (trackIsLocal ? JukeboxTheme.T(_isZh, "[本地] ", "[Local] ") : JukeboxTheme.T(_isZh, "[原声] ", "[Game] "))
                : string.Empty;
            string phaseTag = hasPhases ? JukeboxTheme.T(_isZh, " [分阶段]", " [Phases]") : string.Empty;
            string suffix = hasCustomVol ? $" [{volPct}%]" : string.Empty;

            var rowContainer = new HBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            rowContainer.AddThemeConstantOverride("separation", 4);

            string rowTip = rowScenario != null
                ? $"{track.DisplayTitle}\n{rowScenario}\n{track.RawPath}\n{JukeboxTheme.T(_isZh, $"单曲音量：{volPct}%", $"Track Volume: {volPct}%")}"
                : $"{track.DisplayTitle}\n{track.RawPath}\n{JukeboxTheme.T(_isZh, $"单曲音量：{volPct}%", $"Track Volume: {volPct}%")}";

            var btn = new Button
            {
                Text = $"{prefix}{kindPrefix}{track.DisplayTitle}{phaseTag}{suffix}",
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(0, 30),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                TooltipText = rowTip
            };

            if (isPlayingThis)
            {
                btn.AddThemeStyleboxOverride("normal", _rowStylePlaying);
                btn.AddThemeColorOverride("font_color", JukeboxTheme.GoldBright);
            }
            else if (isInspected)
            {
                btn.AddThemeStyleboxOverride("normal", _rowStyleInspected);
            }
            else
            {
                btn.AddThemeStyleboxOverride("normal", _rowStyleNormal);
            }

            var capturedTrack = track;
            btn.MouseEntered += () => _audioBridge.PlayUiHover();
            btn.Pressed += () =>
            {
                _audioBridge.PlayUiClick();
                if (capturedTrack.SourceKind == TrackSourceKind.LocalFile)
                {
                    _inspectedTrackId = capturedTrack.TrackId;
                    _controller.PlayLocalById(capturedTrack.TrackId);
                }
                else
                {
                    _inspectedTrackId = capturedTrack.TrackId;
                    RefreshVolumeControls();
                    RebuildTrackList();
                    LayoutInvalidated?.Invoke();
                }
            };
            rowContainer.AddChild(btn);

            var favBtn = new Button
            {
                Text = isFav ? "★" : "☆",
                CustomMinimumSize = new Vector2(30, 30),
                TooltipText = isFav
                    ? JukeboxTheme.T(_isZh, "取消收藏", "Remove favorite")
                    : JukeboxTheme.T(_isZh, "加入收藏", "Add favorite")
            };
            favBtn.AddThemeFontSizeOverride("font_size", 14);
            if (isFav)
            {
                favBtn.AddThemeColorOverride("font_color", JukeboxTheme.GoldBright);
                favBtn.AddThemeStyleboxOverride("normal", _rowStylePlaying);
            }
            else
            {
                favBtn.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
                favBtn.AddThemeStyleboxOverride("normal", _rowStyleNormal);
            }
            favBtn.MouseEntered += () => _audioBridge.PlayUiHover();
            favBtn.Pressed += () =>
            {
                bool nowFav = _controller.ToggleFavorite(capturedTrack.TrackId);
                _audioBridge.PlayUiToggle(nowFav);
                SetStatus(
                    nowFav
                        ? JukeboxTheme.T(_isZh, $"已收藏：{capturedTrack.DisplayTitle}", $"Favorited: {capturedTrack.DisplayTitle}")
                        : JukeboxTheme.T(_isZh, $"已取消收藏：{capturedTrack.DisplayTitle}", $"Unfavorited: {capturedTrack.DisplayTitle}"),
                    isError: false);
                RefreshAll();
            };
            rowContainer.AddChild(favBtn);

            _trackListBox.AddChild(rowContainer);
        }
    }

    private void RefreshStatusFooter()
    {
        if (!string.IsNullOrWhiteSpace(_controller.LastError))
        {
            _statusFooterLabel.Text = $"⚠ {_controller.LastError}";
            _statusFooterLabel.TooltipText = _statusFooterLabel.Text;
            _statusFooterLabel.AddThemeColorOverride("font_color", JukeboxTheme.AccentError);
            return;
        }

        if (!string.IsNullOrWhiteSpace(_statusMessage))
        {
            _statusFooterLabel.Text = _statusMessage;
            _statusFooterLabel.TooltipText = _statusMessage;
            _statusFooterLabel.AddThemeColorOverride("font_color", _statusIsError ? JukeboxTheme.AccentError : JukeboxTheme.TextMuted);
            return;
        }

        _statusFooterLabel.Text = JukeboxTheme.T(
            _isZh,
            "提示：拖动左下角黑胶图标可微调位置；切歌浮窗悬停可看完整路径",
            "Tip: Drag the vinyl icon to adjust position; hover toast for full path");
        _statusFooterLabel.TooltipText = _statusFooterLabel.Text;
        _statusFooterLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
    }

    private JukeboxTrackInfo? ResolveVolumeTargetTrack()
    {
        if (!string.IsNullOrEmpty(_inspectedTrackId))
        {
            var localMatch = _controller.LocalTracks.FirstOrDefault(t => string.Equals(t.TrackId, _inspectedTrackId, StringComparison.Ordinal));
            if (localMatch != null) return localMatch;

            var gameMatch = _controller.FilterGameTracks(null, includeVanillaCatalog: true)
                .FirstOrDefault(t => string.Equals(t.TrackId, _inspectedTrackId, StringComparison.Ordinal));
            if (gameMatch != null) return gameMatch;
        }

        return _controller.ActiveDisplayTrack;
    }

    private void OnVolumeSliderChanged(double value)
    {
        if (_suppressUiEvents)
            return;

        var target = ResolveVolumeTargetTrack();
        if (target == null)
            return;

        float linear = (float)(value / 100.0);
        _controller.SetTrackVolume(target.TrackId, linear, saveImmediately: false);
        _pendingVolumeSaveTimer = 0.6f; // debounced save covers keyboard/scroll adjustments too
        int pct = (int)Math.Round(value);
        _volPercentLabel.Text = $"{pct}%";
        _volPercentLabel.AddThemeColorOverride("font_color", pct == 100 ? JukeboxTheme.TextPrimary : JukeboxTheme.GoldBright);
        _volResetButton.Disabled = pct == 100;
    }

    private void OnVolumeSliderDragEnded(bool valueChanged)
    {
        _isDraggingVolumeSlider = false;
        if (valueChanged)
        {
            _pendingVolumeSaveTimer = -1f;
            _controller.ConfigStore.Save();
            RefreshAll();
        }
    }

    private void ResetSelectedTrackVolume()
    {
        var target = ResolveVolumeTargetTrack();
        if (target == null)
            return;

        _controller.SetTrackVolume(target.TrackId, JukeboxConfigData.DefaultTrackVolume, saveImmediately: true);
        RefreshAll();
    }

    private void ToggleSelectedTrackFavorite()
    {
        var target = ResolveVolumeTargetTrack();
        if (target == null)
            return;

        bool nowFav = _controller.ToggleFavorite(target.TrackId);
        SetStatus(
            nowFav
                ? JukeboxTheme.T(_isZh, $"已收藏：{target.DisplayTitle}", $"Favorited: {target.DisplayTitle}")
                : JukeboxTheme.T(_isZh, $"已取消收藏：{target.DisplayTitle}", $"Unfavorited: {target.DisplayTitle}"),
            isError: false);
        RefreshAll();
    }

    private void OpenSelectedTrackExternalLink()
    {
        var target = ResolveVolumeTargetTrack();
        TrackExternalLink? link = _controller.ResolveExternalLink(target);
        if (link == null)
            return;

        string? safeUrl = GameTrackCatalog.TrySanitizeExternalUrl(link.Url);
        if (safeUrl == null)
            return;

        Error err = OS.ShellOpen(safeUrl);
        if (err == Error.Ok)
        {
            SetStatus(
                JukeboxTheme.T(_isZh, $"已在浏览器打开：{safeUrl}", $"Opened in browser: {safeUrl}"),
                isError: false);
        }
        else
        {
            SetStatus(
                JukeboxTheme.T(_isZh, $"无法打开链接（{err}）：{safeUrl}", $"Failed to open link ({err}): {safeUrl}"),
                isError: true);
        }
        RefreshStatusFooter();
    }

    private void CycleToastDuration()
    {
        var cfg = _controller.Config;
        if (!cfg.ToastEnabled)
        {
            cfg.ToastEnabled = true;
            cfg.ToastDurationSeconds = 5.0f;
            _audioBridge.PlayUiToggle(true);
        }
        else if (cfg.ToastDurationSeconds < 4.0f)
        {
            cfg.ToastEnabled = false;
            _audioBridge.PlayUiToggle(false);
        }
        else if (cfg.ToastDurationSeconds < 6.5f)
        {
            cfg.ToastDurationSeconds = 8.0f;
            _audioBridge.PlayUiClick();
        }
        else
        {
            cfg.ToastDurationSeconds = 3.0f;
            _audioBridge.PlayUiClick();
        }

        _controller.ConfigStore.Save();
        RefreshHeaderAndModes();
    }

    private void TryAddFolderFromInput()
    {
        string raw = _folderInput.Text ?? string.Empty;
        string normalized = JukeboxConfigStore.NormalizeFolderPath(raw);
        if (normalized.Length == 0)
            return;

        if (!Directory.Exists(normalized))
        {
            SetStatus(JukeboxTheme.T(_isZh, $"目录不存在：{normalized}", $"Folder not found: {normalized}"), isError: true);
            RefreshStatusFooter();
            return;
        }

        bool added = _controller.ConfigStore.AddMusicFolder(normalized, saveImmediately: true);
        int total = _controller.ScanLocalFolders();
        _folderInput.Text = string.Empty;
        SetStatus(
            added
                ? JukeboxTheme.T(_isZh, $"已添加目录，当前共 {total} 首本地音频", $"Folder added ({total} tracks total)")
                : JukeboxTheme.T(_isZh, $"目录已在列表中，已刷新（{total} 首）", $"Folder already added; rescanned ({total} tracks)"),
            isError: false);
        RefreshAll();
    }

    private void SetStatus(string message, bool isError)
    {
        _statusMessage = message;
        _statusIsError = isError;
    }

    private Button CreateActionButton(string text, float minWidth, float minHeight, Action onClick, bool playDefaultClick = true)
    {
        var btn = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(minWidth, minHeight)
        };
        btn.MouseEntered += () => _audioBridge.PlayUiHover();
        btn.Pressed += () =>
        {
            if (playDefaultClick)
                _audioBridge.PlayUiClick();
            onClick();
        };
        return btn;
    }

    private static void ApplyHighlightButtonStyle(Button button, bool highlighted)
    {
        if (highlighted)
        {
            button.AddThemeStyleboxOverride("normal", JukeboxTheme.MakeBox(JukeboxTheme.SurfaceSelected, JukeboxTheme.GoldBright, 2, 6, 8, 4));
            button.AddThemeColorOverride("font_color", JukeboxTheme.GoldBright);
        }
        else
        {
            button.RemoveThemeStyleboxOverride("normal");
            button.RemoveThemeColorOverride("font_color");
        }
    }
}
