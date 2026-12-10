using System.Text.Json;
using System.Text.Json.Serialization;
using Agent.Common.Platform;
using Agent.Common.Security;

namespace Agent.Common.Decisions;

/// <summary>Which engine answers judgement questions.</summary>
public static class DecisionEngineKinds
{
    public const string Off = "off";
    /// <summary>TypeSafe's hosted Jev (System One API).</summary>
    public const string Jev = "jev";
    /// <summary>An open-weight decision model on this machine (llama.cpp).</summary>
    public const string Local = "local";

    public static IReadOnlyList<string> All { get; } = [Off, Jev, Local];

    public static string Normalize(string? value) =>
        All.FirstOrDefault(k => string.Equals(k, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? Off;
}

/// <summary>
/// Settings → Decision AI (<c>decision-settings.json</c>). Kept apart from <c>llm-settings.json</c> on
/// purpose: a judgement engine is not a chat model — it answers typed questions with a distribution —
/// and it has its own key, its own endpoint and its own on-device model. Mixing it into the LLM page
/// would make "which model is talking" and "which model is judging" one setting when they are two.
/// </summary>
public sealed class DecisionSettings
{
    [JsonPropertyName("engine")]
    public string Engine { get; set; } = DecisionEngineKinds.Off;

    /// <summary>Below this a decision is reported but not acted on (agent-one's <c>jevConfidenceFloor</c>).</summary>
    [JsonPropertyName("confidenceFloor")]
    public double ConfidenceFloor { get; set; } = 0.60;

    [JsonPropertyName("jevBaseUrl")]
    public string JevBaseUrl { get; set; } = "https://api.typesafe.ai/v1";

    [JsonPropertyName("jevModel")]
    public string JevModel { get; set; } = "jev-latest";

    /// <summary>Plaintext in memory; sealed in the file (<see cref="DecisionSettingsStore"/>).</summary>
    [JsonPropertyName("jevApiKey")]
    public string JevApiKey { get; set; } = "";

    [JsonPropertyName("jevTimeoutSeconds")]
    public int JevTimeoutSeconds { get; set; } = 30;

    /// <summary>A <see cref="LocalDecisionModelCatalog"/> id.</summary>
    [JsonPropertyName("localModelId")]
    public string LocalModelId { get; set; } = LocalDecisionModelCatalog.Default.Id;

    /// <summary>"auto" (GPU when a Vulkan device exists), "gpu" or "cpu".</summary>
    [JsonPropertyName("localDevice")]
    public string LocalDevice { get; set; } = "auto";

    /// <summary>Context for one judgement: state + question + options. Mica's prompts are short; 8192 leaves room for a long state.</summary>
    [JsonPropertyName("localContextSize")]
    public uint LocalContextSize { get; set; } = 8192;

    public double ResolveFloor() => double.IsFinite(ConfidenceFloor) ? Math.Clamp(ConfidenceFloor, 0, 1) : 0.6;

    public DecisionSettings Clone() => (DecisionSettings)MemberwiseClone();
}

public static class DecisionSettingsStore
{
    public const string FileName = "decision-settings.json";

    /// <summary>The variable agent-one and TypeSafe's own SDKs read; used when no key is stored.</summary>
    public const string KeyVariable = "TYPESAFE_API_KEY";

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public static string FilePath => Path.Combine(AppPaths.DataRoot, FileName);

    public static DecisionSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new DecisionSettings();
            var settings = JsonSerializer.Deserialize<DecisionSettings>(File.ReadAllText(FilePath)) ?? new DecisionSettings();
            settings.Engine = DecisionEngineKinds.Normalize(settings.Engine);
            settings.JevApiKey = SecretProtection.Unprotect(settings.JevApiKey);
            return settings;
        }
        catch
        {
            return new DecisionSettings();
        }
    }

    public static void Save(DecisionSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var copy = settings.Clone();
        copy.Engine = DecisionEngineKinds.Normalize(copy.Engine);
        copy.JevApiKey = SecretProtection.Protect(settings.JevApiKey?.Trim());
        File.WriteAllText(FilePath, JsonSerializer.Serialize(copy, JsonOpts));
    }

    /// <summary>The key a Jev call will use and where it came from: the stored one first, then the environment.</summary>
    public static (string Key, string Source) ResolveJevKey(DecisionSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.JevApiKey)) return (settings.JevApiKey.Trim(), "settings (sealed)");
        var env = Environment.GetEnvironmentVariable(KeyVariable);
        return string.IsNullOrWhiteSpace(env) ? ("", "none") : (env.Trim(), "$" + KeyVariable);
    }

    /// <summary>"…" + last four characters — the only form a key is ever shown in.</summary>
    public static string Mask(string? key) =>
        string.IsNullOrEmpty(key) ? "(none)" : key.Length <= 8 ? "••••" : "••••" + key[^4..];
}

/// <summary>
/// Reads the Jev key agent-one already holds (<c>~/.agent-one/credentials.json</c>, field
/// <c>jevApiKey</c>; <c>$AGENT_ONE_HOME</c> moves the folder), so a person who set it up for
/// agent-one does not paste it again. Read only — agent-one's file is never written from here.
/// </summary>
public static class AgentOneCredentials
{
    public const string HomeVariable = "AGENT_ONE_HOME";

    public static string DefaultPath()
    {
        var home = Environment.GetEnvironmentVariable(HomeVariable);
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".agent-one");
        return Path.Combine(home, "credentials.json");
    }

    /// <returns>The key, or null with <paramref name="why"/> saying what was missing.</returns>
    public static string? TryReadJevKey(string? path, out string why)
    {
        path ??= DefaultPath();
        if (!File.Exists(path)) { why = $"no agent-one credentials at {path}"; return null; }
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("jevApiKey", out var k)
                && k.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(k.GetString()))
            {
                why = path;
                return k.GetString()!.Trim();
            }
            why = $"{path} holds no jevApiKey";
            return null;
        }
        catch (Exception ex)
        {
            why = $"cannot read {path}: {ex.Message}";
            return null;
        }
    }
}
