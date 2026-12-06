using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Agent.Common.Capture.Windows;

/// <summary>What a capture produced and which strategy produced it.</summary>
public sealed record CaptureResult(string Text, string Strategy)
{
    public static readonly CaptureResult Empty = new("", "none");
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>
/// Reads the conversation out of another program's window — Teams, Slack, KakaoTalk or any
/// window whose text UI Automation or the keyboard can reach. A port of the WPF host's
/// <c>TextCaptureService</c> + <c>ChromiumTextCapture</c> (Scrap page, M0019, verified there on
/// all three apps), on <see cref="Uia"/> instead of System.Windows.Automation.
///
/// <para>Strategies, in the order tried:</para>
/// <list type="number">
///   <item><b>KakaoTalk</b> — its messages are native-drawn and invisible to UI Automation, so the
///     chat area is clicked and read with Ctrl+A / Ctrl+C, scrolling up between copies.</item>
///   <item><b>Chromium</b> (Teams, Slack, Electron, WebView2) — the Document/Edit elements' text,
///     then a wheel-scrolling walk of their descendants.</item>
///   <item><b>TextPattern</b> on the window.</item>
///   <item><b>Scroll areas</b> — the scrollable regions (the one under the pick point first), wheel-scrolled.</item>
///   <item><b>Keyboard + clipboard</b> — Ctrl+Home/End, PageDown/Up, Ctrl+A/C each step.</item>
///   <item><b>ScrollPattern</b> walk, then <b>WM_VSCROLL</b> + WM_GETTEXT for old Win32 boxes.</item>
/// </list>
///
/// <para>Everything but TextPattern moves the real pointer or presses real keys in the target,
/// which is why the capture brings that window to the front first and stops scrolling when the
/// foreground changes (the person took the screen back). The person's clipboard is restored
/// after a clipboard strategy.</para>
/// </summary>
[SupportedOSPlatform("windows")]
public static class WindowsChatCapture
{
    private static void Log(string message) => AppLogger.Log(message);

    /// <summary>
    /// Capture the whole conversation the window can scroll through, filtered to the date range
    /// when one is set. <paramref name="pickPoint"/> (screen pixels) is where the person dropped the
    /// picker — the region under it is preferred and KakaoTalk is clicked there.
    /// </summary>
    public static async Task<CaptureResult> CaptureAsync(long hwnd, CaptureOptions options, CancellationToken ct,
        IProgress<string>? progress = null, CaptureSink? sink = null, (int X, int Y)? pickPoint = null, long childHwnd = 0)
    {
        var opts = options.Clamped();
        var raw = await Task.Run(() => CaptureCore((IntPtr)hwnd, (IntPtr)childHwnd, opts, ct, progress, sink, pickPoint), CancellationToken.None);
        var text = CapturedText.Clean(raw.Text);
        if (opts.HasDateFilter && text.Length > 0)
        {
            progress?.Report("applying the date range…");
            text = CaptureDateFilter.FilterByDateRange(text, opts.FilterStartDate, opts.FilterEndDate);
        }
        return raw with { Text = text };
    }

    /// <summary>
    /// What the window shows now, without scrolling — the AI mode's quick <c>chat_read</c>. KakaoTalk
    /// still needs one click + Ctrl+A/C (nothing else reaches its messages); the others are read
    /// through UI Automation only and are not touched.
    /// </summary>
    public static CaptureResult ReadVisible(long hwnd, CancellationToken ct)
    {
        var h = (IntPtr)hwnd;
        var cls = CaptureNative.ClassName(h);
        var app = ChatApps.Detect(cls, CaptureNative.ProcessName(h));
        if (app.Kind == ChatAppKind.KakaoTalk)
        {
            var text = KakaoCopyOnce(h, ct);
            return text is null ? CaptureResult.Empty : new CaptureResult(CapturedText.Clean(text), "kakao-clipboard");
        }
        var uia = Uia.Instance;
        var root = uia.FromHandle(h);
        if (root is null) return CaptureResult.Empty;
        if (app.Framework == UiFramework.Chromium)
        {
            var content = ContentElements(uia, root, ct);
            var best = "";
            foreach (var el in content)
            {
                ct.ThrowIfCancellationRequested();
                var lines = new List<string>();
                CollectDescendantText(uia, el, new HashSet<string>(), lines);
                var joined = string.Join(Environment.NewLine, lines);
                if (joined.Length > best.Length) best = joined;
            }
            if (best.Length > 0) return new CaptureResult(CapturedText.Clean(best), "uia-document");
        }
        var doc = Uia.DocumentText(root);
        if (!string.IsNullOrWhiteSpace(doc)) return new CaptureResult(CapturedText.Clean(doc), "text-pattern");
        var all = new List<string>();
        CollectVisibleText(uia, root, new HashSet<string>(), all, ct);
        return all.Count == 0 ? CaptureResult.Empty : new CaptureResult(CapturedText.Clean(string.Join(Environment.NewLine, all)), "uia-tree");
    }

