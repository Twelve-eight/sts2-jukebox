using Godot;
using SpireJukebox.Audio;
using SpireJukebox.Core;

namespace SpireJukebox.UI;

/// <summary>
/// Persistent CanvasLayer (Layer = 95) hosted under NGame.Instance:
/// - Renders the animated spinning vinyl + golden tonearm dock icon in any of the 4 screen corners (default BottomLeft)
/// - Supports click to expand/collapse JukeboxPanel AND drag to fine-tune position (persisted in config.json)
/// - Hosts the GalGame-style NowPlayingToast alongside the icon
/// - Polls track completion smoothly in _Process
/// </summary>
internal sealed partial class JukeboxOverlay : CanvasLayer
{
    private const float IconSize = 64f;
    private const float EdgeMargin = 20f;
    private const float DragThresholdPx = 6f;
    private const double TickIntervalSeconds = 0.20;

    private readonly JukeboxController _controller;
    private readonly GameAudioBridge _audioBridge;

    private Control _rootCanvas = null!;
    private Control _dockIcon = null!;
    private TextureRect _plinthRect = null!;
    private TextureRect _vinylRect = null!;
    private TextureRect _tonearmRect = null!;
    private NowPlayingToast _toast = null!;
    private JukeboxPanel _panel = null!;

    private bool _pointerDown;
    private bool _dragging;
    private Vector2 _dragStartMouse;
    private Vector2 _dragStartOffset;
    private double _tickAccum;
    private bool _iconHovered;

    public JukeboxOverlay(JukeboxController controller, GameAudioBridge audioBridge)
    {
        _controller = controller;
        _audioBridge = audioBridge;
    }

