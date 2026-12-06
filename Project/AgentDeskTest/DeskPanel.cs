using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AgentDeskTest;

/// <summary>What the panel shows for a state — pure, so it is tested without a window.</summary>
public static class DeskView
{
    /// <summary>How long a hands-off state may go without a word before the panel says the test may be stuck.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(2);

    public static (string Icon, string Color, string Banner) Look(DeskPhase phase) => phase switch
    {
        DeskPhase.HandsOff => ("🖐", "#FF5C5C", "마우스·키보드 사용 금지"),
        DeskPhase.Free => ("✅", "#4CD97B", "이제 움직여도 됩니다"),
        DeskPhase.Done => ("✓", "#4CD97B", "E2E 테스트 완료"),
        DeskPhase.Failed => ("✗", "#FF5C5C", "E2E 테스트 실패"),
        _ => ("▶", "#5CB8FF", "진행 중"),
    };

    public static string Elapsed(DeskState s, DateTime nowUtc)
    {
        var t = nowUtc - s.StartedUtc;
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    /// <summary>A warning when the test went quiet while it holds the mouse; null otherwise.</summary>
    public static string? Stale(DeskState s, DateTime nowUtc) =>
        s.Phase == DeskPhase.HandsOff && nowUtc - s.UpdatedUtc > StaleAfter
            ? $"⚠ {(int)(nowUtc - s.UpdatedUtc).TotalMinutes}분째 소식이 없습니다 — 테스트가 멈췄을 수 있습니다"
            : null;

    /// <summary>How long a finished test's summary stays before the panel closes by itself (its ✕ closes it sooner).</summary>
    public static readonly TimeSpan SummaryStays = TimeSpan.FromSeconds(5);

    /// <summary>
    /// When the panel closes by itself: at once on "hide", and <see cref="SummaryStays"/> after a test
    /// finished. The summary used to stay until its ✕ was clicked; operator feedback (2026-12-06): a
    /// panel left up keeps its process alive between runs and has to be dismissed by hand every time.
    /// </summary>
    public static TimeSpan? CloseAfter(DeskPhase phase) => phase switch
    {
        DeskPhase.Closed => TimeSpan.Zero,
        DeskPhase.Done or DeskPhase.Failed => SummaryStays,
        _ => null,
    };

    public static bool Finished(DeskPhase phase) => phase is DeskPhase.Done or DeskPhase.Failed;

    /// <summary>The summary line of a finished test: "2/2 통과 · 00:41", or the failures counted.</summary>
    public static string Summary(DeskState s)
    {
        var total = s.Results.Count;
        var passed = s.Results.Count(r => r.Pass);
        var took = Elapsed(s, s.UpdatedUtc);
        if (total == 0) return $"소요 {took}";
        return passed == total ? $"{passed}/{total} 통과 · 소요 {took}" : $"{total - passed}건 실패 · {passed}/{total} 통과 · 소요 {took}";
    }

    /// <summary>The lower-right corner of the work area (taskbar excluded), <paramref name="margin"/> in from both edges. Pixels.</summary>
    public static PixelPoint Corner(PixelRect workArea, PixelSize size, int margin) =>
        new(workArea.Right - size.Width - margin, workArea.Bottom - size.Height - margin);
}

/// <summary>
/// The panel: lower-right, always on top, never focused. While the test runs it takes no clicks (the
/// test's mouse goes through it); when the test finishes it shows the summary and becomes clickable, and
/// its ✕ closes it. It polls the state file five times a second; "hide" or a missing file closes it too.
/// </summary>
internal sealed class DeskPanel : Window
{
    private readonly IDeskPlatform _platform;
    private readonly Border _frame;
    private readonly TextBlock _header, _clock, _icon, _banner, _message, _step, _note, _summary;
    private readonly StackPanel _results;
    private readonly Button _close;
    private bool _clickable;
    private readonly DispatcherTimer _timer;
    private long _seq = -1;
    private DateTime? _closeAt;
    private long _returnWindow;
    private DateTime? _handBackUntil;

    public DeskPanel(IDeskPlatform platform)
    {
        _platform = platform;
        Title = "agent-desk-test";
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Background = Brush.Parse("#15181D");
        WindowStartupLocation = WindowStartupLocation.Manual;

        TextBlock Text(double size, string color, FontWeight weight = FontWeight.Normal) =>
            new() { FontSize = size, Foreground = Brush.Parse(color), FontWeight = weight, TextWrapping = TextWrapping.Wrap };

        _header = Text(11, "#9AA4B2", FontWeight.SemiBold);
        _clock = Text(11, "#9AA4B2");
        _clock.HorizontalAlignment = HorizontalAlignment.Right;
        _icon = Text(26, "#FFFFFF");
        _icon.VerticalAlignment = VerticalAlignment.Center;
        _banner = Text(17, "#FFFFFF", FontWeight.Bold);
        _message = Text(13, "#E6E9EE");
        _step = Text(11, "#9AA4B2");
        _note = Text(11, "#FFB84C");

        _summary = Text(13, "#E6E9EE", FontWeight.SemiBold);
        _results = new StackPanel { Spacing = 2, Margin = new Thickness(0, 4, 0, 0) };
        _close = new Button
        {
            Content = "✕", FontSize = 13, Padding = new Thickness(8, 2), Margin = new Thickness(10, -4, -6, 0),
            Background = Brushes.Transparent, Foreground = Brush.Parse("#9AA4B2"), IsVisible = false,
            VerticalAlignment = VerticalAlignment.Top,
        };
        ToolTip.SetTip(_close, "닫기");
        _close.Click += (_, _) => CloseByPerson();

        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 0, 0, 6) };
        top.Children.Add(_header);
        Grid.SetColumn(_clock, 1);
        top.Children.Add(_clock);
        Grid.SetColumn(_close, 2);
        top.Children.Add(_close);

        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(_banner);
        text.Children.Add(_message);
        var body = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        body.Children.Add(_icon);
        body.Children.Add(text);