    // ── the strategy chain ────────────────────────────────────────────────────────────

    private static CaptureResult CaptureCore(IntPtr hwnd, IntPtr child, CaptureOptions opts, CancellationToken ct,
        IProgress<string>? progress, CaptureSink? sink, (int X, int Y)? pick)
    {
        var cls = CaptureNative.ClassName(hwnd);
        var app = ChatApps.Detect(cls, CaptureNative.ProcessName(hwnd));
        Log($"[Capture] start | hwnd=0x{hwnd:X8} child=0x{child:X8} class=\"{cls}\" app={app.Kind} dir={opts.Direction}");
        var partial = "";
        try
        {
            // Every strategy but TextPattern scrolls or types in the window, so it must be in front.
            if (CaptureNative.GetForegroundWindow() != hwnd)
            {
                CaptureWindowPicker.BringToFront((long)hwnd);
                Thread.Sleep(500);
            }

            if (app.Kind == ChatAppKind.KakaoTalk)
            {
                progress?.Report("KakaoTalk — reading with copy (Ctrl+A / Ctrl+C)…");
                var kakao = KakaoClipboardCapture(hwnd, child, opts, ct, progress, pick);
                if (!string.IsNullOrWhiteSpace(kakao))
                {
                    sink?.WriteAll(kakao);
                    return new CaptureResult(kakao, "kakao-clipboard");
                }
                if (ct.IsCancellationRequested) return CaptureResult.Empty;
                progress?.Report("copy capture got nothing — trying the other strategies…");
            }

            if (app.Framework == UiFramework.Chromium)
            {
                progress?.Report($"{app.Label} — reading through UI Automation…");
                var chromium = ChromiumCapture(hwnd, opts, ct, progress, sink, pick);
                if (!string.IsNullOrWhiteSpace(chromium))
                {
                    if (chromium.Length > partial.Length) partial = chromium;
                    if (!ct.IsCancellationRequested) return new CaptureResult(chromium, "uia-document");
                }
                if (ct.IsCancellationRequested) return new CaptureResult(partial, "uia-document (stopped)");
                progress?.Report("UI Automation found no content element — trying the other strategies…");
            }

            ct.ThrowIfCancellationRequested();
            progress?.Report("trying TextPattern…");
            var root = Uia.Instance.FromHandle(hwnd);
            var text = root is null ? null : Uia.DocumentText(root);
            if (!string.IsNullOrWhiteSpace(text)) { sink?.WriteAll(text); return new CaptureResult(text, "text-pattern"); }

            ct.ThrowIfCancellationRequested();
            progress?.Report("trying the scroll areas…");
            text = ScrollAreaCapture(hwnd, opts, ct, progress, pick);
            if (!string.IsNullOrWhiteSpace(text)) { sink?.WriteAll(text); return new CaptureResult(text, "scroll-area"); }

            ct.ThrowIfCancellationRequested();
            progress?.Report("trying keyboard + clipboard…");
            text = ClipboardScrollCapture(hwnd, opts, ct, progress, sink);
            if (!string.IsNullOrWhiteSpace(text)) return new CaptureResult(text, "keyboard-clipboard"); // chunks already written

            ct.ThrowIfCancellationRequested();
            progress?.Report("trying ScrollPattern…");
            text = ScrollPatternWalk(hwnd, opts, ct, progress);
            if (!string.IsNullOrWhiteSpace(text)) { sink?.WriteAll(text); return new CaptureResult(text, "scroll-pattern"); }

            ct.ThrowIfCancellationRequested();
            progress?.Report("trying WM_VSCROLL…");
            text = VScrollCapture(hwnd, opts, ct, progress);
            if (!string.IsNullOrWhiteSpace(text)) { sink?.WriteAll(text); return new CaptureResult(text, "wm-vscroll"); }

            progress?.Report("no text could be captured from this window");
            return CaptureResult.Empty;
        }
        catch (OperationCanceledException)
        {
            Log($"[Capture] stopped — partial {partial.Length} chars");
            return new CaptureResult(partial, "stopped");
        }
    }

