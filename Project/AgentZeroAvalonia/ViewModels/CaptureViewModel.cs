using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Agent.Common;
using Agent.Common.Capture;
using Agent.Common.Capture.Windows;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// The Chat capture page — the WPF host's Scrap page (M0019) on this host: pick a Teams, Slack or
/// KakaoTalk window (from the list, by dragging the crosshair onto it, or by HWND), and read its
/// whole conversation into text, optionally only between two dates. The reading is ZeroCommon's
/// <see cref="WindowsChatCapture"/>; the file goes under the data folder's <c>capture/</c>.
/// Windows download builds only (<c>IncludeDesktopControl</c>): it scrolls and types in other
/// programs' windows, which is not a Store edition's business.
/// </summary>
[SupportedOSPlatform("windows")]
public partial class CaptureViewModel : ObservableObject
{
    /// <summary>The preview's cap — the file keeps everything.</summary>
    private const int MaxDisplayChars = 256 * 1024;

    private CancellationTokenSource? _cts;
    private (int X, int Y)? _pickPoint;
    private long _childHwnd;
    private string _fullTree = "";
    private readonly StringBuilder _preview = new();

    public ObservableCollection<ChatWindowItem> Windows { get; } = [];

    [ObservableProperty] private ChatWindowItem? _selectedListWindow;
    [ObservableProperty] private bool _showAllWindows;
    [ObservableProperty] private string _hwndText = "";
    [ObservableProperty] private long _hwnd;
    [ObservableProperty] private string _windowInfo = "Pick a window: choose it in the list, drag the ⊕ onto it, or type its HWND.";
    [ObservableProperty] private string _appLabel = "";
    [ObservableProperty] private bool _scrollUp;
    [ObservableProperty] private DateTime? _since;
    [ObservableProperty] private DateTime? _until;
    [ObservableProperty] private decimal? _delayMs = 200;
    [ObservableProperty] private decimal? _maxAttempts = 500;
    [ObservableProperty] private decimal? _wheelDelta = 3;
    [ObservableProperty] private string _status = "READY";
    [ObservableProperty] private string _capturedText = "";
    [ObservableProperty] private bool _isCapturing;
    [ObservableProperty] private string _lastFile = "";
    [ObservableProperty] private bool _showTree;
    [ObservableProperty] private string _treeText = "";
    [ObservableProperty] private string _treeSearch = "";
    [ObservableProperty] private string _treeCount = "";

    /// <summary>Set by the view: copy text to the clipboard.</summary>
    public Func<string, Task>? ClipboardWriter { get; set; }

    /// <summary>Set by the view: the main window's own handle, so the picker never selects it.</summary>
    public Func<long>? OwnWindow { get; set; }

    public bool HasWindow => Hwnd != 0;
    public bool HasText => CapturedText.Length > 0;
    public string CaptureButtonText => IsCapturing ? "■  STOP" : "▶  CAPTURE";
    public string DirectionText => ScrollUp ? "↑ UP (chat)" : "↓ DOWN (document)";
    public string Folder => CaptureSink.Folder;

    partial void OnHwndChanged(long value) => OnPropertyChanged(nameof(HasWindow));
    partial void OnCapturedTextChanged(string value) => OnPropertyChanged(nameof(HasText));
    partial void OnIsCapturingChanged(bool value) => OnPropertyChanged(nameof(CaptureButtonText));
    partial void OnScrollUpChanged(bool value) => OnPropertyChanged(nameof(DirectionText));
    partial void OnShowAllWindowsChanged(bool value) => RefreshWindows();
    partial void OnTreeSearchChanged(string value) => ApplyTreeFilter();

    partial void OnSelectedListWindowChanged(ChatWindowItem? value)
    {
        if (value is null || value.Hwnd == Hwnd) return;
        _pickPoint = null;
        _childHwnd = 0;
        Select(value.Hwnd);
    }

