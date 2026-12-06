using System.Runtime.InteropServices;
using Agent.Common.Capture;
using Agent.Common.Capture.Windows;

namespace ZeroCommon.Tests;

/// <summary>The portable half of the chat capture: dates, the range filter, cleaning, app detection.</summary>
public class ChatCaptureTests
{
    private static readonly DateTime Today = new(2026, 12, 6);

    [Theory]
    [InlineData("2026년 2월 21일 토요일", 2026, 2, 21)]
    [InlineData("2025-12-28", 2025, 12, 28)]
    [InlineData("02-03 오후 3:12", 2026, 2, 3)]
    [InlineData("어제 오후 9:01", 2026, 12, 5)]
    [InlineData("오늘 오전 8:00", 2026, 12, 6)]
    [InlineData("11월 30일", 2026, 11, 30)]
    public void Dates_the_chat_apps_print_are_read(string line, int y, int m, int d)
        => Assert.Equal(new DateTime(y, m, d), CaptureDateFilter.ExtractDate(line, Today));

    [Theory]
    [InlineData("회의는 2026년에 합니다")]
    [InlineData("13월 40일")]
    [InlineData("")]
    public void A_line_that_does_not_start_with_a_date_has_none(string line)
        => Assert.Null(CaptureDateFilter.ExtractDate(line, Today));

    [Fact]
    public void The_range_keeps_lines_under_dates_inside_it_and_the_sender_above_them()
    {
        var text = string.Join("\n",
            "header before any date",
            "2026-12-01",
            "old message",
            "Kim",
            "2026-12-04",
            "kept message",
            "2026-12-07",
            "too new");
        var kept = CaptureDateFilter.FilterByDateRange(text, new DateTime(2026, 12, 3), new DateTime(2026, 12, 5), Today)
            .Split(Environment.NewLine);
        Assert.Equal(["Kim", "2026-12-04", "kept message"], kept);
    }

    [Fact]
    public void A_filter_that_finds_no_date_keeps_nothing()
        => Assert.Equal("", CaptureDateFilter.FilterByDateRange("no dates\nat all", new DateTime(2026, 1, 1), null, Today));

    [Fact]
    public void Scrolling_stops_only_after_three_short_dates_before_the_start()
    {
        var since = new DateTime(2026, 12, 1);
        Assert.False(CaptureDateFilter.ShouldStopScrolling(["2026-11-30", "2026-11-29"], since, Today));
        Assert.False(CaptureDateFilter.ShouldStopScrolling(["2026-11-30 " + new string('x', 80), "2026-11-29", "2026-11-28"], since, Today));
        Assert.True(CaptureDateFilter.ShouldStopScrolling(["2026-11-30", "11월 29일", "2026년 11월 28일"], since, Today));
    }

    [Fact]
    public void Cleaning_drops_icon_lines_and_replacement_chars_and_keeps_message_gaps()
    {
        var cleaned = CapturedText.Clean("Kim\r\n￼ hello\r\n·\r\n\r\n✓\r\nLee\r\n\r\n");
        Assert.Equal(string.Join(Environment.NewLine, "Kim", " hello", "", "Lee"), cleaned);
    }

    [Fact]
    public void The_tail_is_cut_at_a_line_start()
    {
        var (text, truncated) = CapturedText.Tail("first line\nsecond line\nthird", 14);
        Assert.True(truncated);
        Assert.Equal("third", text);
        Assert.False(CapturedText.Tail("short", 100).Truncated);
    }

    [Theory]
    [InlineData("EVA_Window_Dblclk", "KakaoTalk", ChatAppKind.KakaoTalk, UiFramework.Native)]
    [InlineData("TeamsWebView", "ms-teams", ChatAppKind.Teams, UiFramework.Chromium)]
    [InlineData("Chrome_WidgetWin_1", "Teams", ChatAppKind.Teams, UiFramework.Chromium)]
    [InlineData("Chrome_WidgetWin_1", "slack", ChatAppKind.Slack, UiFramework.Chromium)]
    [InlineData("Chrome_WidgetWin_1", "Code", ChatAppKind.Other, UiFramework.Chromium)]
    [InlineData("FLUTTER_RUNNER_WIN32_WINDOW", "someapp", ChatAppKind.Other, UiFramework.Flutter)]
    [InlineData("Notepad", "notepad", ChatAppKind.Other, UiFramework.Native)]
    public void Chat_apps_are_recognized(string cls, string process, ChatAppKind kind, UiFramework framework)
    {
        var app = ChatApps.Detect(cls, process);
        Assert.Equal(kind, app.Kind);
        Assert.Equal(framework, app.Framework);
        Assert.Equal(kind == ChatAppKind.Other ? CaptureDirection.Down : CaptureDirection.Up, app.DefaultDirection);
    }

    [Fact]
    public void Options_are_clamped_like_the_page_did()
    {
        var o = new CaptureOptions(DelayMs: 1, MaxAttempts: 1_000_000, DeltaMultiplier: 0).Clamped();
        Assert.Equal((50, 9999, 1), (o.DelayMs, o.MaxAttempts, o.DeltaMultiplier));
    }