    // ── KakaoTalk ─────────────────────────────────────────────────────────────────────

    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    private delegate bool EnumProc(IntPtr hwnd, IntPtr l);

    /// <summary>
    /// Where to click in a KakaoTalk room so Ctrl+A selects the messages: the pick point, else
    /// the deepest picked child, else the room's message list (its largest "List" child), a few
    /// pixels in from the list's left edge — the middle of the list may be a link or a photo.
    /// </summary>
    private static (int X, int Y)? KakaoClickPoint(IntPtr root, IntPtr chat, (int X, int Y)? pick)
    {
        if (pick.HasValue) return pick;
        if (chat != IntPtr.Zero && chat != root && CaptureNative.GetWindowRect(chat, out var cr))
            return (cr.Left + cr.Width / 2, cr.Top + cr.Height / 2);

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        var bestIsList = false;
        EnumChildWindows(root, (h, _) =>
        {
            if (!CaptureNative.IsWindowVisible(h) || !CaptureNative.GetWindowRect(h, out var r)) return true;
            var area = (long)r.Width * r.Height;
            var cls = CaptureNative.ClassName(h);
            if (cls.Contains("Edit", StringComparison.OrdinalIgnoreCase)) return true;   // the input box
            var isList = cls.Contains("List", StringComparison.OrdinalIgnoreCase);
            if ((isList && !bestIsList) || (isList == bestIsList && area > bestArea))
            {
                best = h; bestArea = area; bestIsList = isList;
            }
            return true;
        }, IntPtr.Zero);

        if (best != IntPtr.Zero && CaptureNative.GetWindowRect(best, out var lr) && lr.Width > 40 && lr.Height > 40)
            return (lr.Left + 8, lr.Top + lr.Height / 2);
        if (CaptureNative.GetWindowRect(root, out var rr))
            return (rr.Left + 12, rr.Top + rr.Height / 2);
        return null;
    }

    private static string? KakaoCopyOnce(IntPtr root, CancellationToken ct)
    {
        var point = KakaoClickPoint(root, IntPtr.Zero, null);
        if (point is null) return null;
        var saved = CaptureNative.ReadClipboardText();
        try
        {
            CaptureWindowPicker.BringToFront((long)root);
            Thread.Sleep(300);
            CaptureNative.ClickAt(point.Value.X, point.Value.Y);
            Thread.Sleep(300);
            ct.ThrowIfCancellationRequested();
            return CaptureNative.SelectAllCopy();
        }
        finally
        {
            if (!string.IsNullOrEmpty(saved)) CaptureNative.WriteClipboardText(saved);
        }
    }

