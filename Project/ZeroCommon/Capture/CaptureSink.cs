using System.Text;
using Agent.Common.Platform;

namespace Agent.Common.Capture;

/// <summary>
/// Where a capture's text goes while it runs: a UTF-8 file under the data folder's
/// <c>capture/</c>, written as the scroll advances, plus a <see cref="ChunkWritten"/> event so a
/// page can fill its preview live. The WPF Scrap page wrote beside the exe
/// (<c>logs/scrap</c>), which an installed copy under Program Files cannot do — so this goes to
/// <see cref="AppPaths.DataRoot"/> (the Debug build's own profile included).
/// </summary>
public sealed class CaptureSink : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly object _gate = new();
    private bool _disposed;

    public string FilePath { get; }

    /// <summary>Raised with each new piece of text, on the capturing thread.</summary>
    public event Action<string>? ChunkWritten;

    public static string Folder => AppPaths.Dir("capture");

    public CaptureSink(string? folder = null)
    {
        var dir = folder ?? Folder;
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd-HH-mm-ss}-capture.txt");
        _writer = new StreamWriter(FilePath, false, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public void WriteLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;
        var sb = new StringBuilder();
        foreach (var line in lines) sb.AppendLine(line);
        WriteAll(sb.ToString());
    }

    public void WriteAll(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_gate)
        {
            if (_disposed) return;
            _writer.Write(text);
        }
        ChunkWritten?.Invoke(text);
    }

    /// <summary>Replace the file's content — after a date filter, the file holds what the page shows.</summary>
    public void Replace(string text)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _writer.Flush();
            _writer.BaseStream.SetLength(0);
            _writer.Write(text);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _writer.Dispose();
        }
    }
}
