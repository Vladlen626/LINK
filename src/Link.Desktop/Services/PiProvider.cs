using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Link.Desktop.Models;

namespace Link.Desktop.Services;

/// <summary>
/// Pi (pi.dev) through <c>pi --mode json</c>: a small agent on the model of any provider the user signed in to, such as
/// GLM on Z.ai's Coding Plan. It has no sandbox and asks nothing: every run has its tools in full.
/// </summary>
public sealed partial class PiProvider(Func<AgentSettings> settings, Action<string> log) : CliAgentProvider(settings, log)
{
    private static readonly string[] AgentFiles = ["auth.json", "settings.json", "models.json"];

    // The models Pi has credentials for, read again when its files change: listing them starts Node.
    private readonly Lock _modelsLock = new();
    private (string Key, IReadOnlyList<PiModel> Models) _models = (string.Empty, []);
    private string? _listing;
    private Task _listed = Task.CompletedTask;
    private (DateTime Stamp, (string? Model, string? Effort) Setup) _ownSetup;

    public override AgentProviderKind Kind => AgentProviderKind.Pi;
    public override string Name => "Pi";

    // Pay as you go or a provider's plan: Pi itself tells no usage windows.
    public override AgentCapabilities Capabilities => new(false, true, true, "the model's provider");

    // Pi's thinking levels; a model without thinking ignores them.
    public override IReadOnlyList<AgentChoice> Efforts =>
        [new("low", "Low"), new("medium", "Medium"), new("high", "High"), new("xhigh", "Extra high"), new("max", "Max — the highest")];

    /// <summary>The models Pi has credentials for, as "provider/id"; none until the first listing comes back.</summary>
    public override IReadOnlyList<AgentChoice> Models =>
        CachedModels().Select(model => new AgentChoice(model.Value, $"{model.Id} · {model.Provider}")).ToArray();

