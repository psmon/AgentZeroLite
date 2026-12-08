using System.Text.Json;
using Agent.Common.Platform;
using Agent.Common.Security;

namespace Agent.Common.Chat;

/// <summary>
/// The chat gateway (Discord) as the person set it up — <c>chat-gateway-settings.json</c>. Nothing
/// connects until it is <see cref="Enabled"/> and <see cref="IsComplete"/>: the Store edition's
/// certification note promises exactly that.
/// </summary>
public sealed class ChatGatewaySettings
{
    public bool Enabled { get; set; }

    /// <summary>The bot's token. Sealed at rest (<see cref="SecretProtection"/>); plaintext only in memory.</summary>
    public string BotToken { get; set; } = "";

    /// <summary>The one server the bot answers in. Invited anywhere else, it stays silent.</summary>
    public string GuildId { get; set; } = "";

    /// <summary>The lobby: the channel that lists the terminals and holds their threads.</summary>
    public string LobbyChannelId { get; set; } = "";

    /// <summary>
    /// The one account that may act (decided 2026-12-08). Everyone else who can see the channel
    /// only watches — who can see it is the server's business, not the app's.
    /// </summary>
    public string OwnerUserId { get; set; } = "";

    public bool OnBlocked { get; set; } = true;
    public bool OnDone { get; set; } = true;
    public bool OnNotify { get; set; } = true;

    /// <summary>How many of the screen's last lines a snapshot shows (clamped 10–80).</summary>
    public int ScreenLines { get; set; } = 40;

    public int ResolveScreenLines() => Math.Clamp(ScreenLines, 10, 80);

    /// <summary>Everything a connection needs is filled in.</summary>
    public bool IsComplete => !string.IsNullOrWhiteSpace(BotToken) && IsId(GuildId)
                              && IsId(LobbyChannelId) && IsId(OwnerUserId);

    /// <summary>What is still missing, for the page — empty when complete.</summary>
    public IReadOnlyList<string> Missing()
    {
        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(BotToken)) missing.Add("bot token");
        if (!IsId(GuildId)) missing.Add("server id");
        if (!IsId(LobbyChannelId)) missing.Add("lobby channel id");
        if (!IsId(OwnerUserId)) missing.Add("owner user id");
        return missing;
    }

    /// <summary>A Discord id: digits only (a snowflake). Pasting a name or a link here is the usual slip.</summary>
    public static bool IsId(string? value) => !string.IsNullOrWhiteSpace(value) && value.Trim().All(char.IsAsciiDigit);

    public ChatGatewaySettings Clone() => (ChatGatewaySettings)MemberwiseClone();
}

/// <summary>JSON persistence for <see cref="ChatGatewaySettings"/>. Never throws on load.</summary>
public static class ChatGatewaySettingsStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(AppPaths.DataRoot, "chat-gateway-settings.json");

    public static ChatGatewaySettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path)) return new ChatGatewaySettings();
            var settings = JsonSerializer.Deserialize<ChatGatewaySettings>(File.ReadAllText(path)) ?? new ChatGatewaySettings();
            settings.BotToken = SecretProtection.Unprotect(settings.BotToken);
            return settings;
        }
        catch
        {
            return new ChatGatewaySettings();
        }
    }

    public static void Save(ChatGatewaySettings settings, string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stored = settings.Clone();
        stored.BotToken = SecretProtection.Protect(settings.BotToken);
        File.WriteAllText(path, JsonSerializer.Serialize(stored, JsonOpts));
    }
}

/// <summary>One thread bound to one tab (by its uid, which outlives renames, moves and restarts).</summary>
public sealed record ChatBinding(string ThreadId, string Uid, string Name, DateTime CreatedUtc);

/// <summary>
/// The thread ↔ tab bindings — <c>chat-bindings.json</c>, so a restart finds the threads again.
/// Thread-safe; every change is written through.
/// </summary>
public sealed class ChatBindingStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();
    private List<ChatBinding> _bindings;

    public ChatBindingStore(string? path = null)
    {
        _path = path ?? Path.Combine(AppPaths.DataRoot, "chat-bindings.json");
        _bindings = Read(_path);
    }

    public IReadOnlyList<ChatBinding> All { get { lock (_gate) return _bindings.ToList(); } }

    public ChatBinding? ByThread(string threadId)
    {
        lock (_gate) return _bindings.FirstOrDefault(b => b.ThreadId == threadId);
    }

    public ChatBinding? ByUid(string uid)
    {
        lock (_gate) return _bindings.FirstOrDefault(b => string.Equals(b.Uid, uid, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Bind <paramref name="binding"/>'s thread to its tab; a tab has one thread, so an older one is dropped.</summary>
    public void Bind(ChatBinding binding)
    {
        lock (_gate)
        {
            _bindings.RemoveAll(b => b.ThreadId == binding.ThreadId
                                     || string.Equals(b.Uid, binding.Uid, StringComparison.OrdinalIgnoreCase));
            _bindings.Add(binding);
            Write();
        }
    }

    public void RemoveThread(string threadId)
    {
        lock (_gate)
        {
            if (_bindings.RemoveAll(b => b.ThreadId == threadId) > 0) Write();
        }
    }

    private void Write()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_bindings, JsonOpts));
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Chat] saving bindings failed: {ex.Message}");
        }
    }

    private static List<ChatBinding> Read(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<List<ChatBinding>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch
        {
            return [];
        }
    }
}