    public override void _Ready()
    {
        Name = "SpireJukeboxOverlay";
        Layer = 95;

        _rootCanvas = new Control
        {
            Name = "SpireJukeboxRoot",
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _rootCanvas.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_rootCanvas);

        var textures = VinylIconFactory.CreateAll();

        // 1. Draggable Phonograph / Vinyl Dock Icon
        _dockIcon = new Control
        {
            Name = "SpireJukeboxDockIcon",
            CustomMinimumSize = new Vector2(IconSize, IconSize),
            Size = new Vector2(IconSize, IconSize),
            MouseFilter = Control.MouseFilterEnum.Stop,
            TooltipText = JukeboxTheme.T(JukeboxTheme.IsChineseRuntime(), "尖塔唱片机（点击展开 / 拖动微调位置）", "SpireJukebox (Click to open / Drag to reposition)")
        };

        _plinthRect = new TextureRect
        {
            Texture = textures.PlinthBase,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Size = new Vector2(IconSize, IconSize),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _dockIcon.AddChild(_plinthRect);

        // Vinyl disc centered cleanly over turntable platter well (47%, 52%)
        float discSize = IconSize * 0.78f;
        _vinylRect = new TextureRect
        {
            Texture = textures.VinylDisc,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Size = new Vector2(discSize, discSize),
            Position = new Vector2(IconSize * 0.47f - discSize * 0.5f, IconSize * 0.52f - discSize * 0.5f),
            PivotOffset = new Vector2(discSize * 0.5f, discSize * 0.5f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _dockIcon.AddChild(_vinylRect);

        // Tonearm anchored at its pivot point (81%, 20%) so it gently swings onto the vinyl when playing!
        _tonearmRect = new TextureRect
        {
            Texture = textures.TonearmOverlay,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            Size = new Vector2(IconSize, IconSize),
            PivotOffset = new Vector2(IconSize * 0.81f, IconSize * 0.20f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _dockIcon.AddChild(_tonearmRect);

        _dockIcon.MouseEntered += OnDockHoverEnter;
        _dockIcon.MouseExited += OnDockHoverExit;
        _dockIcon.GuiInput += OnDockGuiInput;
        _rootCanvas.AddChild(_dockIcon);

        // 2. GalGame-style Now-Playing Toast
        _toast = new NowPlayingToast();
        _toast.Clicked += TogglePanel;
        _rootCanvas.AddChild(_toast);

        // 3. Expandable Native Jukebox Panel
        _panel = new JukeboxPanel(_controller, _audioBridge, textures.MiniVinylDisc)
        {
            Visible = false
        };
        _panel.CornerSelected += OnCornerSelected;
        _panel.ResetOffsetRequested += OnResetOffsetRequested;
        _panel.CloseRequested += () => _panel.Visible = false;
        _panel.LayoutInvalidated += LayoutAll;
        _rootCanvas.AddChild(_panel);

        // Hook controller events
        _controller.ToastRequested += OnControllerToastRequested;
        _controller.ActiveTrackChanged += OnControllerActiveTrackChanged;
        _controller.StateChanged += OnControllerStateChanged;

        var vp = GetViewport();
        if (vp != null)
        {
            vp.SizeChanged += LayoutAll;
        }

        LayoutAll();

        // If a game track was already captured before NGame._Ready (e.g. menu music), show welcome toast once
        if (_controller.CurrentGameTrack != null && _controller.Config.ToastEnabled && _controller.Mode == PlaybackMode.GameBgm)
        {
            var toastData = GameTrackCatalog.BuildToastData(
                _controller.CurrentGameTrack,
                JukeboxTheme.IsChineseRuntime(),
                _controller.Config.ToastDurationSeconds);
            _toast.ShowToast(toastData);
        }
    }

    public override void _ExitTree()
    {
        _controller.ToastRequested -= OnControllerToastRequested;
        _controller.ActiveTrackChanged -= OnControllerActiveTrackChanged;
        _controller.StateChanged -= OnControllerStateChanged;

        var vp = GetViewport();
        if (vp != null)
        {
            vp.SizeChanged -= LayoutAll;
        }
    }

    public override void _Process(double delta)
    {
        float dt = (float)delta;
        bool playing = _controller.IsAnyMusicPlaying;

        // Smooth spinning vinyl record + gentle tonearm engagement
        if (playing)
        {
            _vinylRect.Rotation += dt * 1.15f;
        }

        float targetArmDeg = playing ? 0f : -16f;
        _tonearmRect.RotationDegrees = Mathf.Lerp(_tonearmRect.RotationDegrees, targetArmDeg, Math.Clamp(dt * 7f, 0f, 1f));

        // Subtle hover scale feedback on dock icon
        float targetScale = _iconHovered ? 1.07f : 1.0f;
        _dockIcon.PivotOffset = _dockIcon.Size * 0.5f;
        float curScale = Mathf.Lerp(_dockIcon.Scale.X, targetScale, Math.Clamp(dt * 12f, 0f, 1f));
        _dockIcon.Scale = new Vector2(curScale, curScale);

        // Poll local audio completion at low cadence
        _tickAccum += delta;
        if (_tickAccum >= TickIntervalSeconds)
        {
            _tickAccum = 0;
            _controller.Tick();
        }
    }

    private void OnDockHoverEnter()
    {
        _iconHovered = true;
        _audioBridge.PlayUiHover();
    }

    private void OnDockHoverExit()
    {
        _iconHovered = false;
    }

    private void OnDockGuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left } mb)
        {
            if (mb.Pressed)
            {
                _pointerDown = true;
                _dragging = false;
                _dragStartMouse = mb.GlobalPosition;
                _dragStartOffset = new Vector2(_controller.Config.OffsetX, _controller.Config.OffsetY);
                _dockIcon.AcceptEvent();
            }
            else if (_pointerDown)
            {
                bool wasDragging = _dragging;
                _pointerDown = false;
                _dragging = false;

                if (wasDragging)
                {
                    _controller.ConfigStore.Save();
                }
                else
                {
                    TogglePanel();
                }
                _dockIcon.AcceptEvent();
            }
        }
        else if (@event is InputEventMouseMotion mm && _pointerDown)
        {
            Vector2 delta = mm.GlobalPosition - _dragStartMouse;
            if (!_dragging && delta.Length() >= DragThresholdPx)
            {
                _dragging = true;
            }

            if (_dragging)
            {
                Vector2 nextOffset = _dragStartOffset + delta;
                _controller.Config.OffsetX = nextOffset.X;
                _controller.Config.OffsetY = nextOffset.Y;
                LayoutAll();
                if (MathF.Abs(_controller.Config.OffsetX - nextOffset.X) > 0.5f
                    || MathF.Abs(_controller.Config.OffsetY - nextOffset.Y) > 0.5f)
                {
                    _dragStartMouse = mm.GlobalPosition;
                    _dragStartOffset = new Vector2(_controller.Config.OffsetX, _controller.Config.OffsetY);
                }
                _dockIcon.AcceptEvent();
            }
        }
    }

    private void TogglePanel()
    {
        bool opening = !_panel.Visible;
        if (opening)
        {
            _audioBridge.PlayUiClick();
            _panel.RefreshAll();
            LayoutAll();
            _panel.Visible = true;
        }
        else
        {
            _audioBridge.PlayUiBack();
            _panel.Visible = false;
        }
    }

    private void OnCornerSelected(CornerAnchor anchor)
    {
        _controller.Config.Corner = anchor;
        _controller.Config.OffsetX = 0f;
        _controller.Config.OffsetY = 0f;
        _controller.ConfigStore.Save();
        LayoutAll();
        _panel.RefreshAll();
    }

    private void OnResetOffsetRequested()
    {
        _controller.Config.OffsetX = 0f;
        _controller.Config.OffsetY = 0f;
        _controller.ConfigStore.Save();
        LayoutAll();
    }

    private void OnControllerToastRequested(ToastDisplayData data)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_toast))
                return;
            LayoutAll();
            _toast.ShowToast(data);
        }).CallDeferred();
    }

    private void OnControllerActiveTrackChanged(JukeboxTrackInfo _)
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_panel))
                return;
            if (_panel.Visible)
                _panel.OnActiveTrackChanged();
        }).CallDeferred();
    }

    private void OnControllerStateChanged()
    {
        if (!GodotObject.IsInstanceValid(this) || !IsInsideTree())
            return;

        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_panel))
                return;
            if (_panel.Visible)
                _panel.RefreshAll();
        }).CallDeferred();
    }

    private void LayoutAll()
    {
        if (!GodotObject.IsInstanceValid(this) || !GodotObject.IsInstanceValid(_dockIcon))
            return;

        Vector2 vpSize = GetViewport()?.GetVisibleRect().Size ?? new Vector2(1920, 1080);
        if (vpSize.X < 200 || vpSize.Y < 200)
            vpSize = new Vector2(1920, 1080);

        Vector2 basePos = _controller.Config.Corner switch
        {
            CornerAnchor.TopLeft => new Vector2(EdgeMargin, EdgeMargin),
            CornerAnchor.TopRight => new Vector2(vpSize.X - IconSize - EdgeMargin, EdgeMargin),
            CornerAnchor.BottomRight => new Vector2(vpSize.X - IconSize - EdgeMargin, vpSize.Y - IconSize - EdgeMargin),
            _ => new Vector2(EdgeMargin, vpSize.Y - IconSize - EdgeMargin)
        };

        Vector2 rawIconPos = basePos + new Vector2(_controller.Config.OffsetX, _controller.Config.OffsetY);
        Vector2 clampedIconPos = new(
            Math.Clamp(rawIconPos.X, 8f, MathF.Max(8f, vpSize.X - IconSize - 8f)),
            Math.Clamp(rawIconPos.Y, 8f, MathF.Max(8f, vpSize.Y - IconSize - 8f)));

        // Persist clamped offset immediately so edge dragging never builds invisible offset debt
        Vector2 clampedOffset = clampedIconPos - basePos;
        _controller.Config.OffsetX = clampedOffset.X;
        _controller.Config.OffsetY = clampedOffset.Y;

        _dockIcon.Position = clampedIconPos;
        _toast.UpdateAnchorPosition(clampedIconPos, _dockIcon.Size, vpSize);

        // Dynamically constrain panel height to viewport & position using actual minimum height
        float dynamicPanelH = Math.Clamp(vpSize.Y - 110f, 320f, JukeboxPanel.PanelHeight);
        float panelW = MathF.Min(JukeboxPanel.PanelWidth, MathF.Max(300f, vpSize.X - 24f));
        _panel.CustomMinimumSize = new Vector2(panelW, dynamicPanelH);
        Vector2 minSize = _panel.GetCombinedMinimumSize();
        float actualPanelW = MathF.Min(MathF.Max(panelW, minSize.X), MathF.Max(300f, vpSize.X - 24f));
        float actualPanelH = MathF.Min(MathF.Max(dynamicPanelH, minSize.Y), MathF.Max(300f, vpSize.Y - 24f));
        _panel.Size = new Vector2(actualPanelW, actualPanelH);

        bool onLeftHalf = (clampedIconPos.X + IconSize * 0.5f) < (vpSize.X * 0.5f);
        bool onBottomHalf = (clampedIconPos.Y + IconSize * 0.5f) >= (vpSize.Y * 0.5f);

        float panelX = onLeftHalf
            ? clampedIconPos.X
            : clampedIconPos.X + IconSize - actualPanelW;
        float panelY = onBottomHalf
            ? clampedIconPos.Y - actualPanelH - 10f
            : clampedIconPos.Y + IconSize + 10f;

        panelX = Math.Clamp(panelX, 12f, MathF.Max(12f, vpSize.X - actualPanelW - 12f));
        panelY = Math.Clamp(panelY, 12f, MathF.Max(12f, vpSize.Y - actualPanelH - 12f));

        _panel.Position = new Vector2(panelX, panelY);
    }
}
