using Godot;
using SpireJukebox.Core;

namespace SpireJukebox.UI;

/// <summary>
/// GalGame-style translucent Now-Playing Toast banner that slides smoothly beside the jukebox icon:
///   Line 1: ♪ Track Title
///   Line 2: [Source] Truncated local full path or game resource path (hover shows full path)
/// Automatically holds for configured duration (pausing while hovered), then smoothly fades out.
/// </summary>
internal sealed partial class NowPlayingToast : PanelContainer
{
    private enum ToastPhase
    {
        Hidden,
        SlidingIn,
        Holding,
        FadingOut
    }

    private const float SlideInDuration = 0.28f;
    private const float FadeOutDuration = 0.45f;
    private const float SlideOffsetPx = 28f;
    private const float ToastWidth = 390f;
    private const float ToastHeight = 62f;

    private Label _titleLabel = null!;
    private Label _pathLabel = null!;
    private ColorRect _accentBar = null!;

    private ToastPhase _phase = ToastPhase.Hidden;
    private float _phaseElapsed;
    private float _holdDuration = JukeboxConfigData.DefaultToastDurationSeconds;
    private Vector2 _targetPos;
    private float _slideSign = -1f; // -1 slides from left->right, +1 slides from right->left

    public event Action? Clicked;

    public override void _Ready()
    {
        Name = "SpireJukeboxNowPlayingToast";
        CustomMinimumSize = new Vector2(ToastWidth, ToastHeight);
        Size = new Vector2(ToastWidth, ToastHeight);
        MouseFilter = MouseFilterEnum.Stop;
        Visible = false;
        Modulate = new Color(1, 1, 1, 0);

        AddThemeStyleboxOverride("panel", JukeboxTheme.MakeBox(
            bgColor: JukeboxTheme.BgToast,
            borderColor: JukeboxTheme.Gold,
            borderWidth: 1,
            cornerRadius: 8,
            padH: 10,
            padV: 7,
            shadowSize: 10));

        var hbox = new HBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore
        };
        hbox.AddThemeConstantOverride("separation", 10);
        AddChild(hbox);

        _accentBar = new ColorRect
        {
            CustomMinimumSize = new Vector2(4, 44),
            Color = JukeboxTheme.GoldBright,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        hbox.AddChild(_accentBar);

        var textCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        textCol.AddThemeConstantOverride("separation", 2);
        hbox.AddChild(textCol);

        _titleLabel = new Label
        {
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 15);
        _titleLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextPrimary);
        textCol.AddChild(_titleLabel);

        _pathLabel = new Label
        {
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Pass
        };
        _pathLabel.AddThemeFontSizeOverride("font_size", 12);
        _pathLabel.AddThemeColorOverride("font_color", JukeboxTheme.TextMuted);
        textCol.AddChild(_pathLabel);
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
        {
            Clicked?.Invoke();
            AcceptEvent();
        }
    }

    public void UpdateAnchorPosition(Vector2 iconPos, Vector2 iconSize, Vector2 viewportSize)
    {
        bool placeRightOfIcon = (iconPos.X + iconSize.X * 0.5f) < (viewportSize.X * 0.5f);
        float gap = 12f;
        float x = placeRightOfIcon
            ? iconPos.X + iconSize.X + gap
            : iconPos.X - ToastWidth - gap;
        float y = iconPos.Y + (iconSize.Y - ToastHeight) * 0.5f;

        x = Math.Clamp(x, 12f, MathF.Max(12f, viewportSize.X - ToastWidth - 12f));
        y = Math.Clamp(y, 12f, MathF.Max(12f, viewportSize.Y - ToastHeight - 12f));

        _targetPos = new Vector2(x, y);
        _slideSign = placeRightOfIcon ? -1f : 1f;

        if (_phase == ToastPhase.Holding)
        {
            Position = _targetPos;
        }
    }

    public void ShowToast(ToastDisplayData data)
    {
        _titleLabel.Text = data.TitleLine;
        _pathLabel.Text = data.PathLine;
        TooltipText = $"{data.TitleLine}\n{data.FullPath}";
        _pathLabel.TooltipText = data.FullPath;

        _accentBar.Color = data.SourceKind switch
        {
            TrackSourceKind.LocalFile => JukeboxTheme.AccentGreen,
            TrackSourceKind.GameModAudio => JukeboxTheme.GoldBright,
            _ => JukeboxTheme.Gold
        };

        _holdDuration = Math.Clamp(data.DurationSeconds, 1.0f, 30.0f);
        _phase = ToastPhase.SlidingIn;
        _phaseElapsed = 0f;
        Visible = true;
        Position = _targetPos + new Vector2(_slideSign * SlideOffsetPx, 0f);
        Modulate = new Color(1, 1, 1, 0);
    }

    public void HideImmediate()
    {
        _phase = ToastPhase.Hidden;
        _phaseElapsed = 0f;
        Visible = false;
        Modulate = new Color(1, 1, 1, 0);
    }

    private bool IsPointerHovering()
    {
        if (!Visible)
            return false;
        var vp = GetViewport();
        return vp != null && GetGlobalRect().HasPoint(vp.GetMousePosition());
    }

    public override void _Process(double delta)
    {
        if (_phase == ToastPhase.Hidden)
            return;

        float dt = (float)delta;
        bool hovered = IsPointerHovering();
        switch (_phase)
        {
            case ToastPhase.SlidingIn:
            {
                _phaseElapsed += dt;
                float t = Math.Clamp(_phaseElapsed / SlideInDuration, 0f, 1f);
                float ease = 1f - MathF.Pow(1f - t, 3f);
                Position = _targetPos + new Vector2(_slideSign * SlideOffsetPx * (1f - ease), 0f);
                Modulate = new Color(1, 1, 1, ease);

                if (t >= 1f)
                {
                    _phase = ToastPhase.Holding;
                    _phaseElapsed = 0f;
                    Position = _targetPos;
                    Modulate = Colors.White;
                }
                break;
            }
            case ToastPhase.Holding:
            {
                if (!hovered)
                    _phaseElapsed += dt;
                if (_phaseElapsed >= _holdDuration)
                {
                    _phase = ToastPhase.FadingOut;
                    _phaseElapsed = 0f;
                }
                break;
            }
            case ToastPhase.FadingOut:
            {
                if (hovered)
                {
                    _phase = ToastPhase.Holding;
                    _phaseElapsed = 0f;
                    Position = _targetPos;
                    Modulate = Colors.White;
                    break;
                }

                _phaseElapsed += dt;
                float t = Math.Clamp(_phaseElapsed / FadeOutDuration, 0f, 1f);
                float ease = t * t;
                Position = _targetPos + new Vector2(_slideSign * SlideOffsetPx * 0.5f * ease, 0f);
                Modulate = new Color(1, 1, 1, 1f - ease);

                if (t >= 1f)
                {
                    HideImmediate();
                }
                break;
            }
        }
    }
}