    /// <summary>The default model and thinking level of Pi's settings.json, which Pi runs on when Link names none.</summary>
    public override (string? Model, string? Effort) OwnSetup
    {
        get
        {
            // Read again only when the file changed: the Task tab asks for it with every redraw.
            var file = Path.Combine(AgentDirectory, "settings.json");
            var stamp = File.GetLastWriteTimeUtc(file);
            if (_ownSetup.Stamp == stamp) return _ownSetup.Setup;
            (string? Model, string? Effort) setup = (null, null);
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file));
                var root = document.RootElement;
                var model = Text(root, "defaultModel");
                var provider = Text(root, "defaultProvider");
                setup = (model.Length == 0 ? null : provider.Length > 0 && !model.Contains('/') ? $"{provider}/{model}" : model,
                    Text(root, "defaultThinkingLevel") is { Length: > 0 } effort ? effort : null);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
            }

            _ownSetup = (stamp, setup);
            return setup;
        }
    }

    public override Task<IReadOnlyList<AgentLimit>> ReadLimitsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AgentLimit>>([]);

    /// <summary>
    /// Pi's skills and prompt templates stay off: Link lists the workspace's and the packs' skills itself, so the
    /// agent gets one list, without the user's global skills. Its context files (AGENTS.md, CLAUDE.md) stay, as for
    /// Claude Code and Codex.
    /// </summary>
    public override IReadOnlyList<string> Arguments(AgentTask task)
    {
        var arguments = new List<string> { "--mode", "json", "--no-skills", "--no-prompt-templates" };
        if (File.Exists(ExtensionFile)) arguments.AddRange(["-e", ExtensionFile]);
        if (task.ResumeSessionId is { } session) arguments.AddRange(["--session", session]);
        // Link's own answers get no MCP servers, as with the other agents.
        if (task.WithoutMcp) arguments.Add("--no-mcp");
        if (task.Model is { } model) arguments.AddRange(["--model", model]);
        if (task.Effort is { } effort) arguments.AddRange(["--thinking", effort]);
        // A picture goes with the first message; the task on stdin comes before it.
        foreach (var image in task.Images) arguments.Add("@" + image);
        return arguments;
    }

    /// <summary>What Link's extension reads: the guard, whether the run is No-stop, and where to compact.</summary>
    public override IReadOnlyDictionary<string, string> EnvironmentVariables(AgentTask task)
    {
        var variables = new Dictionary<string, string>();
        if (File.Exists(ClaudeCodeProvider.GuardExecutable)) variables["LINK_GUARD"] = ClaudeCodeProvider.GuardExecutable;
        if (task.NoStop) variables["LINK_NO_STOP"] = "1";
        if (task.ContextBudget is { } budget and > 0) variables["LINK_CONTEXT_BUDGET"] = budget.ToString(CultureInfo.InvariantCulture);
        return variables;
    }

    protected override bool Guarded => File.Exists(ClaudeCodeProvider.GuardExecutable) && File.Exists(ExtensionFile);

    /// <summary>
    /// Link's extension for Pi beside Link.exe: it asks the guard before each tool, cuts a long command output to its end
    /// and compacts the session at the context budget. Editable without a rebuild, like the rules.
    /// </summary>
    internal static string ExtensionFile => Path.Combine(AppContext.BaseDirectory, "harness", "pi-extension.ts");

    public override AgentEventParser CreateParser(AgentTask task) =>
        new PiEventParser(task.Workspace, WindowOf(task.Model ?? OwnSetup.Model));

    protected override IReadOnlyList<string> SignInCheck => ["--list-models"];

    protected override bool IsSignedIn(string answer) => ParseModels(answer).Count > 0;

    /// <summary>The providers Pi has credentials for.</summary>
    protected override string? AccountOf(string answer) =>
        ParseModels(answer).Select(model => model.Provider).Distinct(StringComparer.Ordinal).ToArray() is { Length: > 0 } providers
            ? string.Join(", ", providers)
            : null;

    /// <summary>Pi's own folder: its settings, credentials and models; PI_CODING_AGENT_DIR moves it.</summary>
    internal static string AgentDirectory =>
        Environment.GetEnvironmentVariable("PI_CODING_AGENT_DIR") is { Length: > 0 } folder
            ? folder
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".pi", "agent");

    /// <summary>Pi's own installer in a console window: it asks before it installs.</summary>
    internal static ProcessStartInfo Installer() => InConsole("irm https://pi.dev/install.ps1 | iex");

    /// <summary>Pi's sign-in to a provider in a console window: a key typed there or a browser sign-in, which Link never sees.</summary>
    internal static ProcessStartInfo SignIn(string executable, string provider) =>
        InConsole($"& '{executable.Replace("'", "''")}' auth login {provider}");

    // The window waits for Enter, so what the command said can be read before it closes.
    private static ProcessStartInfo InConsole(string command) => new("powershell.exe")
    {
        UseShellExecute = true,
        Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{command}; Read-Host 'Press Enter to close'\""
    };

    private long? WindowOf(string? model) =>
        CachedModels().FirstOrDefault(each => each.Value == model)?.Window;

    /// <summary>The last listing of the models; the list a new listing brings shows from the next redraw on.</summary>
    private IReadOnlyList<PiModel> CachedModels()
    {
        _ = ListModelsAsync();
        lock (_modelsLock) return _models.Models;
    }

    /// <summary>
    /// Lists the models again in the background when Pi or its files changed since the last listing; Settings awaits it
    /// after an install or a sign-in.
    /// </summary>
    internal Task ListModelsAsync()
    {
        if (FindExecutable() is not { } executable) return Task.CompletedTask;
        var key = executable + string.Concat(AgentFiles.Select(file => "|" + File.GetLastWriteTimeUtc(Path.Combine(AgentDirectory, file)).Ticks));
        lock (_modelsLock)
        {
            if (_models.Key == key || _listing == key) return _listed;
            _listing = key;
            return _listed = Task.Run(async () =>
            {
                string? answer = null;
                try
                {
                    answer = await QuietAsync(executable, SignInCheck, new Dictionary<string, string>(), CancellationToken.None);
                }
                finally
                {
                    lock (_modelsLock)
                    {
                        // A listing that failed keeps the last list; it is tried again when Pi's files change.
                        _models = (key, answer is null ? _models.Models : ParseModels(answer));
                        _listing = null;
                    }
                }
            });
        }
    }

    /// <summary>
    /// <c>pi --list-models</c>: a table under the header <c>provider  model  context  max-out  thinking  images</c>, its
    /// columns apart by two spaces or more, a context such as 200K or 1M. Anything before the header is not a model.
    /// </summary>
    internal static IReadOnlyList<PiModel> ParseModels(string listing)
    {
        var models = new List<PiModel>();
        var table = false;
        foreach (var line in listing.Split('\n'))
        {
            var cells = Columns().Split(line.Trim());
            if (!table)
            {
                table = cells.Length >= 2 && cells[0] == "provider" && cells[1] == "model";
                continue;
            }

            if (cells.Length < 2 || cells[0].Length == 0) continue;
            models.Add(new PiModel(cells[0], cells[1], cells.Length > 2 ? Tokens(cells[2]) : null));
        }

        return models;
    }

    /// <summary>A size as Pi writes it: 200K, 1M, 1.05M or a plain number.</summary>
    private static long? Tokens(string text)
    {
        var scale = text.EndsWith('K') ? 1_000 : text.EndsWith('M') ? 1_000_000 : 1;
        var number = scale == 1 ? text : text[..^1];
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? (long)(value * scale)
            : null;
    }

    private static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Columns();
}

