using System.Globalization;
using Agent.Common;
using Agent.Common.Platform;

namespace AgentZeroAvalonia.ViewModels;

/// <summary>
/// The Chat capture page's wiring — compiled only with <c>DESKTOP_CONTROL</c> (the Windows download
/// builds; the Store MSIX passes <c>IncludeDesktopControl=false</c>).
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>The Chat capture page; null off Windows or if it could not be built.</summary>
    public CaptureViewModel? Capture { get; private set; }

    partial void InitCapture()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { Capture = new CaptureViewModel(); }
        catch (Exception ex) { AppLogger.LogError("[Capture] page init failed", ex); }
    }

    /// <summary>
    /// <c>-cli capture status | windows [--all] | select &lt;hwnd&gt; | start [--up|--down] [--from d] [--to d] | stop | text | open</c>.
    /// </summary>
    public string CaptureCommand(string verb, string arg, bool up, bool down, string from, string to, bool all)
    {
        if (!OperatingSystem.IsWindows() || Capture is not { } cap) return CliIpcProtocol.ErrorJson("chat capture is not available in this build");
        switch (verb)
        {
            case "" or "status":
                return cap.Snapshot();
            case "open":
                Page = AppPage.Capture;
                return cap.Snapshot();
            case "windows":
                cap.ShowAllWindows = all;
                cap.RefreshWindows();
                return System.Text.Json.JsonSerializer.Serialize(new
                {
                    ok = true,
                    windows = cap.Windows.Select(w => new { hwnd = w.Hwnd, app = w.App.Label, chat = w.App.IsChat, title = w.Title, process = w.Process }),
                });
            case "select":
            {
                var s = arg.Trim();
                var ok = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? long.TryParse(s.AsSpan(2), NumberStyles.HexNumber, null, out var h)
                    : long.TryParse(s, out h);
                if (!ok) return CliIpcProtocol.ErrorJson("select needs an HWND (decimal or 0x…)");
                cap.SetHwnd(h);
                return cap.Snapshot();
            }
            case "start":
            {
                DateTime? since = null, until = null;
                if (from.Length > 0)
                {
                    if (!DateTime.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return CliIpcProtocol.ErrorJson("--from must be yyyy-mm-dd");
                    since = d.Date;
                }
                if (to.Length > 0)
                {
                    if (!DateTime.TryParse(to, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return CliIpcProtocol.ErrorJson("--to must be yyyy-mm-dd");
                    until = d.Date;
                }
                if (cap.Hwnd == 0) return CliIpcProtocol.ErrorJson("select a window first (capture select <hwnd>)");
                cap.StartFromCli(up ? true : down ? false : null, since, until);
                return cap.Snapshot();
            }
            case "stop":
                cap.StopFromCli();
                return cap.Snapshot();
            case "text":
                return System.Text.Json.JsonSerializer.Serialize(new { ok = true, file = cap.LastFile, text = cap.CapturedText });
            default:
                return CliIpcProtocol.ErrorJson($"unknown capture verb '{verb}' (status|windows|select|start|stop|text|open)");
        }
    }
}