    private static string? KakaoClipboardCapture(IntPtr root, IntPtr chat, CaptureOptions opts, CancellationToken ct,
        IProgress<string>? progress, (int X, int Y)? pick)
    {
        var point = KakaoClickPoint(root, chat, pick);
        if (point is null) { Log("[KakaoCapture] no point to click"); return null; }
        var (x, y) = point.Value;
        var saved = CaptureNative.ReadClipboardText();
        try
        {
            CaptureNative.SetForegroundWindow(root);
            Thread.Sleep(300);
            CaptureNative.ClickAt(x, y);
            Thread.Sleep(300);
            ct.ThrowIfCancellationRequested();

            var captured = CaptureNative.SelectAllCopy();
            if (string.IsNullOrEmpty(captured)) { Log("[KakaoCapture] the first Ctrl+A/C copied nothing"); return null; }
            progress?.Report($"KakaoTalk: {captured.Length} chars");
            var best = captured;

            var stagnant = 0;
            const int maxStagnant = 4, wheelBatch = 10;
            for (var round = 0; round < opts.MaxAttempts && stagnant < maxStagnant; round++)
            {
                if (ct.IsCancellationRequested) return best;
                if (CaptureNative.GetForegroundWindow() != root)
                {
                    CaptureNative.SetForegroundWindow(root);
                    Thread.Sleep(300);
                    CaptureNative.ClickAt(x, y);
                    Thread.Sleep(200);
                }
                CaptureNative.SetCursorPos(x, y);
                Thread.Sleep(50);
                for (var w = 0; w < wheelBatch; w++)
                {
                    CaptureNative.Wheel(CaptureNative.WHEEL_DELTA * opts.DeltaMultiplier);
                    Thread.Sleep(50);
                }
                Thread.Sleep(opts.DelayMs);

                captured = CaptureNative.SelectAllCopy();
                if (captured is not null && captured.Length > best.Length)
                {
                    stagnant = 0;
                    best = captured;
                    progress?.Report($"KakaoTalk: scrolling… {best.Length} chars");
                    if (opts.FilterStartDate is { } since && CaptureDateFilter.ShouldStopScrolling(captured.Split('\n'), since))
                        break;
                }
                else stagnant++;
            }
            Log($"[KakaoCapture] done | {best.Length} chars");
            return best;
        }
        finally
        {
            if (!string.IsNullOrEmpty(saved)) CaptureNative.WriteClipboardText(saved);
        }
    }

    // ── Chromium (Teams, Slack, Electron, WebView2) ──────────────────────────────────

    private static IReadOnlyList<IUIAutomationElement> ContentElements(Uia uia, IUIAutomationElement root, CancellationToken ct)
    {
        var list = new List<IUIAutomationElement>();
        void Gather()
        {
            list.Clear();
            foreach (var type in new[] { UiaIds.Document, UiaIds.Edit })
                list.AddRange(uia.FindAll(root, UiaIds.ScopeDescendants, uia.PropertyEquals(UiaIds.ControlTypeProperty, type)));
        }
        Gather();
        if (list.Count == 0)
        {
            // A Chromium window builds its accessibility tree only once something asks for all of it.
            uia.FindAll(root, UiaIds.ScopeDescendants);
            Thread.Sleep(500);
            ct.ThrowIfCancellationRequested();
            Gather();
        }
        return list;
    }

