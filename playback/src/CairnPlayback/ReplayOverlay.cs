using MegaCrit.Sts2.Core.Helpers;
using Godot;

namespace CairnPlayback;

/// <summary>
/// The replay control panel: step counter, current record, status, first divergence, and Step, Play/Pause,
/// Skip and Stop buttons with a speed slider. Built from plain Godot controls (no script subclasses), attached
/// to the scene root so it survives room and screen changes.
/// </summary>
internal static class ReplayOverlay
{
    private static CanvasLayer? _layer;
    private static Label? _title, _record, _status, _divergence, _speedLabel;
    private static Button? _playPause;
    private static Button? _takeOver;
    private static Label? _attention;
    private static Button? _attentionToggle;
    private static ReplayController? _controller;
    private static ulong _lastRefresh;
    /// <summary>True while <see cref="OnFrame"/> is connected; Godot logs an error when a missing connection is removed.</summary>
    private static bool _frameConnected;

    public static void Show(ReplayController controller)
    {
        Hide();
        _controller = controller;
        var tree = (SceneTree)Engine.GetMainLoop();

        _layer = new CanvasLayer { Layer = 120, Name = "CairnPlaybackOverlay" };
        var panel = new PanelContainer
        {
            AnchorLeft = 1, AnchorRight = 1, AnchorTop = 0, AnchorBottom = 0,
            OffsetLeft = -470, OffsetRight = -12, OffsetTop = 12,
            MouseFilter = Control.MouseFilterEnum.Stop,
        };
        var style = new StyleBoxFlat { BgColor = new Color(0.05f, 0.05f, 0.08f, 0.88f) };
        style.SetCornerRadiusAll(8);
        style.SetContentMarginAll(10);
        panel.AddThemeStyleboxOverride("panel", style);

        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 6);
        _title = MakeLabel(18, new Color(1f, 0.85f, 0.45f));
        _record = MakeLabel(14, new Color(0.85f, 0.85f, 0.9f));
        _status = MakeLabel(14, new Color(0.75f, 0.9f, 1f));
        _divergence = MakeLabel(14, new Color(1f, 0.5f, 0.45f));
        box.AddChild(_title);
        // Stays up for the whole replay, and is there before the first step (a replay starts paused).
        if (controller.Source.Damage is { } damage)
        {
            var warning = MakeLabel(14, new Color(1f, 0.7f, 0.4f));
            warning.Text = damage.Warning();
            box.AddChild(warning);
        }
        box.AddChild(_record);
        box.AddChild(_status);
        box.AddChild(_divergence);
        _attention = MakeLabel(13, new Color(0.8f, 1f, 0.8f));
        box.AddChild(_attention);

        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 6);
        buttons.AddChild(MakeButton("Back", "Go back to the previous decision: the replay starts again at that decision's room and stops at it", () =>
        {
            if (_controller is { } c && StepBack.CanStepBack(c)) TaskHelper.RunSafely(StepBack.RequestAsync(c));
        }));
        buttons.AddChild(MakeButton("Step", "Perform the next recorded decision", () => _controller?.Step()));
        _playPause = MakeButton("Play", "Autoplay at the chosen speed", TogglePlay);
        buttons.AddChild(_playPause);
        _attentionToggle = MakeButton(AttentionText(), "Show what the players looked at and signalled, and what the game offered, as recorded on the tape (spgn-spec E17): the recording player's pile and deck views open for their recorded time", () => { AttentionShow.Enabled = !AttentionShow.Enabled; Refresh(); });
        // Two rows, so the panel stays inside the screen: moving through the tape first, then the rest.
        var more = new HBoxContainer();
        more.AddThemeConstantOverride("separation", 6);
        more.AddChild(_attentionToggle);
        buttons.AddChild(MakeButton("Skip", "Skip the step the replay is stuck on (do it by hand first if needed; your own moves are allowed only while the replay is stuck)", () => _controller?.Skip()));
        // Single player only: in co-op the replay plays every player and cannot hand the run over.
        if (controller.CanTakeOver)
        {
            // Take over pauses the replay; the player's next own move ends it. Until then the same button resumes it.
            _takeOver = MakeButton("Take over", "Pause the replay and play on yourself: your next move ends the replay (the run is not saved). Until then you can press Resume replay", () =>
            {
                if (_controller is not { } c) return;
                if (c.TakeOverPending) c.CancelTakeOver(); else c.TakeOver();
            });
            more.AddChild(_takeOver);
        }
        more.AddChild(MakeButton("Quit", "End the replay and go back to the main menu (nothing is saved)", () =>
        {
            if (_controller is { } c) MegaCrit.Sts2.Core.Helpers.TaskHelper.RunSafely(c.QuitToMenuAsync());
        }));
        box.AddChild(buttons);
        box.AddChild(more);

        var speedRow = new HBoxContainer();
        _speedLabel = MakeLabel(14, Colors.White);
        _speedLabel.CustomMinimumSize = new Vector2(150, 0);
        // Slider position maps to 0.25-16 decisions per second on a log scale.
        var slider = new HSlider
        {
            MinValue = 0, MaxValue = 1, Step = 0.01,
            Value = SliderFromSpeed(controller.Speed),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TooltipText = "Autoplay speed",
        };
        slider.ValueChanged += v =>
        {
            if (_controller != null) _controller.Speed = SpeedFromSlider(v);
            Refresh();
        };
        speedRow.AddChild(_speedLabel);
        speedRow.AddChild(slider);
        box.AddChild(speedRow);

        panel.AddChild(box);
        _layer.AddChild(panel);
        tree.Root.AddChild(_layer);

        controller.Changed += Refresh;
        tree.ProcessFrame += OnFrame;
        _frameConnected = true;
        Refresh();
    }

    public static void Hide()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        if (_frameConnected) tree.ProcessFrame -= OnFrame;
        _frameConnected = false;
        if (_controller != null) _controller.Changed -= Refresh;
        if (_layer != null && GodotObject.IsInstanceValid(_layer)) _layer.QueueFree();
        _layer = null;
        _takeOver = null;
        _controller = null;
    }

    private static double SpeedFromSlider(double v) => 0.25 * Math.Pow(64, v);

    private static double SliderFromSpeed(double s) => Math.Log(s / 0.25) / Math.Log(64);

    private static void TogglePlay()
    {
        if (_controller == null) return;
        if (_controller.Mode == PlaybackMode.Playing) _controller.Pause();
        else _controller.Play();
    }

    private static void OnFrame()
    {
        // The waiting text changes while the controller polls; refresh a few times a second.
        if (Time.GetTicksMsec() - _lastRefresh > 250) Refresh();
    }

    private static void Refresh()
    {
        _lastRefresh = Time.GetTicksMsec();
        var c = _controller;
        if (c == null || _layer == null || !GodotObject.IsInstanceValid(_layer)) return;
        _title!.Text = $"Replay {c.Source.Seed}   step {c.CurrentDecision} / {c.Script.DecisionCount}";
        var step = c.Current;
        _record!.Text = step == null
            ? $"End of tape ({c.Script.Steps.Count} records)"
            : $"Record #{step.Record.Index} of {c.Script.Steps.Count}: {Shorten(step.Record.Describe(), 90)}"
                + (c.Script.IsCoop && Spgn.ReplayScript.OwnerOf(step.Record) is { } owner ? $" [{c.PlayerLabel(owner)}]" : "");
        _status!.Text = (c.TakeOverPending ? "Your next move ends the replay and the run is yours. Press Resume replay to go back to it.\n" : "")
            + (c.Notice is { } notice ? notice + "\n" : "")
            + (c.Seeking ? $"Fast-forwarding to floor {c.SeekFloor} (Pause stops it here)\n" : "")
            + (c.Waiting is { } w ? $"{c.Status}. {w}" : c.Status);
        _divergence!.Text = c.Divergences.Count == 0
            ? "No divergence so far"
            : $"First divergence: {Shorten(c.Divergences[0].Message, 160)}" +
              (c.Divergences[0].Flag is { } flag ? $"\nNote: {Shorten(flag, 200)}" : "") +
              (c.Divergences.Count > 1 ? $"\n({c.Divergences.Count} total, see log)" : "");
        _playPause!.Text = c.Mode == PlaybackMode.Playing ? "Pause" : "Play";
        if (_takeOver != null && GodotObject.IsInstanceValid(_takeOver)) _takeOver.Text = c.TakeOverPending ? "Resume replay" : "Take over";
        _speedLabel!.Text = $"Speed {c.Speed:0.##}/s";
        if (_attentionToggle != null && GodotObject.IsInstanceValid(_attentionToggle)) _attentionToggle.Text = AttentionText();
        _attention!.Text = AttentionShow.Enabled ? string.Join("\n", c.Attention.Lines) : "";
    }

    private static string AttentionText() => AttentionShow.Enabled ? "Attention: on" : "Attention: off";

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "â€¦";

    private static Label MakeLabel(int size, Color color)
    {
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(440, 0) };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    internal static Button MakeButton(string text, string tooltip, Action onPressed)
    {
        var button = new Button { Text = text, TooltipText = tooltip, CustomMinimumSize = new Vector2(80, 34) };
        button.AddThemeFontSizeOverride("font_size", 16);
        button.Pressed += onPressed;
        return button;
    }
}