    [RelayCommand]
    public void RefreshWindows()
    {
        var keep = Hwnd;
        Windows.Clear();
        try
        {
            foreach (var w in CaptureWindowPicker.List(ShowAllWindows))
                if (w.Hwnd != OwnWindow?.Invoke()) Windows.Add(w);
        }
        catch (Exception ex) { Status = "could not list windows: " + ex.Message; }
        if (Windows.Count == 0 && !ShowAllWindows)
            Status = "no Teams, Slack or KakaoTalk window is open — open one, or tick “all windows”";
        SelectedListWindow = Windows.FirstOrDefault(w => w.Hwnd == keep);
    }

    /// <summary>The picker's drag ended over <paramref name="root"/> (the view did the hit test).</summary>
    public void PickedByDrag(long root, long child, int x, int y)
    {
        if (root == 0 || root == OwnWindow?.Invoke()) { Status = "drop the ⊕ on another program's window"; return; }
        _pickPoint = (x, y);
        _childHwnd = child;
        Select(root);
        Status = $"picked at ({x},{y})";
    }

    public void Hovered(long root)
    {
        if (root != 0 && root != OwnWindow?.Invoke()) Status = $"over 0x{root:X8} — release to pick";
    }

    [RelayCommand]
    private void SelectByHwnd()
    {
        var input = HwndText.Trim();
        long value;
        var ok = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.TryParse(input.AsSpan(2), NumberStyles.HexNumber, null, out value)
            : long.TryParse(input, out value);
        if (!ok) { Status = "an HWND is a number, decimal or 0x…"; return; }
        _pickPoint = null;
        _childHwnd = 0;
        Select(value);
    }

    private void Select(long hwnd)
    {
        var info = CaptureWindow.Read(hwnd);
        if (info is null) { Status = $"0x{hwnd:X8} is not a window"; return; }
        Hwnd = hwnd;
        HwndText = $"0x{hwnd:X8}";
        // Picked by drag, HWND or CLI: show it in the list too (no re-select — the handler skips the same hwnd).
        SelectedListWindow = Windows.FirstOrDefault(w => w.Hwnd == hwnd);
        WindowInfo = info.Describe();
        AppLabel = info.App.Label;
        ScrollUp = info.App.DefaultDirection == CaptureDirection.Up;
        Status = info.App.Kind switch
        {
            ChatAppKind.KakaoTalk => "KakaoTalk — open the chat room in its own window; it is read by copying (Ctrl+A / Ctrl+C)",
            ChatAppKind.Teams or ChatAppKind.Slack => $"{info.App.Label} — open the channel or chat to capture first",
            _ => $"selected: {info.ClassName} — {info.Title}",
        };
        TreeText = "";
        TreeCount = "";
        _fullTree = "";
        if (ShowTree) _ = ScanTreeAsync();
    }

    [RelayCommand]
    private void ToggleDirection() => ScrollUp = !ScrollUp;

    // Concurrent: the same button is STOP while a capture runs, and a running AsyncRelayCommand
    // would otherwise disable it.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task CaptureAsync()
    {
        if (IsCapturing) { _cts?.Cancel(); Status = "stopping…"; return; }
        if (Hwnd == 0) { Status = "pick a window first"; return; }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsCapturing = true;
        CaptureSink? sink = null;
        try
        {
            for (var i = 3; i > 0; i--)
            {
                Status = $"capture starts in {i}s — hands off the mouse and keyboard until it ends…";
                await Task.Delay(1000, ct);
            }
            ClearText();
            sink = new CaptureSink();
            LastFile = sink.FilePath;
            sink.ChunkWritten += chunk => Dispatcher.UIThread.Post(() => Append(chunk));

            var options = new CaptureOptions(
                DelayMs: (int)(DelayMs ?? 200),
                MaxAttempts: (int)(MaxAttempts ?? 500),
                DeltaMultiplier: (int)(WheelDelta ?? 3),
                FilterStartDate: Since?.Date,
                FilterEndDate: Until?.Date,
                Direction: ScrollUp ? CaptureDirection.Up : CaptureDirection.Down);

            var progress = new Progress<string>(m => Status = m);
            var result = await WindowsChatCapture.CaptureAsync(Hwnd, options, ct, progress, sink, _pickPoint, _childHwnd);

            // The preview filled with raw chunks as the scroll went; show the cleaned (and filtered) text.
            if (result.HasText)
            {
                sink.Replace(result.Text);
                SetText(result.Text);
            }
            Status = result.HasText
                ? $"done — {result.Text.Length:N0} chars via {result.Strategy} → {sink.FilePath}"
                : ct.IsCancellationRequested ? "stopped — nothing was captured" : "no text could be captured from this window";
            AppLogger.Log($"[Capture] page: {result.Strategy}, {result.Text.Length} chars, {sink.FilePath}");
        }
        catch (OperationCanceledException) { Status = "cancelled"; }
        catch (Exception ex)
        {
            Status = "error: " + ex.Message;
            AppLogger.LogError("[Capture] page capture failed", ex);
        }
        finally
        {
            sink?.Dispose();
            _cts?.Dispose();
            _cts = null;
            IsCapturing = false;
        }
    }

