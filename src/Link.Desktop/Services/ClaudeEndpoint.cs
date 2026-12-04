using System.Text.Json;
using System.Text.Json.Nodes;

namespace Link.Desktop.Services;

/// <summary>
/// What the <c>env</c> of the <c>settings.json</c> Claude Code runs under says: another provider's address, its key and
/// the model each family is mapped to (GLM's Coding Plan, say). Link starts runs with <c>--setting-sources project,local</c>,
/// so Claude Code would load none of it: Link takes it from the file and gives it to the run itself.
/// </summary>
public sealed record ClaudeEndpoint(
    IReadOnlyDictionary<string, string> Variables,
    string? Address,
    IReadOnlyDictionary<string, string> Families)
{
    /// <summary>The file says nothing: no variables, Anthropic's address, no family mapped.</summary>
    public static ClaudeEndpoint None { get; } = new(new Dictionary<string, string>(), null, new Dictionary<string, string>());

    private const string AddressName = "ANTHROPIC_BASE_URL";
    private const string TokenName = "ANTHROPIC_AUTH_TOKEN";
    private const string KeyName = "ANTHROPIC_API_KEY";
    private const string FamilyPrefix = "ANTHROPIC_DEFAULT_";

    /// <summary>The address's host, "api.z.ai"; null without an address or when it does not read.</summary>
    public string? Host => Address is { } address && Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host is { Length: > 0 } ? uri.Host : null;

    /// <summary>Another provider's address: one whose host reads and is not under anthropic.com.</summary>
    public bool Custom => Host is not null && !At(Host, "anthropic.com");

    /// <summary>A custom address at Z.ai or BigModel: a plan whose quota can be asked.</summary>
    public bool Plan => Custom && (At(Host, "z.ai") || At(Host, "bigmodel.cn"));

    /// <summary>The key the runs and the quota request go with; null when the file has none.</summary>
    public string? Key =>
        Variables.GetValueOrDefault(TokenName) is { Length: > 0 } token ? token
        : Variables.GetValueOrDefault(KeyName) is { Length: > 0 } key ? key
        : null;

    /// <summary>"GLM Coding Plan at api.z.ai", or "API at the host" for any other address; null on Anthropic's.</summary>
    public string? Name => Custom && Host is { } host ? (Plan ? $"GLM Coding Plan at {host}" : $"API at {host}") : null;

    /// <summary>
    /// Points a settings file at GLM's Coding Plan on Z.ai with <paramref name="key"/>: its address, its models for Claude's
    /// families and the timeout its long answers need. Whatever else the file holds stays; a file that does not read throws.
    /// </summary>
    public static void WriteGlm(string file, string key)
    {
        var root = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new JsonException("Not a JSON object.") : [];
        if (root["env"] is not JsonObject env) root["env"] = env = [];
        env[AddressName] = "https://api.z.ai/api/anthropic";
        env[TokenName] = key;
        env.Remove(KeyName);
        env[FamilyPrefix + "OPUS_MODEL"] = "glm-5.4[1m]";
        env[FamilyPrefix + "SONNET_MODEL"] = "glm-5.4[1m]";
        env[FamilyPrefix + "HAIKU_MODEL"] = "glm-5.3-flash[1m]";
        env["API_TIMEOUT_MS"] = "3000000";
        env["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        AtomicJsonFile.Write(file, root, new JsonSerializerOptions { WriteIndented = true });
    }

    private static bool At(string? host, string domain) =>
        host is not null && (host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));

    // A record, so that runs on other threads read a whole look or none.
    private sealed record Look(string File, DateTime Stamp, ClaudeEndpoint Endpoint);

    private static Look? _known;

    /// <summary>
    /// The endpoint of the settings Claude Code runs under for <paramref name="account"/>, read again only when the file's
    /// write time changed: an account's own folder, else the user's <c>~/.claude</c>, as Claude Code finds it.
    /// </summary>
    public static ClaudeEndpoint Of(string? account)
    {
        var file = Path.Combine(ClaudeAccounts.ConfigFolder(account), "settings.json");
        var stamp = File.GetLastWriteTimeUtc(file);
        var known = _known;
        if (known is not null && known.File == file && known.Stamp == stamp) return known.Endpoint;
        var endpoint = Read(file);
        _known = new Look(file, stamp, endpoint);
        return endpoint;
    }

    /// <summary>The settings file's <c>env</c>: strings as they are, numbers and booleans as text, other values left out.</summary>
    public static ClaudeEndpoint Read(string file)
    {
        try
        {
            if (!File.Exists(file)) return None;
            using var document = JsonDocument.Parse(File.ReadAllText(file));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("env", out var env) ||
                env.ValueKind != JsonValueKind.Object)
            {
                return None;
            }

            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in env.EnumerateObject())
            {
                var value = entry.Value.ValueKind switch
                {
                    JsonValueKind.String => entry.Value.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => entry.Value.GetRawText(),
                    _ => null
                };
                if (value is { Length: > 0 }) variables[entry.Name] = value;
            }

            var families = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var family in ClaudeCodeProvider.Families)
            {
                if (variables.GetValueOrDefault(FamilyPrefix + family.ToUpperInvariant() + "_MODEL") is { } model) families[family] = model;
            }

            return new ClaudeEndpoint(variables, variables.GetValueOrDefault(AddressName), families);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return None;
        }
    }
}
