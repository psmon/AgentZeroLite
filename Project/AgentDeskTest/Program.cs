using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace AgentDeskTest;

internal static class Program
{
    /// <summary>One panel per user session: a second <c>--panel</c> process exits at once.</summary>
    internal const string PanelMutex = "agent-desk-test.panel";

    /// <summary>Held around read-modify-write of the state, so two scripts calling at once cannot lose a step.</summary>
    private const string StateMutex = "agent-desk-test.state";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--panel")) return RunPanel(args);

        var cmd = DeskCommand.Parse(args);
        var platform = IDeskPlatform.Current;
        switch (cmd.Verb)
        {
            case "help":
                if (cmd.Message.Length > 0) Console.Error.WriteLine($"unknown verb '{cmd.Message}'");
                Console.WriteLine(DeskCommand.Usage);
                return cmd.Message.Length > 0 ? 2 : 0;
            case "status":
                Console.WriteLine(DeskState.Load()?.ToJson() ?? "{}");
                Console.WriteLine($"panel: {(PanelRunning() ? "up" : "not running")} · platform: {platform.Name} · front: {platform.FrontWindow()}");
                return 0;
            case "focus-back":
                return FocusBack(platform, DeskState.Load());
        }

        DeskState state;
        using (var gate = new Mutex(false, StateMutex))
        {
            try { gate.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { }
            try
            {
                state = cmd.Apply(DeskState.Load(), DateTime.UtcNow, platform.FrontWindow());
                state.Save();
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"agent-desk-test: could not write {DeskState.FilePath}: {e.Message}");
                return 1;
            }
            finally { try { gate.ReleaseMutex(); } catch (ApplicationException) { } }
        }
        if (state.Phase != DeskPhase.Closed && !PanelRunning()) StartPanel();
        if (state.Phase is DeskPhase.Done or DeskPhase.Failed) FocusBack(platform, state);
        return 0;
    }

    /// <summary>Bring back the window that was in front when the test began. 0 = it is in front again.</summary>
    private static int FocusBack(IDeskPlatform platform, DeskState? state)
    {
        if (state is null || state.ReturnWindow == 0)
        {
            Console.Error.WriteLine("agent-desk-test: no window was recorded at \"show\"");
            return 1;
        }
        var result = platform.RestoreFocus(state.ReturnWindow);
        if (result is not null) Console.Error.WriteLine($"agent-desk-test: focus-back: {result}");
        return result is null ? 0 : 1;
    }

    private static int RunPanel(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, PanelMutex, out var mine);
        if (!mine) return 0;
        if (OperatingSystem.IsMacOS()) MacDeskPlatform._inPanel = true;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<DeskApp>().UsePlatformDetect().WithInterFont()
            // macOS: an accessory app (no Dock icon) is not made the active app when it starts — the
            // regular policy took the focus from the terminal running the test at every "show".
            .With(new MacOSPlatformOptions { ShowInDock = false });

    private static bool PanelRunning()
    {
        try
        {
            if (!Mutex.TryOpenExisting(PanelMutex, out var m)) return false;
            m.Dispose();
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Starts the panel as its own process and returns. It must hold none of this process's handles —
    /// a caller that captures this command's output (<c>$(agent-desk-test say …)</c>) would otherwise wait
    /// on the pipe until the panel closed — and, this being a console program, it must not open a
    /// console window. Windows: <c>CreateProcessW</c> with handle inheritance off and DETACHED_PROCESS
    /// (Process.Start cannot turn inheritance off). Elsewhere the three streams are redirected and dropped.
    /// </summary>
    private static void StartPanel()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        try { File.Delete(DeskState.SettledPath); } catch { }
        if (OperatingSystem.IsWindows()) StartDetachedWindows(exe, "--panel");
        else
        {
            var psi = new ProcessStartInfo(exe, "--panel")
            {
                UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            using var p = Process.Start(psi);
            p?.StandardInput.Close();
            p?.StandardOutput.Close();
            p?.StandardError.Close();
        }
        // Give it a moment to take the mutex, so the next command does not start a second one.
        for (var i = 0; i < 40 && !PanelRunning(); i++) Thread.Sleep(50);
        // …and, where the panel's start moves the focus (macOS), until it has given it back (≤ 5 s).
        if (OperatingSystem.IsMacOS())
            for (var i = 0; i < 100 && !File.Exists(DeskState.SettledPath); i++) Thread.Sleep(50);
    }

    private static void StartDetachedWindows(string exe, string args)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
        var cmdLine = new System.Text.StringBuilder($"\"{exe}\" {args}");
        if (!CreateProcessW(null, cmdLine, IntPtr.Zero, IntPtr.Zero, false,
                DETACHED_PROCESS | CREATE_NEW_PROCESS_GROUP, IntPtr.Zero, AppContext.BaseDirectory, ref si, out var pi))
            throw new InvalidOperationException($"CreateProcess failed ({Marshal.GetLastWin32Error()})");
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }

    private const uint DETACHED_PROCESS = 0x00000008, CREATE_NEW_PROCESS_GROUP = 0x00000200;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string? app, System.Text.StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit,
        uint flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