        var stack = new StackPanel { Spacing = 4, MinWidth = 300, MaxWidth = 460 };
        stack.Children.Add(top);
        stack.Children.Add(body);
        stack.Children.Add(_step);
        stack.Children.Add(_summary);
        stack.Children.Add(_results);
        stack.Children.Add(_note);

        _frame = new Border { BorderThickness = new Thickness(0, 0, 0, 0), Padding = new Thickness(16, 12), Child = stack };
        var outer = new Border { BorderThickness = new Thickness(0, 0, 5, 0), Child = _frame };   // the colour bar faces the screen edge
        Content = outer;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick();
        Opened += (_, _) =>
        {
            _platform.MakeOverlay(this);
            // A window system that made the panel's process active at launch (macOS) hands the focus
            // straight back to the window recorded at "show".
            if (DeskState.TryLoad(out var first) && first is { ReturnWindow: not 0 })
            {
                _returnWindow = first.ReturnWindow;
                _handBackUntil = DateTime.UtcNow.AddSeconds(3);
                if (_platform.PanelStarted(_returnWindow)) _handBackUntil = null;
            }
            if (_handBackUntil is null) DeskState.MarkPanelSettled();
            Tick();
            _timer.Start();
        };
        SizeChanged += (_, _) => PlaceInCorner();
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        if (_handBackUntil is { } until && (now > until || _platform.PanelStarted(_returnWindow)))
        {
            _handBackUntil = null;
            DeskState.MarkPanelSettled();
        }
        if (!DeskState.TryLoad(out var state)) return;   // being replaced this instant
        if (state is null) { Close(); return; }          // no file: no test
        if (state.Seq != _seq)
        {
            _seq = state.Seq;
            Render(state);
            _closeAt = DeskView.CloseAfter(state.Phase) is { } after ? now + after : null;
        }
        _clock.Text = DeskView.Elapsed(state, DeskView.Finished(state.Phase) ? state.UpdatedUtc : now);
        var stale = DeskView.Stale(state, now);
        _note.Text = stale ?? "";
        _note.IsVisible = stale is not null;
        if (_closeAt is { } at && now >= at) Close();
    }

    private void Render(DeskState s)
    {
        var (icon, color, banner) = DeskView.Look(s.Phase);
        var brush = Brush.Parse(color);
        ((Border)Content!).BorderBrush = brush;
        _header.Text = $"E2E TEST · {s.Title}";
        _icon.Text = icon;
        _icon.Foreground = brush;
        _banner.Text = banner;
        _banner.Foreground = brush;
        _message.Text = s.Message;
        _message.IsVisible = s.Message.Length > 0;
        _step.Text = s.Step.Length > 0 ? $"단계 {s.Step}" : "";
        _step.IsVisible = s.Step.Length > 0;

        var finished = DeskView.Finished(s.Phase);
        _summary.Text = finished ? DeskView.Summary(s) : "";
        _summary.IsVisible = finished;
        _results.Children.Clear();
        if (finished)
            foreach (var r in s.Results)
                _results.Children.Add(new TextBlock
                {
                    Text = $"{(r.Pass ? "✓" : "✗")}  {r.Text}",
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brush.Parse(r.Pass ? "#9BE3B4" : "#FF8A8A"),
                });
        _results.IsVisible = finished && s.Results.Count > 0;
        _close.IsVisible = finished;
        // Clicks pass through while the test drives the mouse; the summary must take the ✕.
        if (finished != _clickable)
        {
            _clickable = finished;
            _platform.SetClickThrough(this, !finished);
        }
        PlaceInCorner();
    }

    /// <summary>✕: the person has read it. The state says so, so "status" and the next test see a closed panel.</summary>
    private void CloseByPerson()
    {
        if (DeskState.TryLoad(out var s) && s is not null)
            try { (s with { Phase = DeskPhase.Closed, Seq = s.Seq + 1, UpdatedUtc = DateTime.UtcNow }).Save(); } catch { }
        Close();
    }

    private void PlaceInCorner()
    {
        var screen = Screens.Primary ?? Screens.ScreenFromWindow(this);
        if (screen is null) return;
        var size = PixelSize.FromSize(Bounds.Size, screen.Scaling);
        Position = DeskView.Corner(screen.WorkingArea, size, (int)(16 * screen.Scaling));
    }
}