    [Fact]
    public void The_sink_writes_as_it_goes_and_can_be_replaced_by_the_filtered_text()
    {
        var dir = Path.Combine(Path.GetTempPath(), "azl-capture-" + Guid.NewGuid().ToString("N"));
        try
        {
            var chunks = new List<string>();
            string path;
            using (var sink = new CaptureSink(dir))
            {
                sink.ChunkWritten += chunks.Add;
                sink.WriteLines(["a", "b"]);
                sink.WriteAll("c");
                path = sink.FilePath;
                sink.Replace("filtered");
            }
            Assert.Equal(2, chunks.Count);
            Assert.Equal("filtered", File.ReadAllText(path));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

/// <summary>
/// The hand-declared UI Automation COM interfaces against a real window: a Win32 EDIT this test
/// creates on its own thread. A wrong vtable slot calls the wrong method — these read names,
/// bounds, the Value and Text patterns and walk the tree, so a misplaced slot fails here rather
/// than inside someone's Teams window.
/// </summary>
public class UiaInteropTests
{
    [SkippableFact]
    public void Uia_reads_a_real_edit_box_through_value_text_and_the_tree()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "UI Automation is Windows-only");
        using var edit = TestEditWindow.Start("hello capture\r\n안녕하세요");

        var info = CaptureWindow.Read(edit.Hwnd);
        Assert.NotNull(info);
        Assert.Equal("Edit", info!.ClassName, ignoreCase: true);

        var scan = UiaTreeScanner.Scan(edit.Hwnd, maxDepth: 3);
        Assert.NotNull(scan);
        Assert.True(scan!.NodeCount >= 1);
        Assert.Contains("[Edit]", scan.Text);
        Assert.Matches(@"@\(-?\d+,-?\d+\) \[\d+x\d+\]", scan.Text);   // bounds came through as a RECT

        var read = WindowsChatCapture.ReadVisible(edit.Hwnd, CancellationToken.None);
        Assert.Contains("hello capture", read.Text);
        Assert.Contains("안녕하세요", read.Text);
    }

    [SkippableFact]
    public void Uia_property_conditions_and_the_scroll_pattern_work()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "UI Automation is Windows-only");
        var lines = string.Join("\r\n", Enumerable.Range(1, 200).Select(i => $"line {i}"));
        using var edit = TestEditWindow.Start(lines, scrollbar: true);
        var uia = Uia.Instance;
        var el = uia.FromHandle((IntPtr)edit.Hwnd)!;

        // TreeScope_Element (1): the element itself matches a condition on its own control type…
        Assert.NotNull(uia.FindFirst(el, 1, uia.PropertyEquals(UiaIds.ControlTypeProperty, UiaIds.Edit)));
        Assert.Null(uia.FindFirst(el, 1, uia.PropertyEquals(UiaIds.ControlTypeProperty, UiaIds.Document)));
        // …and a VT_BOOL condition is marshalled too.
        Assert.NotNull(uia.FindFirst(el, 1, uia.PropertyEquals(UiaIds.IsScrollPatternAvailableProperty, true)));

        var scroll = Uia.Pattern<IUIAutomationScrollPattern>(el, UiaIds.ScrollPattern);
        Assert.NotNull(scroll);
        Assert.NotEqual(0, scroll!.CurrentVerticallyScrollable);
        Assert.InRange(scroll.CurrentVerticalViewSize, 0.01, 100);
        Assert.InRange(scroll.CurrentVerticalScrollPercent, 0, 100);
        // The calls reach the right slots and return S_OK. Whether this off-screen EDIT moves is
        // its own business (it does not even move for a direct WM_VSCROLL here) — real scrolling
        // is measured in the chat apps.
        scroll.Scroll(UiaIds.NoAmount, UiaIds.LargeIncrement);
        scroll.SetScrollPercent(UiaIds.NoScroll, 100);
    }

    [SkippableFact]
    public void Uia_walks_the_desktop_root()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "UI Automation is Windows-only");
        var uia = Uia.Instance;
        var root = uia.Automation.GetRootElement();
        Assert.Equal("Pane", Uia.TypeName(root));
        Assert.NotEmpty(uia.FindAll(root, UiaIds.ScopeChildren));
    }

    /// <summary>A visible-off-screen Win32 EDIT on a thread that pumps messages, so UIA's proxy can answer.</summary>
    private sealed class TestEditWindow : IDisposable
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(int ex, string cls, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hwnd, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
        [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

        private const uint WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_VISIBLE = 0x10000000, ES_MULTILINE = 0x0004, WM_QUIT = 0x0012, WS_VSCROLL = 0x00200000;
        private const int WS_EX_TOOLWINDOW = 0x80;

        private readonly Thread _thread;
        private uint _threadId;
        public long Hwnd { get; private set; }

        private TestEditWindow(string text, bool scrollbar)
        {
            using var ready = new ManualResetEventSlim();
            _thread = new Thread(() =>
            {
                _threadId = GetCurrentThreadId();
                // Off screen so nothing flashes on the operator's desktop.
                var h = CreateWindowExW(WS_EX_TOOLWINDOW, "EDIT", text, WS_OVERLAPPEDWINDOW | WS_VISIBLE | ES_MULTILINE | (scrollbar ? WS_VSCROLL : 0),
                    -3000, -3000, 400, 200, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                ShowWindow(h, 4); // SW_SHOWNOACTIVATE: the test host may start hidden, and the first show follows it
                Hwnd = h;
                ready.Set();
                while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                DestroyWindow(h);
            }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            if (Hwnd == 0) throw new InvalidOperationException("the test EDIT window was not created");
        }

        public static TestEditWindow Start(string text, bool scrollbar = false) => new(text, scrollbar);

        public void Dispose()
        {
            PostThreadMessageW(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(TimeSpan.FromSeconds(5));
        }
    }
}