    private static string? ChromiumCapture(IntPtr hwnd, CaptureOptions opts, CancellationToken ct,
        IProgress<string>? progress, CaptureSink? sink, (int X, int Y)? pick)
    {
        var uia = Uia.Instance;
        var root = uia.FromHandle(hwnd);
        if (root is null) return null;
        var content = ContentElements(uia, root, ct);
        Log($"[Chromium] {content.Count} content elements");
        if (content.Count == 0) return null;

        string? best = null;
        foreach (var el in content)
        {
            if (ct.IsCancellationRequested) break;
            var name = Uia.Name(el);
            if (name.Contains("editor is not accessible", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report("⚠ VS Code needs screen-reader mode (Shift+Alt+F1)");
                continue;
            }
            var doc = Uia.DocumentText(el);
            if (!string.IsNullOrWhiteSpace(doc) && doc.Length > (best?.Length ?? 0))
            {
                sink?.WriteAll(doc);
                best = doc;
            }
            var deep = DeepCollect(uia, el, opts, ct, progress, sink, pick);
            if (!string.IsNullOrWhiteSpace(deep) && deep.Length > (best?.Length ?? 0)) best = deep;
        }
        return best;
    }

    private static string? DeepCollect(Uia uia, IUIAutomationElement el, CaptureOptions opts, CancellationToken ct,
        IProgress<string>? progress, CaptureSink? sink, (int X, int Y)? pick)
    {
        var bounds = Uia.Bounds(el);
        var seen = new HashSet<string>();
        var lines = new List<string>();
        if (bounds.IsEmpty)
        {
            CollectDescendantText(uia, el, seen, lines);
            return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : null;
        }

        var scroll = Uia.Pattern<IUIAutomationScrollPattern>(el, UiaIds.ScrollPattern);
        try
        {
            if (scroll is not null && scroll.CurrentVerticallyScrollable != 0)
            {
                scroll.SetScrollPercent(UiaIds.NoScroll, opts.IsReverse ? 100 : 0);
                Thread.Sleep(200);
            }
        }
        catch { /* not scrollable after all */ }

        var fg = CaptureNative.GetForegroundWindow();
        var (sx, sy) = pick is { } p && bounds.Contains(p.X, p.Y) ? p : (bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        CaptureNative.SetCursorPos(sx, sy);
        Thread.Sleep(50);

        CollectDescendantText(uia, el, seen, lines);
        if (lines.Count > 0) sink?.WriteLines(lines);

        const long idleStopMs = 20_000;
        var lastNew = Environment.TickCount64;
        for (var attempt = 0; attempt < opts.MaxAttempts; attempt++)
        {
            if (ct.IsCancellationRequested) break;
            if (CaptureNative.GetForegroundWindow() != fg) { Log("[Chromium] the window lost the foreground — stopping"); break; }

            var delta = CaptureNative.WHEEL_DELTA * opts.DeltaMultiplier;
            CaptureNative.Wheel(opts.IsReverse ? delta : -delta);
            Thread.Sleep(opts.DelayMs);

            var before = lines.Count;
            CollectDescendantText(uia, el, seen, lines);
            if (lines.Count > before)
            {
                var fresh = lines.GetRange(before, lines.Count - before);
                sink?.WriteLines(fresh);
                lastNew = Environment.TickCount64;
                if (opts.FilterStartDate is { } since && CaptureDateFilter.ShouldStopScrolling(fresh, since)) break;
                if (attempt % 5 == 0) progress?.Report($"scrolling… ({attempt}, {lines.Count} lines)");
                continue;
            }
            var idle = Environment.TickCount64 - lastNew;
            if (idle < idleStopMs) continue;
            progress?.Report($"no new text for {idle / 1000}s — stopped");
            break;
        }
        return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : null;
    }

    private static void CollectDescendantText(Uia uia, IUIAutomationElement el, HashSet<string> seen, List<string> lines)
    {
        foreach (var e in uia.FindAll(el, UiaIds.ScopeDescendants))
        {
            var name = Uia.Name(e);
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name)) lines.Add(name);
            var value = Uia.Value(e);
            if (!string.IsNullOrWhiteSpace(value) && seen.Add(value)) lines.Add(value);
        }
    }

    // ── generic strategies ────────────────────────────────────────────────────────────