/// <summary>A model Pi has credentials for; <see cref="Value"/> is how <c>--model</c> takes it.</summary>
public sealed record PiModel(string Provider, string Id, long? Window)
{
    public string Value => $"{Provider}/{Id}";
}

/// <summary>
/// Pi's JSON events: <c>session</c>, each message whole at <c>message_end</c> (an assistant's with its usage),
/// <c>tool_execution_start</c> and <c>_end</c>, retries, compaction and <c>agent_settled</c> at the end. Its tools are
/// named as Claude Code's are, so that steps, searches and edits count alike.
/// </summary>
public sealed class PiEventParser(string workspace, long? window) : AgentEventParser
{
    private static readonly HashSet<string> SearchTools = ["Glob", "Grep", "Read", "LS"];
    private static readonly HashSet<string> ShellTools = ["Bash", "PowerShell"];

    // Each call until its result comes back: its tool, what its result is to the spend meter, the file it reads or edits.
    private readonly Dictionary<string, (string Tool, SpendPart Part, string? Read, string? Edit)> _pending = [];
    private string? _error;

    protected override void Read(JsonElement root, List<AgentEvent> events)
    {
        switch (Text(root, "type"))
        {
            case "session":
                SessionId = Text(root, "id");
                events.Add(new AgentEvent(AgentEventKind.Status, "Session started", AgentEvent.SessionStart));
                break;
            case "message_end" when root.TryGetProperty("message", out var message) && Text(message, "role") == "assistant":
                ReadAssistant(message, events);
                break;
            case "tool_execution_start":
                ReadCall(root, events);
                break;
            case "tool_execution_end":
                ReadResult(root, events);
                break;
            case "auto_retry_start":
                events.Add(new AgentEvent(AgentEventKind.Status,
                    $"Pi tries again ({Number(root, "attempt")} of {Number(root, "maxAttempts")}): {Short(Text(root, "errorMessage"))}"));
                break;
            case "compaction_end":
                Meter.Compacted();
                events.Add(new AgentEvent(AgentEventKind.Status, "Pi compacted the context"));
                break;
            case "agent_settled":
                if (Failed)
                {
                    events.Add(new AgentEvent(AgentEventKind.Error, _error is { Length: > 0 } error ? error : "Pi failed."));
                }
                else if (!(root.TryGetProperty("aborted", out var aborted) && aborted.ValueKind == JsonValueKind.True))
                {
                    events.Add(new AgentEvent(AgentEventKind.Completed, Summary, Turns > 0 ? $"{Turns} turns" : null));
                }

                break;
        }
    }