    private void Append(string chunk)
    {
        _preview.Append(chunk);
        if (_preview.Length > MaxDisplayChars)
        {
            var remove = _preview.Length - MaxDisplayChars + MaxDisplayChars / 4;
            _preview.Remove(0, remove);
            _preview.Insert(0, "[…earlier text is in the file…]\n");
        }
        CapturedText = _preview.ToString();
    }

    private void SetText(string text)
    {
        _preview.Clear();
        Append(text);
    }

    [RelayCommand]
    private void ClearText()
    {
        _preview.Clear();
        CapturedText = "";
    }

    [RelayCommand]
    private async Task CopyAsync()
    {
        if (CapturedText.Length == 0 || ClipboardWriter is null) return;
        // The whole capture when the preview was cut — the file has it all.
        var text = File.Exists(LastFile) && CapturedText.StartsWith("[…", StringComparison.Ordinal)
            ? await File.ReadAllTextAsync(LastFile) : CapturedText;
        await ClipboardWriter(text);
        Status = $"copied {text.Length:N0} chars";
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Status = "could not open the folder: " + ex.Message; }
    }

    partial void OnShowTreeChanged(bool value)
    {
        if (value && Hwnd != 0 && _fullTree.Length == 0) _ = ScanTreeAsync();
    }

    [RelayCommand]
    private async Task ScanTreeAsync()
    {
        if (Hwnd == 0) return;
        TreeCount = "(scanning…)";
        var hwnd = Hwnd;
        var scan = await Task.Run(() => UiaTreeScanner.Scan(hwnd));
        if (hwnd != Hwnd) return;
        _fullTree = scan?.Text ?? "";
        TreeCount = scan is null ? "(no elements)" : $"({scan.NodeCount:N0} nodes{(scan.Truncated ? ", cut" : "")})";
        ApplyTreeFilter();
    }

    private void ApplyTreeFilter()
        => TreeText = string.IsNullOrWhiteSpace(TreeSearch) ? _fullTree : UiaTreeScanner.Filter(_fullTree, TreeSearch.Trim());

    /// <summary><c>-cli capture …</c> — see <c>Cli/CaptureVerbs.cs</c> for the verbs.</summary>
    public string Snapshot() => System.Text.Json.JsonSerializer.Serialize(new
    {
        ok = true,
        hwnd = Hwnd,
        app = AppLabel,
        capturing = IsCapturing,
        status = Status,
        direction = ScrollUp ? "up" : "down",
        since = Since?.ToString("yyyy-MM-dd"),
        until = Until?.ToString("yyyy-MM-dd"),
        chars = CapturedText.Length,
        file = LastFile,
    });

    public void SetHwnd(long hwnd) { _pickPoint = null; _childHwnd = 0; Select(hwnd); }

    public void StartFromCli(bool? up, DateTime? since, DateTime? until)
    {
        if (up.HasValue) ScrollUp = up.Value;
        if (since.HasValue) Since = since;
        if (until.HasValue) Until = until;
        if (!IsCapturing) CaptureCommand.Execute(null);
    }

    public void StopFromCli() { if (IsCapturing) _cts?.Cancel(); }
}