    private static void CollectVisibleText(Uia uia, IUIAutomationElement root, HashSet<string> seen, List<string> lines, CancellationToken ct)
    {
        var walker = uia.Automation.ContentViewWalker;
        Walk(root, 0);

        void Walk(IUIAutomationElement e, int depth)
        {
            if (depth > 30 || ct.IsCancellationRequested) return;
            var name = Uia.Name(e);
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name)) lines.Add(name);
            var value = Uia.Value(e);
            if (!string.IsNullOrWhiteSpace(value) && seen.Add(value)) lines.Add(value);
            IUIAutomationElement? child;
            try { child = walker.GetFirstChildElement(e); } catch { return; }
            while (child is not null)
            {
                Walk(child, depth + 1);
                try { child = walker.GetNextSiblingElement(child); } catch { break; }
            }
        }
    }

    private static string? ScrollAreaCapture(IntPtr hwnd, CaptureOptions opts, CancellationToken ct, IProgress<string>? progress, (int X, int Y)? pick)
    {
        var uia = Uia.Instance;
        var root = uia.FromHandle(hwnd);
        if (root is null) return null;
        var areas = uia.FindAll(root, UiaIds.ScopeDescendants, uia.PropertyEquals(UiaIds.IsScrollPatternAvailableProperty, true))
            .Select(e => (Element: e, Bounds: Uia.Bounds(e)))
            .Where(a => a.Bounds.Width >= 100 && a.Bounds.Height >= 100)
            .ToList();
        if (areas.Count == 0) return null;

        if (pick is { } p && areas.Where(a => a.Bounds.Contains(p.X, p.Y)).ToList() is { Count: > 0 } under)
            areas = under.OrderBy(a => (long)a.Bounds.Width * a.Bounds.Height).ToList();
        else
            areas = areas.OrderByDescending(a => (long)a.Bounds.Width * a.Bounds.Height).ToList();

        string? best = null;
        foreach (var (el, b) in areas)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                try { el.SetFocus(); }
                catch { CaptureNative.ClickAt(b.Left + b.Width / 2, b.Top + b.Height / 2); }
                Thread.Sleep(200);

                var scroll = Uia.Pattern<IUIAutomationScrollPattern>(el, UiaIds.ScrollPattern);
                try { if (scroll?.CurrentVerticallyScrollable != 0) scroll?.SetScrollPercent(UiaIds.NoScroll, opts.IsReverse ? 100 : 0); }
                catch { }
                Thread.Sleep(100);

                var (sx, sy) = pick is { } pp && b.Contains(pp.X, pp.Y) ? pp : (b.Left + b.Width / 2, b.Top + b.Height / 2);
                CaptureNative.SetCursorPos(sx, sy);
                Thread.Sleep(50);
                var fg = CaptureNative.GetForegroundWindow();

                var seen = new HashSet<string>();
                var lines = new List<string>();
                CollectVisibleText(uia, el, seen, lines, ct);
                var noNew = 0;
                for (var attempt = 0; attempt < opts.MaxAttempts; attempt++)
                {
                    if (ct.IsCancellationRequested || CaptureNative.GetForegroundWindow() != fg) break;
                    double before = -1, after = -1;
                    try { if (scroll is not null) before = scroll.CurrentVerticalScrollPercent; } catch { }
                    var delta = CaptureNative.WHEEL_DELTA * opts.DeltaMultiplier;
                    CaptureNative.Wheel(opts.IsReverse ? delta : -delta);
                    Thread.Sleep(opts.DelayMs);
                    try { if (scroll is not null) after = scroll.CurrentVerticalScrollPercent; } catch { }

                    var trackable = before >= 0 && after >= 0;
                    var moved = trackable && Math.Abs(after - before) >= 0.1;
                    var atEnd = trackable && (opts.IsReverse ? after <= 0.5 : after >= 99.5);

                    var count = lines.Count;
                    CollectVisibleText(uia, el, seen, lines, ct);
                    var gotNew = lines.Count > count;
                    if (gotNew && opts.FilterStartDate is { } since
                        && CaptureDateFilter.ShouldStopScrolling(lines.GetRange(count, lines.Count - count), since)) break;
                    noNew = gotNew ? 0 : noNew + 1;

                    if (trackable ? (moved && !atEnd) : (gotNew || noNew < 5))
                    {
                        if (attempt % 5 == 0) progress?.Report($"scrolling… ({attempt}, {lines.Count} lines)");
                        continue;
                    }

                    // At the end (or nothing new for a while): give late-loading content a moment.
                    var deadline = Environment.TickCount64 + 20_000;
                    var late = false;
                    while (Environment.TickCount64 < deadline && !ct.IsCancellationRequested)
                    {
                        Thread.Sleep(300);
                        var lb = lines.Count;
                        CollectVisibleText(uia, el, seen, lines, ct);
                        if (lines.Count > lb) late = true;
                        if (CaptureNative.GetForegroundWindow() != fg) break;
                    }
                    if (late && !trackable) { noNew = 0; continue; }
                    break;
                }
                var result = string.Join(Environment.NewLine, lines);
                if (result.Length > (best?.Length ?? 0)) best = result;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Log($"[ScrollArea] region failed: {ex.Message}"); }
        }
        return string.IsNullOrWhiteSpace(best) ? null : best;
    }

    private static string? ClipboardScrollCapture(IntPtr hwnd, CaptureOptions opts, CancellationToken ct, IProgress<string>? progress, CaptureSink? sink)
    {
        var saved = CaptureNative.ReadClipboardText();
        try
        {
            CaptureNative.SetForegroundWindow(hwnd);
            Thread.Sleep(300);
            if (CaptureNative.GetWindowRect(hwnd, out var r))
            {
                CaptureNative.ClickAt(r.Left + r.Width / 2, r.Top + r.Height / 2);
                Thread.Sleep(200);
            }
            ct.ThrowIfCancellationRequested();

            CaptureNative.CtrlKey(opts.IsReverse ? CaptureNative.VK_END : CaptureNative.VK_HOME);
            Thread.Sleep(opts.DelayMs);

            var captured = CaptureNative.SelectAllCopy();
            if (string.IsNullOrEmpty(captured)) return null;
            sink?.WriteAll(captured);
            var accumulated = captured;
            var stagnant = 0;
            for (var round = 0; round < opts.MaxAttempts && stagnant < 3; round++)
            {
                if (ct.IsCancellationRequested) return accumulated;
                if (CaptureNative.GetForegroundWindow() != hwnd) { CaptureNative.SetForegroundWindow(hwnd); Thread.Sleep(200); }
                CaptureNative.Key(opts.IsReverse ? CaptureNative.VK_PRIOR : CaptureNative.VK_NEXT);
                Thread.Sleep(opts.DelayMs);

                var next = CaptureNative.SelectAllCopy();
                if (string.IsNullOrEmpty(next) || next.Length <= accumulated.Length) { stagnant++; continue; }
                stagnant = 0;
                string slice;
                if (opts.IsReverse && next.EndsWith(accumulated, StringComparison.Ordinal)) slice = next[..^accumulated.Length];
                else if (!opts.IsReverse && next.StartsWith(accumulated, StringComparison.Ordinal)) slice = next[accumulated.Length..];
                else slice = "\n--- new content ---\n" + next;
                accumulated = next;
                sink?.WriteAll(slice);
                progress?.Report($"step {round + 1} — {accumulated.Length} chars");
            }
            return accumulated;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"[ClipScroll] {ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            if (!string.IsNullOrEmpty(saved)) CaptureNative.WriteClipboardText(saved);
        }
    }

    private static string? ScrollPatternWalk(IntPtr hwnd, CaptureOptions opts, CancellationToken ct, IProgress<string>? progress)
    {
        var uia = Uia.Instance;
        var root = uia.FromHandle(hwnd);
        if (root is null) return null;
        var scroll = Uia.Pattern<IUIAutomationScrollPattern>(root, UiaIds.ScrollPattern);
        try { if (scroll?.CurrentVerticallyScrollable != 0) scroll?.SetScrollPercent(UiaIds.NoScroll, opts.IsReverse ? 100 : 0); } catch { }
        Thread.Sleep(100);

        var seen = new HashSet<string>();
        var lines = new List<string>();
        for (var attempt = 0; attempt < opts.MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var count = lines.Count;
            CollectVisibleText(uia, root, seen, lines, ct);
            if (lines.Count > count && opts.FilterStartDate is { } since
                && CaptureDateFilter.ShouldStopScrolling(lines.GetRange(count, lines.Count - count), since)) break;
            try
            {
                if (scroll is null || scroll.CurrentVerticallyScrollable == 0) break;
                var before = scroll.CurrentVerticalScrollPercent;
                scroll.Scroll(UiaIds.NoAmount, opts.IsReverse ? UiaIds.LargeDecrement : UiaIds.LargeIncrement);
                Thread.Sleep(100);
                var after = scroll.CurrentVerticalScrollPercent;
                if (Math.Abs(after - before) < 0.01 || (opts.IsReverse ? after <= 0.1 : after >= 99.9))
                {
                    CollectVisibleText(uia, root, seen, lines, ct);
                    break;
                }
            }
            catch (COMException) { break; }
            progress?.Report($"scrolling… ({attempt + 1})");
        }
        return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : null;
    }

    private static string? VScrollCapture(IntPtr hwnd, CaptureOptions opts, CancellationToken ct, IProgress<string>? progress)
    {
        CaptureNative.VScroll(hwnd, opts.IsReverse ? CaptureNative.SB_BOTTOM : CaptureNative.SB_TOP);
        Thread.Sleep(100);
        var seen = new HashSet<string>();
        var lines = new List<string>();
        for (var i = 0; i < 200; i++)
        {
            ct.ThrowIfCancellationRequested();
            var text = CaptureNative.ControlText(hwnd);
            foreach (var line in text.Split('\n'))
            {
                var t = line.TrimEnd('\r');
                if (seen.Add(t)) lines.Add(t);
            }
            CaptureNative.VScroll(hwnd, opts.IsReverse ? CaptureNative.SB_PAGEUP : CaptureNative.SB_PAGEDOWN);
            Thread.Sleep(50);
            if (i > 0 && CaptureNative.ControlText(hwnd) == text) break;
            progress?.Report($"WM_VSCROLL… ({i + 1})");
        }
        return lines.Any(l => !string.IsNullOrWhiteSpace(l)) ? string.Join(Environment.NewLine, lines) : null;
    }
}