    /// <summary>One request of the model's: its usage, its words, and whether it failed (a retry that works clears it).</summary>
    private void ReadAssistant(JsonElement message, List<AgentEvent> events)
    {
        Turns++;
        if (Text(message, "model") is { Length: > 0 } model) Model = model;
        var usage = message.TryGetProperty("usage", out var found) ? found : default;
        var cached = Number(usage, "cacheRead");
        var written = Number(usage, "cacheWrite");
        // Pi counts fresh, cache-written and cache-read input apart; together they are all the model read.
        var input = Number(usage, "input") + written + cached;
        if (input > 0) Meter.Request(input, cached);
        var cost = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("cost", out var costs) &&
                   costs.ValueKind == JsonValueKind.Object && costs.TryGetProperty("total", out var total) && total.TryGetDecimal(out var usd)
            ? usd
            : (decimal?)null;
        Spent(input, cached, Number(usage, "output"), cost, written);
        if (input > 0) Context(input, window, events);

        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                Meter.Text(SpendPart.Writing, Written(block));
                if (Text(block, "type") == "text" && Text(block, "text").Trim() is { Length: > 0 } text)
                {
                    Summary = text;
                    events.Add(new AgentEvent(AgentEventKind.Output, text));
                }
            }
        }

        Failed = Text(message, "stopReason") == "error";
        if (!Failed) return;
        _error = Text(message, "errorMessage");
        events.Add(new AgentEvent(AgentEventKind.Status, _error.Length > 0 ? $"Pi: {Short(_error)}" : "Pi: the request failed"));
    }

    private void ReadCall(JsonElement root, List<AgentEvent> events)
    {
        var name = ToolName(Text(root, "toolName"));
        var input = root.TryGetProperty("args", out var value) ? value : default;
        var command = Text(input, "command");
        var path = Text(input, "path");
        var target = path.Length > 0 && Text(input, "pattern") is { Length: > 0 } pattern && name != "Read" ? $"{pattern} in {path}"
            : path.Length > 0 ? path
            : command.Length > 0 ? command
            : Text(input, "pattern");
        var search = SearchTools.Contains(name) || (ShellTools.Contains(name) && IsSearchCommand(command));
        var arguments = input.ValueKind == JsonValueKind.Object
            ? string.Join(", ", input.EnumerateObject().Select(field => $"{field.Name}={field.Value.GetRawText()}"))
            : string.Empty;
        var file = path.Length > 0 ? FullPath(path) : null;
        var image = name == "Read" && file is not null && RunImages.IsImage(file) ? file : null;
        Called(name, target.Length > 0 ? $"{name}: {target}" : name, arguments, search, events, ShellTools.Contains(name) && RunsCode(command), image);
        _pending[Text(root, "toolCallId")] = (name, PartOf(name, command),
            name == "Read" && image is null ? file : null,
            name is "Edit" or "Write" ? file : null);
    }

    private void ReadResult(JsonElement root, List<AgentEvent> events)
    {
        var id = Text(root, "toolCallId");
        var (tool, part, read, edit) = _pending.Remove(id, out var call) ? call : (ToolName(Text(root, "toolName")), SpendPart.Commands, null, null);
        var failed = root.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True;
        var text = new List<string>();
        if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (Text(item, "type") == "image")
                {
                    var (width, height) = SpendMeter.ImageSize(Text(item, "data"));
                    Meter.Tokens(SpendPart.Images, SpendMeter.ImageTokens(width, height));
                }
                else if (Text(item, "text") is { Length: > 0 } said)
                {
                    text.Add(said);
                }
            }
        }

        var whole = string.Join('\n', text);
        Meter.Text(part, whole.Length);
        if (failed)
        {
            ToolFailed(tool, whole, events);
            return;
        }

        if (read is not null) FileRead(read, whole.Length);
        if (edit is not null) Changed(edit, events);
    }

    /// <summary>Pi's tools under Claude Code's names; another tool (an extension's, an MCP server's) keeps its own.</summary>
    private static string ToolName(string tool) => tool switch
    {
        "read" => "Read",
        "bash" => "Bash",
        "powershell" => "PowerShell",
        "edit" => "Edit",
        "write" => "Write",
        "grep" => "Grep",
        "find" => "Glob",
        "ls" => "LS",
        _ => tool
    };

    /// <summary>What a tool call's result goes to: reading a file, searching, the model's own edit, or a tool's work.</summary>
    private static SpendPart PartOf(string tool, string command) => tool switch
    {
        "Read" => SpendPart.Files,
        "Edit" or "Write" => SpendPart.Writing,
        _ when SearchTools.Contains(tool) || (ShellTools.Contains(tool) && IsSearchCommand(command)) => SpendPart.Search,
        _ => SpendPart.Commands
    };

    /// <summary>What a block of the model's message adds to the context: its text, its thinking, a tool call's arguments.</summary>
    private static int Written(JsonElement block) => Text(block, "type") switch
    {
        "text" => Text(block, "text").Length,
        "thinking" => Text(block, "thinking").Length,
        "toolCall" => block.TryGetProperty("arguments", out var arguments) ? arguments.GetRawText().Length : 0,
        _ => 0
    };

    /// <summary>A path the agent named, as a full one: Pi takes them from the workspace.</summary>
    private string FullPath(string path)
    {
        try
        {
            return Path.GetFullPath(path, workspace);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return path;
        }
    }
}
