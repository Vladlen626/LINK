using System.Text.Json;
using System.Text.Json.Nodes;
using Link.Desktop.Models;

namespace Link.Desktop.Services;

/// <summary>
/// Claude Code in print mode with stream-json events. A run is in <c>acceptEdits</c> (a command not allowed by the
/// project's rules is asked of the user while it works when the task can ask, else refused and listed in the result),
/// or in <c>auto</c> on Auto, where Claude Code's own check stops
/// risky actions. On another provider's address (GLM's plan, say) Auto is <c>bypassPermissions</c>: there is no
/// classifier there, and Link's guard still checks every tool call. A No-stop task runs in <c>bypassPermissions</c>.
/// No run is read only: <c>plan</c> and <c>dontAsk</c> are never used.
/// </summary>
public sealed partial class ClaudeCodeProvider(Func<AgentSettings> settings, Action<string> log)
    : CliAgentProvider(settings, log)
{
    public override AgentProviderKind Kind => AgentProviderKind.ClaudeCode;
    public override string Name => "Claude Code";

    /// <summary>
    /// Where the code goes: Anthropic, or the host of another provider's address the user's Claude Code settings name
    /// (<see cref="Endpoint"/>). The subscription stays true there: GLM's plan has usage windows of its own.
    /// </summary>
    public override AgentCapabilities Capabilities => new(true, true, true, Endpoint.Custom ? Endpoint.Host! : "Anthropic");

    /// <summary>What the settings file Claude Code runs under says: another provider's address, its key and its models.</summary>
    private ClaudeEndpoint Endpoint => ClaudeEndpoint.Of(Settings.ClaudeAccount);

    // Families first: Claude Code takes its newest model of the family, so a new release needs no new Link; the run
    // shows the model it got, and the task tells when that changes (see Families). Full names pin a version; Haiku 5.5
    // only so, while Claude Code 2.1.286 still takes Haiku 4.5 for haiku.
    private static readonly AgentChoice[] AnthropicModels =
    [
        new("opus", "Opus · latest"),
        new("sonnet", "Sonnet · latest"),
        new("haiku", "Haiku · latest"),
        new("fable", "Fable · latest"),
        new("claude-opus-5-5", "Opus 5.5"),
        new("claude-fable-5-1", "Fable 5.1"),
        new("claude-sonnet-5-5", "Sonnet 5.5"),
        new("claude-haiku-5-5", "Haiku 5.5")
    ];

    /// <summary>
    /// On another provider's address: the families its settings map, each model once by the first family of it, the
    /// family's alias the value and the model the label ("glm-5.4 (Opus family)"); a family it does not map is left out.
    /// Else the models of Anthropic.
    /// </summary>
    public override IReadOnlyList<AgentChoice> Models =>
        Endpoint.Custom && Endpoint.Families.Count > 0 ? MappedModels(Endpoint.Families) : AnthropicModels;

    /// <summary>
    /// The families a settings file maps, each model once, in the families' order: the value is the first family's alias,
    /// which Claude Code resolves to that model; the label names the model without its window note ("[1m]").
    /// </summary>
    internal static IReadOnlyList<AgentChoice> MappedModels(IReadOnlyDictionary<string, string> families) =>
        Families.Where(families.ContainsKey)
            .GroupBy(family => families[family], StringComparer.OrdinalIgnoreCase)
            .Select(group => new AgentChoice(group.First(), $"{group.Key.Split('[', 2)[0]} ({Label(group.First())} family)"))
            .ToArray();

    private static string Label(string family) => family switch
    {
        "opus" => "Opus",
        "sonnet" => "Sonnet",
        "haiku" => "Haiku",
        _ => "Fable"
    };

    /// <summary>The families Claude Code resolves to its newest model, by the alias it takes.</summary>
    public static readonly IReadOnlyList<string> Families = ["opus", "sonnet", "haiku", "fable"];

    /// <summary>
    /// The model the CLI is given: on another provider's address a full Claude name (claude-opus-5-5) becomes its family's
    /// alias (opus), which the address maps to its own model; everything else stays as it is.
    /// </summary>
    public override string? Takes(string? model) => Takes(Endpoint, model);

    /// <summary>
    /// <see cref="Takes(string?)"/> for <paramref name="endpoint"/>: a family, or a full Claude name, becomes the first family
    /// mapped to the same model (sonnet is opus where both map to glm-5.4), the value the model list has; a Claude model the
    /// address does not map is none, so the CLI takes its own default rather than a model the address lacks.
    /// </summary>
    internal static string? Takes(ClaudeEndpoint endpoint, string? model)
    {
        if (!endpoint.Custom || endpoint.Families.Count == 0 || model is null) return model;
        var family = Families.Contains(model, StringComparer.OrdinalIgnoreCase) ? model.ToLowerInvariant() : FamilyOf(model);
        if (family is null) return model;
        if (!endpoint.Families.TryGetValue(family, out var mapped)) return null;
        return Families.First(each => endpoint.Families.TryGetValue(each, out var other) && string.Equals(other, mapped, StringComparison.OrdinalIgnoreCase));
    }

    // Claude Code's --effort levels; max is the highest. Ultracode is no effort but a setting that runs whole subagent
    // workflows; Link's runs have only its two helpers (Helpers).
    // GLM's plan maps Claude Code's efforts to three of its own: medium is its high, xhigh its max, and no effort its max,
    // the most credits. So it offers three, medium standing for High, and runs at most at High unless Max is chosen.
    private static readonly AgentChoice[] AnthropicEfforts =
        [new("low", "Low"), new("medium", "Medium"), new("high", "High"), new("xhigh", "Extra high"), new("max", "Max — the highest")];

    private static readonly AgentChoice[] PlanEfforts =
        [new("low", "Low — light thinking"), new("medium", "High"), new("max", "Max — GLM's default, the most credits")];

    public override IReadOnlyList<AgentChoice> Efforts => Endpoint.Plan ? PlanEfforts : AnthropicEfforts;

    public override string? TakesEffort(string? effort) => TakesEffort(Endpoint, effort);

    /// <summary>On GLM's plan high and xhigh are its High (sent as medium); elsewhere every effort stays.</summary>
    internal static string? TakesEffort(ClaudeEndpoint endpoint, string? effort) =>
        endpoint.Plan && effort is "high" or "xhigh" ? "medium" : effort;

    /// <summary>The family a model's name belongs to: "claude-opus-5-5" is opus; null for anything else.</summary>
    internal static string? FamilyOf(string model) =>
        Families.FirstOrDefault(family => model.StartsWith("claude-" + family, StringComparison.OrdinalIgnoreCase));

    protected override IReadOnlyList<string> SignInCheck => ["auth", "status"];

    public override IReadOnlyList<string> Arguments(AgentTask task)
    {
        // A plan first is asked for in words (CliAgentProvider.PlanRequest), not by plan mode: the agent keeps all its tools.
        var arguments = new List<string>
        {
            "-p", "--output-format", "stream-json", "--verbose",
            // Auto on another provider's address has no classifier to check a risky action: the run skips Claude Code's
            // own asking there, and Link's guard still checks every tool call.
            "--permission-mode", task.NoStop ? "bypassPermissions" : task.AutoApprove ? Endpoint.Custom ? "bypassPermissions" : "auto" : "acceptEdits",
            // The user's own settings, skills and hooks (~/.claude) are their personal harness, not the task's: another
            // project's skills, hooks that wait for a dialog a run lacks. The workspace's own still loads, and so does
            // every CLAUDE.md in the folders above it: for a workspace under the user's home, ~/.claude/CLAUDE.md too.
            "--setting-sources", "project,local"
        };
        // The rules a script holds: Claude Code asks Link's guard before each tool, and the guard refuses what breaks one.
        if (GuardSettings() is { } guard) arguments.AddRange(["--settings", guard]);
        if (task.MaxTurns is { } turns) arguments.AddRange(["--max-turns", turns.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        var endpoint = Endpoint;
        if (Takes(endpoint, task.Model) is { } model) arguments.AddRange(["--model", model]);
        // GLM runs at max when no effort is named: a run there always names one, High unless chosen.
        if ((TakesEffort(endpoint, task.Effort) ?? (endpoint.Plan ? "medium" : null)) is { } effort) arguments.AddRange(["--effort", effort]);
        // No AskUserQuestion: a run has no dialog to answer it, so a question ends the answer as a link-ask block, which the
        // Task tab shows as a choice. Subagents are the agent's own choice.
        arguments.AddRange(["--disallowedTools", "AskUserQuestion"]);
        // A talk keeps stdin open: the user's words while it works go in there, shown back once taken in, and a tool the
        // rules do not allow is asked there (Talk) instead of refused, while the user is there to answer.
        if (Talks(task)) arguments.AddRange(["--input-format", "stream-json", "--replay-user-messages"]);
        if (task.AskPermission is not null) arguments.AddRange(["--permission-prompt-tool", "stdio"]);
        // MCP servers come only from the workspace's .mcp.json, as for Codex: otherwise the user's claude.ai
        // connectors ride along too, such as a docs app in a game task. Link's own answers get none.
        arguments.Add("--strict-mcp-config");
        if (!task.WithoutMcp && McpConfigIn(task.Workspace) is { } servers) arguments.AddRange(["--mcp-config", servers]);
        // Link's helpers: the mechanic for clear mechanical edits, never in a plan first, which changes nothing; the scout,
        // which only reads, in a plan first too.
        var mechanic = Helps(task) && !task.PlanOnly && Settings.Helpers;
        if (HelperAgents(mechanic, scout: !task.Judge && CodexReader(task) is not null) is { } agents) arguments.AddRange(["--agents", agents]);
        if (task.ResumeSessionId is { } session) arguments.AddRange(["--resume", session]);
        // Images live in Link's data and attached files anywhere, outside the workspace: their folders are opened for reading.
        foreach (var folder in task.Images.Concat(task.Files).Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            arguments.AddRange(["--add-dir", folder]);
        }

        // So do the skills of the workspace's tool packs, which every project shares.
        foreach (var pack in ToolPacks.For(task.Workspace))
        {
            if (Path.Combine(pack.Folder, "skills") is var skills && Directory.Exists(skills)) arguments.AddRange(["--add-dir", skills]);
        }

        foreach (var memory in ClaudeAccounts.MemoryFolders(task.Workspace, Settings.ClaudeAccount)) arguments.AddRange(["--add-dir", memory]);

        // Last: the option takes every argument after it. Codex needs no asking: its own sandbox keeps it in the workspace,
        // or only lets it read. A plan first and a judge may only ask it to read.
        var codexRule = CodexHelper(task) is not null ? CodexRule : CodexReader(task) is null ? null : task.Judge ? ReviewRule : ScoutRule;
        var allowed = codexRule is null ? task.AllowedTools : [.. task.AllowedTools, codexRule];
        if (allowed.Count > 0) arguments.AddRange(allowed.Prepend("--allowedTools"));
        return arguments;
    }

    /// <summary>The run is real work, the user's task: Link's own answers, judges and short asks get no helpers.</summary>
    private static bool Helps(AgentTask task) => !task.Judge && !task.WithoutMcp && task.AnswerFile is null && task.MaxTurns is null;

    /// <summary>The command a run hands work to Codex with, from Bash: the brief on stdin, Codex's answer on stdout.</summary>
    internal const string CodexCommand = "link-codex";

    internal const string CodexRule = $"Bash({CodexCommand}:*)";

    /// <summary>What a run may ask Codex where it may not hand it work: to bring facts (a plan first) or read a change (a judge).</summary>
    internal const string ScoutRule = $"Bash({CodexCommand} scout:*)";

    internal const string ReviewRule = $"Bash({CodexCommand} review:*)";

    /// <summary>
    /// The subagents Link gives a run, in a file named by them (claude.cmd would split JSON's quotes, and runs started
    /// together must not rewrite each other's): <c>mechanic</c>, on the Light model, for a mechanical change the session
    /// can describe exactly; <c>scout</c>, a Light-model go-between that asks Codex for facts, so that a search spends the
    /// ChatGPT subscription instead of the lead's model (Claude Code's own Explore runs on it). Null: none.
    /// </summary>
    private string? HelperAgents(bool mechanic, bool scout)
    {
        var agents = new JsonObject();
        var light = Takes(Settings.ClaudeLight.Model) ?? "haiku";
        if (mechanic)
        {
            agents["mechanic"] = new JsonObject
            {
                ["description"] = "Does one mechanical change described exactly: renames, moves, imports, a repeated edit across files, " +
                                  "docs and comments. Give it the files, the change and the check; it answers in a few lines.",
                ["prompt"] = MechanicPrompt,
                ["tools"] = new JsonArray("Read", "Edit", "Write", "Glob", "Grep", "Bash", "PowerShell"),
                ["model"] = light
            };
        }

        if (scout)
        {
            agents["scout"] = new JsonObject
            {
                ["description"] = "Brings facts in a few lines through Codex, which only reads (the ChatGPT subscription, not this usage " +
                                  "window): where X is, what uses Y, how a part works, how others solve a problem (it searches the web). " +
                                  "Give it the question and what you know already; it changes nothing.",
                ["prompt"] = ScoutPrompt,
                ["tools"] = new JsonArray("Bash", "Read", "Grep", "Glob"),
                ["model"] = light
            };
        }

        return agents.Count == 0 ? null : TempFile($"link-agents{(mechanic ? "-mechanic" : "")}{(scout ? "-scout" : "")}.json", agents.ToJsonString());
    }

    internal const string ScoutPrompt =
        "You bring facts to the agent that leads the task, through Codex. Put its question, whole and as it gave it, into one " +
        "Bash call with the Bash tool's timeout at 600000 ms: `link-codex scout <<'EOF'`, the question, `EOF`. Answer with " +
        "what Codex answered, as it is, without its last line about the session. If link-codex fails (not found, a usage " +
        "limit, an error), find the answer yourself with Read, Grep and Glob, change nothing, and begin your answer with " +
        "\"Codex was not there:\". At most 15 lines.";

    internal const string MechanicPrompt =
        "You make one mechanical change in the user's project for the agent that leads the task: exactly what it describes, " +
        "in the files it names, nothing more. A change that needs a decision (design, naming the lead did not give, an unclear " +
        "bug) is not yours: stop and say what is missing. Check with the check you were given, or the smallest that proves the " +
        "change. Windows: PowerShell 5.1 reads UTF-8 without BOM as ANSI, so read and write text files with -Encoding UTF8. " +
        "Answer in at most five lines: the files you changed, the check and its result, anything left undone.";

    /// <summary>
    /// The Codex CLI the run hands work to, where the setting and a Codex CLI are there; null for a plan first, which
    /// changes nothing, and for Link's own runs. Codex has no MCP server since 0.15x, so the run calls
    /// <see cref="CodexCommand"/> from Bash: a script in the temp folder that runs <c>codex exec</c> in its own sandbox,
    /// the workspace writable, asking nothing, without the desktop's add-ons.
    /// </summary>
    private string? CodexHelper(AgentTask task) =>
        Helps(task) && !task.PlanOnly && CodexReader(task) is { } codex ? codex : null;

    /// <summary>
    /// The Codex CLI the run may ask to read, where the setting and a Codex CLI are there: a task's run (a plan first
    /// too) for facts (<c>link-codex scout</c>), the final check for a second reading of the change (<c>link-codex
    /// review</c>), both in Codex's read-only sandbox. Link's own answers get none.
    /// </summary>
    private string? CodexReader(AgentTask task) =>
        Settings.CodexHelper && (Helps(task) || (task.Judge && task.AnswerFile is null)) && CodexScriptFolder() is not null
            ? FindCodex(Settings)
            : null;

    /// <summary>
    /// The script's folder, which goes first on the run's PATH. One script serves every run: what differs by task comes
    /// in the run's variables (<see cref="CodexVariables"/>). Its answer is Codex's last message, the events go to a log.
    /// Scout and review only read, whatever the run's own access: the sandbox is set here, not by the run.
    /// </summary>
    private static string? CodexScriptFolder()
    {
        const string script = """
            #!/bin/sh
            # Link's Codex helper for a Claude Code run: link-codex [resume <session>] < brief works in the workspace;
            # link-codex scout < question and link-codex review < brief only read (facts in a few lines, a second reading).
            log=$(mktemp)
            out=$(mktemp)
            brief=$(mktemp)
            read_only='-c sandbox_mode=read-only -c approval_policy=never'
            case "$1" in
              scout)
                set -- exec --sandbox read-only -c web_search=live
                config=${LINK_CODEX_SCOUT:-$read_only}
                rules='You gather facts for another agent that leads a task in this project. Change nothing: read, search and run only commands that read; search the web when the question is about the world outside the project. Answer in at most 15 lines: each fact with where it stands (the file and line, or the URL), then what you could not find or are unsure of. Nothing beyond what was asked.' ;;
              review)
                set -- exec --sandbox read-only
                config=${LINK_CODEX_REVIEW:-$read_only}
                rules='You are a second reader, of another model family, of a change another agent made in this project. Change nothing. Read the changed files and what calls them, and look for real bugs only: wrong behavior, a case missed, error handling, a part of the brief left undone. At most eight findings, most important first, each with its file and line, what goes wrong and why you think so; or Nothing found. No style, no praise.' ;;
              *)
                if [ "$1" = resume ] && [ -n "$2" ]; then set -- exec resume "$2"; else set -- exec; fi
                config=$LINK_CODEX_CONFIG
                rules= ;;
            esac
            { if [ -n "$rules" ]; then printf '%s\n\n' "$rules"; fi; cat; } >"$brief"
            "$LINK_CODEX" "$@" --json --skip-git-repo-check -o "$out" $config - <"$brief" >"$log" 2>&1
            status=$?
            # A level's model the ChatGPT account does not have fails before any work: once more on the user's own model.
            if [ $status -ne 0 ] && grep -q model_not_found "$log"; then
              config=$(printf '%s' "$config" | sed 's/-c model=[^ ]*//')
              "$LINK_CODEX" "$@" --json --skip-git-repo-check -o "$out" $config - <"$brief" >"$log" 2>&1
              status=$?
            fi
            cat "$out"
            session=$(grep -o '"thread_id":"[^"]*"' "$log" | head -1 | cut -d'"' -f4)
            printf '\n[codex session %s, exit %s, events in %s]\n' "${session:-unknown}" "$status" "$log"
            rm -f "$out" "$brief"
            exit $status

            """;
        var file = TempFile(Path.Combine("link-bin", CodexCommand), script.ReplaceLineEndings("\n"));
        return file is null ? null : Path.GetDirectoryName(file);
    }

    /// <summary>
    /// What the script reads from the run: Codex itself, its settings as for a Codex task of Link's own, those of its
    /// reads (a scout on the Light level, a review on the Deep one), git's safe folder.
    /// </summary>
    internal static Dictionary<string, string> CodexVariables(AgentTask task, string codex, AgentSettings settings) =>
        new(CodexProvider.GitVariables(task.Workspace))
        {
            ["LINK_CODEX"] = codex.Replace('\\', '/'),
            ["LINK_CODEX_CONFIG"] = string.Join(' ', CodexConfig(task)),
            ["LINK_CODEX_SCOUT"] = string.Join(' ', ReaderConfig(settings.Level(AgentProviderKind.Codex, AgentLevel.Light))),
            ["LINK_CODEX_REVIEW"] = string.Join(' ', ReaderConfig(settings.Level(AgentProviderKind.Codex, AgentLevel.Deep)))
        };

    /// <summary>What a Codex read is started with: the read-only sandbox in any run, Night mode's too, asking nothing, without the desktop's add-ons.</summary>
    internal static IReadOnlyList<string> ReaderConfig((string? Model, string? Effort) level)
    {
        var arguments = new List<string> { "-c", "sandbox_mode=read-only", "-c", "approval_policy=never" };
        foreach (var feature in CodexProvider.FeaturesOff) arguments.AddRange(["-c", $"features.{feature}=false"]);
        if (level.Model is { } model) arguments.AddRange(["-c", $"model={model}"]);
        if (level.Effort is { } effort) arguments.AddRange(["-c", $"model_reasoning_effort={effort}"]);
        return arguments;
    }

    // A record, so that runs on other threads read a whole look or none.
    private sealed record CodexLook(string? Chosen, string? Found, long At);

    private static CodexLook? _codex;

    /// <summary>
    /// The Codex CLI that Claude's runs may use as a tool, looked for again after a minute: every run and the Harness
    /// ask, and the look goes through Windows' package list.
    /// </summary>
    public static string? FindCodex(AgentSettings settings)
    {
        if (_codex is { } known && known.Chosen == settings.CodexPath && Environment.TickCount64 - known.At < 60_000) return known.Found;
        var found = AgentExecutables.Find(AgentProviderKind.Codex, settings.CodexPath);
        _codex = new CodexLook(settings.CodexPath, found, Environment.TickCount64);
        return found;
    }

    /// <summary>What <c>codex exec</c> is started with: Link's sandbox and add-ons, as for a Codex task of its own.</summary>
    internal static IReadOnlyList<string> CodexConfig(AgentTask task)
    {
        var arguments = new List<string> { "-c", "sandbox_mode=workspace-write", "-c", "approval_policy=never" };
        if (AgentChanges.IsPerforce(task.Workspace) || task.NoStop) arguments.AddRange(["-c", "sandbox_workspace_write.network_access=true"]);
        foreach (var feature in CodexProvider.FeaturesOff) arguments.AddRange(["-c", $"features.{feature}=false"]);
        return arguments;
    }

    /// <summary>The words that go with the helpers into a new session: when to hand work to them.</summary>
    protected override string? HelpersText(AgentTask task)
    {
        var text = new List<string>();
        if (Helps(task) && Settings.Helpers && AgentRules.ReadHarness(AgentRules.HelpersFile) is { Length: > 0 } helpers) text.Add(helpers);
        // A plan first is told of them too: the plan is carried out in the same session, which then has them. A judge is
        // told only of Codex's second reading.
        var codex = CodexReader(task) is null ? null : task.Judge ? AgentRules.CodexReviewFile : AgentRules.CodexHelperFile;
        if (codex is not null && AgentRules.ReadHarness(codex) is { Length: > 0 } words) text.Add(words);
        return text.Count > 0 ? string.Join("\n\n", text) : null;
    }

    /// <summary>A file in the temp folder with this text, written only when it changed; null when it cannot be.</summary>
    private static string? TempFile(string name, string text)
    {
        var file = Path.Combine(Path.GetTempPath(), name);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!File.Exists(file) || File.ReadAllText(file) != text) File.WriteAllText(file, text);
            return file;
        }
        catch (IOException)
        {
            return null;
        }
    }

    protected override bool Guarded => File.Exists(GuardExecutable);

    /// <summary>The guard beside Link.exe (<c>Link.Guard.exe</c>), which holds the rules <see cref="AgentRules"/> leaves out for Claude.</summary>
    public static string GuardExecutable => Path.Combine(AppContext.BaseDirectory, "Link.Guard.exe");

    /// <summary>
    /// A settings file with the guard as the PreToolUse hook of the tools it checks and as the Stop hook; null without the
    /// guard. A file, not JSON on the command line: claude.cmd would split its quotes.
    /// </summary>
    private static string? GuardSettings()
    {
        if (!File.Exists(GuardExecutable)) return null;
        static JsonArray Guard() => new(new JsonObject { ["type"] = "command", ["command"] = $"\"{GuardExecutable.Replace('\\', '/')}\"" });
        var hook = new JsonObject
        {
            ["hooks"] = new JsonObject
            {
                ["PreToolUse"] = new JsonArray(new JsonObject
                {
                    // Edits, searches and MCP calls too: the guard counts searches since the last piece of work, and edits.
                    ["matcher"] = "Read|Write|Edit|MultiEdit|NotebookEdit|Bash|PowerShell|Grep|Glob|LS|mcp__.*",
                    ["hooks"] = Guard()
                }),
                // Before a long session ends, it is asked once what to keep (HarnessGuard.Stop).
                ["Stop"] = new JsonArray(new JsonObject { ["hooks"] = Guard() })
            }
        }.ToJsonString();
        var file = Path.Combine(Path.GetTempPath(), "link-guard-settings.json");
        try
        {
            if (!File.Exists(file) || File.ReadAllText(file) != hook) File.WriteAllText(file, hook);
            return file;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public override string Input(AgentTask task) => WithImages(task.Prompt, task.Images);

    private static string WithImages(string words, IReadOnlyList<string> images) =>
        images.Count == 0 ? words : words + "\n\nImages attached to this task (open them with Read):\n" + string.Join('\n', images);

    /// <summary>What the agent is told when the user does not allow a tool: the run goes on without it.</summary>
    internal const string Refused = "The user did not allow this. Do the task another way, or stop and say what you need.";

    // The task's own words as they are: stdin is no web page, so nothing but JSON needs escaping.
    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    protected override bool Talks(AgentTask task) => task.AskPermission is not null || task.Inbox is not null;

    // Claude Code takes a user message on stdin while it works and shows it to the model at its next step ("The user
    // sent a new message while you were working"), as its own app does.
    protected override bool Hears => true;

    protected override string Said(string words, IReadOnlyList<string> images) => Opening(WithImages(words, images));

    /// <summary>The task as stream-json's first user message.</summary>
    protected override string Opening(string input) => new JsonObject
    {
        ["type"] = "user",
        ["message"] = new JsonObject { ["role"] = "user", ["content"] = input },
        ["parent_tool_use_id"] = null,
        ["session_id"] = string.Empty
    }.ToJsonString(Plain);

    /// <summary>
    /// A <c>can_use_tool</c> request waits for the user's answer, which goes back as its <c>control_response</c>; a user
    /// message shown back (<c>--replay-user-messages</c>) was taken in; the result ends the turn, and with no words left
    /// unread the talk, and the CLI then exits.
    /// </summary>
    protected override void Talk(string line, AgentTask task, AgentInput input, CancellationToken cancellationToken)
    {
        if (input.HasUnread && line.Contains("\"type\":\"user\"", StringComparison.Ordinal) && Replayed(line) is { } words)
        {
            input.Took(words);
            return;
        }

        // Most lines are the agent's events: only these two are parsed again.
        if (!line.Contains("\"type\":\"control_request\"", StringComparison.Ordinal) && !line.Contains("\"type\":\"result\"", StringComparison.Ordinal)) return;
        if (Request(line) is not { } request) return;
        if (request.Ended)
        {
            _ = input.EndTurnAsync();
            return;
        }

        _ = request.Ask is { } ask && task.AskPermission is { } asking
            ? AnswerAsync(input, request.Id, ask, request.ToolInput, request.Rules, asking, cancellationToken)
            : input.SendAsync(Failure(request.Id, "Link answers only tool permission requests."));
    }

    /// <summary>The words of a user message the CLI shows back, without the images' note; null for any other line.</summary>
    internal static string? Replayed(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject root || TextOf(root["type"]) != "user" || root["message"] is not JsonObject message) return null;
            var text = message["content"] switch
            {
                JsonValue value when value.TryGetValue<string>(out var content) => content,
                JsonArray blocks => string.Concat(blocks.OfType<JsonObject>().Where(block => TextOf(block["type"]) == "text").Select(block => TextOf(block["text"]))),
                _ => null
            };
            return text is { Length: > 0 } ? text.Split("\n\nImages attached to this task", 2)[0] : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A line of the CLI's in a talk: its result, or a request with its id, and a tool to ask about when it is one.</summary>
    internal sealed record TalkRequest(bool Ended, string Id, AgentPermissionAsk? Ask = null, JsonNode? ToolInput = null, JsonArray? Rules = null);

    internal static TalkRequest? Request(string line)
    {
        JsonObject root;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject parsed) return null;
            root = parsed;
        }
        catch (JsonException)
        {
            return null;
        }

        var type = TextOf(root["type"]);
        if (type == "result") return new TalkRequest(true, string.Empty);
        if (type != "control_request" || TextOf(root["request_id"]) is not { } id || root["request"] is not JsonObject request) return null;
        if (TextOf(request["subtype"]) != "can_use_tool" || TextOf(request["tool_name"]) is not { } tool) return new TalkRequest(false, id);
        var toolInput = request["input"] as JsonObject;
        // Claude Code suggests the rules that allow it, such as Bash(npm test:*); without one, the rule of its denials.
        var rules = (request["permission_suggestions"] as JsonArray)?.OfType<JsonObject>()
            .Where(suggestion => TextOf(suggestion["type"]) == "addRules")
            .Select(suggestion => suggestion["rules"] as JsonArray)
            .FirstOrDefault(found => found is { Count: > 0 });
        string[] named = [.. (rules?.OfType<JsonObject>() ?? []).Select(rule => TextOf(rule["toolName"]) is { } name
            ? TextOf(rule["ruleContent"]) is { Length: > 0 } content ? $"{name}({content})" : name
            : null).OfType<string>()];
        var command = TextOf(toolInput?["command"]);
        if (named.Length == 0) named = [tool == "Bash" && command is { Length: > 0 } ? $"Bash({command})" : tool];
        var what = new[] { "command", "file_path", "notebook_path", "url", "query", "pattern", "path" }
            .Select(key => TextOf(toolInput?[key]))
            .FirstOrDefault(text => text is { Length: > 0 }) ?? TextOf(request["description"]) ?? string.Empty;
        return new TalkRequest(false, id, new AgentPermissionAsk(tool, what, named), toolInput?.DeepClone(), (JsonArray?)rules?.DeepClone());
    }

    private static string? TextOf(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static async Task AnswerAsync(AgentInput input, string id, AgentPermissionAsk ask, JsonNode? toolInput, JsonArray? rules,
        Func<AgentPermissionAsk, CancellationToken, Task<AgentPermissionAnswer>> asking, CancellationToken cancellationToken)
    {
        AgentPermissionAnswer answer;
        try
        {
            answer = await asking(ask, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The run ended first.
            return;
        }

        await input.SendAsync(Answer(id, answer, toolInput, rules));
    }

    /// <summary>
    /// The answer to a tool request: allowed with its input as it was, and on Always its rules for the rest of the session
    /// (never written to the workspace's settings: Link keeps the project's rules); refused with a word for the agent.
    /// </summary>
    internal static string Answer(string id, AgentPermissionAnswer answer, JsonNode? toolInput, JsonArray? rules)
    {
        var response = new JsonObject { ["behavior"] = answer.Allow ? "allow" : "deny" };
        if (!answer.Allow)
        {
            response["message"] = Refused;
        }
        else
        {
            response["updatedInput"] = toolInput?.DeepClone() ?? new JsonObject();
            if (answer.Always && rules is not null)
            {
                response["updatedPermissions"] = new JsonArray(new JsonObject
                {
                    ["type"] = "addRules", ["rules"] = rules.DeepClone(), ["behavior"] = "allow", ["destination"] = "session"
                });
            }
        }

        return new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = id, ["response"] = response }
        }.ToJsonString(Plain);
    }

    private static string Failure(string id, string error) => new JsonObject
    {
        ["type"] = "control_response",
        ["response"] = new JsonObject { ["subtype"] = "error", ["request_id"] = id, ["error"] = error }
    }.ToJsonString(Plain);

    /// <summary>
    /// A set budget is Claude Code's auto-compact window: it compacts near it, and never above the model's own window.
    /// On Auto Link sets nothing: Claude Code's own window is tuned for the model, and a wider one re-sends more.
    /// </summary>
    public override IReadOnlyDictionary<string, string> EnvironmentVariables(AgentTask task)
    {
        // The env of the settings file goes first: a run loads no user settings (--setting-sources), so the address,
        // the key and the models reach Claude Code only from here. The account's folder and Link's own values win over it.
        var variables = new Dictionary<string, string>(Endpoint.Variables, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in AccountVariables(Settings)) variables[name] = value;
        // Claude Code gives models newer than 4.7 no task list unless asked (2.1.286), and Link's plan, its steps' checks
        // and the final check all read that list: without it no run of Opus 5.5 ever showed a plan.
        variables["CLAUDE_CODE_ENABLE_TODO_TOOLS"] = "1";
        if (task.ContextBudget is { } budget and > 0)
        {
            variables["CLAUDE_CODE_AUTO_COMPACT_WINDOW"] = budget.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // Codex as a helper or a reader: its script first on PATH, which the run's Bash inherits.
        if (CodexReader(task) is { } codex && CodexScriptFolder() is { } folder)
        {
            foreach (var (name, value) in CodexVariables(task, codex, Settings)) variables[name] = value;
            variables["PATH"] = folder + Path.PathSeparator + System.Environment.GetEnvironmentVariable("PATH");
        }

        return variables;
    }

    protected override IReadOnlyDictionary<string, string> AccountVariables(AgentSettings setup) => ClaudeAccounts.Variables(setup.ClaudeAccount);

    /// <summary>
    /// On another provider's address the key of the settings file is the sign-in, which <c>auth status</c> knows nothing
    /// of: the line names the address, and says signed in when the file has a key.
    /// </summary>
    public override async Task<AgentProviderStatus> CheckAsync(AgentSettings setup, CancellationToken cancellationToken)
    {
        var status = await base.CheckAsync(setup, cancellationToken);
        return status.Installed && ClaudeEndpoint.Of(setup.ClaudeAccount) is { Custom: true, Name: { } name } endpoint
            ? status with { SignedIn = endpoint.Key is not null, Account = name }
            : status;
    }

    public override AgentEventParser CreateParser(AgentTask task) => new ClaudeEventParser(plan: task.Plan);

    /// <summary>
    /// The usage windows as they stand now, without a model run. A plan's (GLM's Coding Plan) is asked of its own quota
    /// endpoint with the settings file's key, which Claude Code does not know. Else Claude Code's own <c>/usage</c>, which
    /// print mode runs without the model: its lines "Current session: 23% used · resets Oct 4, 3pm (Europe/Moscow)" give
    /// the windows. Run in the temp folder, so that no project is touched.
    /// </summary>
    public override async Task<IReadOnlyList<AgentLimit>> ReadLimitsAsync(CancellationToken cancellationToken)
    {
        if (PlanEndpoint() is { } plan) return Quota(plan, cancellationToken);
        if (FindExecutable() is not { } executable) return [];
        var output = new System.Text.StringBuilder();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        wait.CancelAfter(UsageWait);
        await AgentProcess.RunAsync(
            new AgentCommand(executable, ["-p", "/usage"], Path.GetTempPath(), string.Empty) { EnvironmentVariables = AccountVariables(Settings) },
            line => output.AppendLine(line), null, wait.Token);
        return UsageLimits(output.ToString(), DateTimeOffset.Now);
    }

    /// <summary>The endpoint while it is a plan's that has a key to ask with; else null.</summary>
    private ClaudeEndpoint? PlanEndpoint() => Endpoint is { Plan: true, Key: not null } endpoint ? endpoint : null;

    /// <summary>
    /// A plan's usage is in no event of Claude Code's: it is asked before a run, so that the thread measures a run's part
    /// of a window from it, and after it, as Codex's own is read from its session log.
    /// </summary>
    protected override IReadOnlyList<AgentEvent> BeforeRun(AgentTask task) => PlanUsage();

    protected override IReadOnlyList<AgentEvent> AfterRun(AgentResult result) => PlanUsage();

    private IReadOnlyList<AgentEvent> PlanUsage() =>
        PlanEndpoint() is { } plan && Quota(plan, CancellationToken.None) is { Count: > 0 } quota
            ? [new AgentEvent(AgentEventKind.Limit, "Usage reported") { Limits = quota }]
            : [];

    private static readonly System.Net.Http.HttpClient QuotaClient = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// A plan's windows from its quota endpoint, one request with the settings file's key: the 5-hour window and the week,
    /// in the plan's points. None when the endpoint is not reached or does not answer as a plan does; then one line goes
    /// to link.log, never with the key.
    /// </summary>
    internal IReadOnlyList<AgentLimit> Quota(ClaudeEndpoint plan, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, new Uri(new Uri(plan.Address!), "/api/monitor/usage/quota/limit"));
            // The key alone, without Bearer: so the endpoint takes it.
            request.Headers.TryAddWithoutValidation("Authorization", plan.Key);
            using var answer = QuotaClient.Send(request, cancellationToken);
            if (!answer.IsSuccessStatusCode)
            {
                _log($"[Agent] Claude Code: the plan's quota was not told (HTTP {(int)answer.StatusCode}).");
                return [];
            }

            using var text = new StreamReader(answer.Content.ReadAsStream(cancellationToken));
            var limits = PlanLimits(text.ReadToEnd(), DateTimeOffset.Now);
            if (limits.Count == 0) _log("[Agent] Claude Code: the plan's quota endpoint did not answer as a plan does.");
            return limits;
        }
        catch (Exception exception) when (exception is System.Net.Http.HttpRequestException or TaskCanceledException or IOException)
        {
            // Its type only: an answer's own words may name the key it was sent with.
            _log($"[Agent] Claude Code: the plan's quota was not told ({exception.GetType().Name}).");
            return [];
        }
    }

    /// <summary>
    /// The windows of a plan's quota answer (Z.ai's <c>usage/quota/limit</c>): <c>unit</c> 3 with <c>number</c> 5 is the
    /// 5-hour window, <c>unit</c> 6 with <c>number</c> 1 the week. The plan counts points, so the share used is the points
    /// used of the window's whole, finer than the answer's whole-number <c>percentage</c>. A limit of another kind is skipped.
    /// </summary>
    internal static IReadOnlyList<AgentLimit> PlanLimits(string json, DateTimeOffset now)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var windows = new List<AgentLimit>();
            foreach (var limit in limits.EnumerateArray())
            {
                if (limit.ValueKind != JsonValueKind.Object) continue;
                var window = (Points(limit, "unit"), Points(limit, "number")) switch
                {
                    (3, 5) => "5 h",
                    (6, 1) => "week",
                    _ => null
                };
                if (window is null) continue;
                var (whole, used, left) = (Points(limit, "usage"), Points(limit, "currentValue"), Points(limit, "remaining"));
                var percent = used is { } spent && whole is > 0 ? Math.Round(spent / whole.Value * 100, 1, MidpointRounding.AwayFromZero)
                    : AgentLimits.Percent(limit, "percentage");
                windows.Add(new AgentLimit(AgentProviderKind.ClaudeCode, window, percent, AgentLimits.UnixTime(limit, "nextResetTime"),
                    percent >= 100 || left <= 0, now, left, whole));
            }

            return windows;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }

        static double? Points(JsonElement limit, string name) =>
            limit.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;
    }

    /// <summary>The windows of <c>/usage</c>'s text: the session as "5 h", the week, and a week of one model.</summary>
    internal static IReadOnlyList<AgentLimit> UsageLimits(string text, DateTimeOffset now) => UsageLine().Matches(text).Select(match =>
    {
        var scope = match.Groups["scope"].Value;
        var window = match.Groups["session"].Success ? "5 h"
            : scope.Equals("all models", StringComparison.OrdinalIgnoreCase) ? "week"
            : $"week, {scope.Replace(" only", string.Empty, StringComparison.OrdinalIgnoreCase)}";
        var used = double.Parse(match.Groups["used"].Value, System.Globalization.CultureInfo.InvariantCulture);
        return new AgentLimit(AgentProviderKind.ClaudeCode, window, used, ResetTime(match.Groups["when"].Value, now), used >= 100, now);
    }).ToArray();

    /// <summary>
    /// A reset as /usage writes it, in this computer's time: "Oct 4, 3pm", "Oct 4, 3:30pm", "Jan 2, 2027, 3pm"; null
    /// when it does not read.
    /// </summary>
    internal static DateTimeOffset? ResetTime(string text, DateTimeOffset now)
    {
        // en-US writes am and pm in lower case here; the parser takes them in upper.
        var words = System.Text.RegularExpressions.Regex.Replace(text.Trim(), "(am|pm)$", match => match.Value.ToUpperInvariant());
        string[] formats = ["MMM d, htt", "MMM d, h:mmtt", "MMM d, yyyy, htt", "MMM d, yyyy, h:mmtt"];
        if (!DateTime.TryParseExact(words, formats, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var local))
        {
            return null;
        }

        // Without a year it is this one; a date that has passed by more than a day is next year's.
        if (!words.Contains(local.Year.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) &&
            local < now.LocalDateTime.AddDays(-1))
        {
            local = local.AddYears(1);
        }

        return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"^\s*Current (?:(?<session>session)|week \((?<scope>[^)]+)\)):\s*(?<used>\d+(?:\.\d+)?)% used(?:\s*·\s*resets\s+(?<when>[^(\r\n]+?))?(?:\s*\([^)\r\n]*\))?\s*$",
        System.Text.RegularExpressions.RegexOptions.Multiline)]
    private static partial System.Text.RegularExpressions.Regex UsageLine();

    protected override bool IsSignedIn(string answer) =>
        StatusField(answer, "loggedIn") is { ValueKind: JsonValueKind.True };

    protected override string? AccountOf(string answer) =>
        StatusField(answer, "email") is { ValueKind: JsonValueKind.String } email && email.GetString() is { Length: > 0 } text ? text : null;

    /// <summary>A field of <c>claude auth status</c>'s JSON; null when the answer is no JSON or lacks it.</summary>
    private static JsonElement? StatusField(string answer, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(answer);
            return document.RootElement.TryGetProperty(name, out var field) ? field.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Claude Code's stream-json: <c>system/init</c>, <c>assistant</c> text and tool calls, tool results, <c>result</c>.
/// <paramref name="plan"/> is the plan of the session that goes on, which TaskUpdate names by number.
/// </summary>
public sealed class ClaudeEventParser(IReadOnlyList<AgentPlanItem>? plan = null) : AgentEventParser
{
    private static readonly HashSet<string> EditTools = ["Edit", "MultiEdit", "Write", "NotebookEdit"];
    private static readonly HashSet<string> SearchTools = ["Glob", "Grep", "Read", "LS"];
    private static readonly HashSet<string> ShellTools = ["Bash", "PowerShell"];

    // Each call's tool until its result comes back; an edit counts as a change only when that result is not an error.
    private readonly Dictionary<string, string> _pendingTools = [];
    private readonly Dictionary<string, string> _pendingEdits = [];

    // What each call's result will be to the spend meter, the file a read reads, and the message the last request answered with.
    private readonly Dictionary<string, SpendPart> _pendingParts = [];
    private readonly Dictionary<string, string> _pendingReads = [];
    private string? _message;

    // The agent's tasks as TaskCreate and TaskUpdate keep them, by number. A plan without numbers (TodoWrite's) is numbered
    // in order, as Claude Code does.
    private readonly List<AgentPlanItem> _tasks = (plan ?? []).Select((item, index) => item with { Number = item.Number ?? index + 1 }).ToList();

    // A TaskCreate's task until its result tells the number.
    private readonly Dictionary<string, AgentPlanItem> _creating = [];

    protected override void Read(JsonElement root, List<AgentEvent> events)
    {
        switch (Text(root, "type"))
        {
            case "system" when Text(root, "subtype") == "init":
                SessionId = Text(root, "session_id");
                if (Text(root, "model") is { Length: > 0 } model) Model = model;
                var (started, servers) = Describe(root);
                // The model is in the run's header: a start shows as a step only with the MCP servers it found.
                events.Add(new AgentEvent(AgentEventKind.Status, started, servers ? null : AgentEvent.SessionStart) { Model = Model });
                break;
            // Claude Code compacted the session by itself, near the budget or at the model's window.
            case "system" when Text(root, "subtype") == "compact_boundary":
                Meter.Compacted();
                var before = root.TryGetProperty("compact_metadata", out var compacted) ? Number(compacted, "pre_tokens") : 0;
                events.Add(new AgentEvent(AgentEventKind.Status,
                    before > 0 ? $"Claude Code compacted the context (was {AgentContext.Tokens(before)})" : "Claude Code compacted the context"));
                break;
            case "assistant":
                var main = !IsSubagent(root);
                if (main) ReadContext(root, events);
                foreach (var block in Content(root))
                {
                    if (main) Meter.Text(SpendPart.Writing, Written(block));
                    ReadAssistant(block, events, main);
                }

                break;
            case "user":
                foreach (var block in Content(root))
                {
                    if (!IsSubagent(root)) MeasureResult(block);
                    ReadToolResult(block, events);
                }

                break;
            case "result":
                ReadResult(root, events);
                break;
            case "rate_limit_event" when root.TryGetProperty("rate_limit_info", out var info) && Limits(info) is { Count: > 0 } limits:
                events.Add(new AgentEvent(AgentEventKind.Limit, "Usage reported") { Limits = limits });
                break;
        }
    }

    /// <summary>
    /// The subscription's windows as Claude Code reports them when they change: the window the status is about, and
    /// every window it lists with its share used and reset time.
    /// </summary>
    internal static IReadOnlyList<AgentLimit> Limits(JsonElement info)
    {
        var now = DateTimeOffset.Now;
        var rejected = Text(info, "status") == "rejected";
        var type = Text(info, "rateLimitType");
        var limits = new List<AgentLimit>();
        if (info.TryGetProperty("unifiedWindows", out var windows) && windows.ValueKind == JsonValueKind.Object)
        {
            foreach (var window in windows.EnumerateObject())
            {
                if (AgentLimits.WindowName(window.Name) is not { } name) continue;
                limits.Add(new AgentLimit(AgentProviderKind.ClaudeCode, name, AgentLimits.Percent(window.Value, "utilization"),
                    AgentLimits.UnixTime(window.Value, "resetsAt"), rejected && window.Name == type, now));
            }
        }

        if (limits.Count == 0 && AgentLimits.WindowName(type) is { } single)
        {
            limits.Add(new AgentLimit(AgentProviderKind.ClaudeCode, single, AgentLimits.Percent(info, "utilization"),
                AgentLimits.UnixTime(info, "resetsAt"), rejected, now));
        }

        return limits;
    }

    /// <summary>
    /// The context after this message: all the input it read, cached or not. Claude Code repeats a message's usage for
    /// each of its content blocks, so a size is told once, when it changes.
    /// </summary>
    private void ReadContext(JsonElement root, List<AgentEvent> events)
    {
        var usage = root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object &&
                    message.TryGetProperty("usage", out var found)
            ? found
            : default;
        var tokens = Number(usage, "input_tokens") + Number(usage, "cache_read_input_tokens") + Number(usage, "cache_creation_input_tokens");
        // Each message is one request of the model's, whatever number of blocks it comes in.
        if (tokens > 0 && Text(message, "id") is { Length: > 0 } id && id != _message)
        {
            _message = id;
            Meter.Request(tokens, Number(usage, "cache_read_input_tokens"));
        }

        if (tokens > 0 && tokens != ContextTokens) Context(tokens, null, events);
    }

    /// <summary>A subagent's message: its context is its own, not the session's.</summary>
    private static bool IsSubagent(JsonElement root) => Text(root, "parent_tool_use_id").Length > 0;

    /// <summary>What a block of the model's message adds to the context: its text, its thinking, a tool call's input.</summary>
    private static int Written(JsonElement block) => Text(block, "type") switch
    {
        "text" => Text(block, "text").Length,
        "thinking" => Text(block, "thinking").Length,
        "tool_use" => block.TryGetProperty("input", out var input) ? input.GetRawText().Length : 0,
        _ => 0
    };

    /// <summary>What a tool's result adds to the context: its text under the call's part, its pictures as pictures.</summary>
    private void MeasureResult(JsonElement block)
    {
        if (Text(block, "type") != "tool_result") return;
        var id = Text(block, "tool_use_id");
        var part = _pendingParts.Remove(id, out var called) ? called : SpendPart.Commands;
        if (!block.TryGetProperty("content", out var content)) return;
        if (_pendingReads.Remove(id, out var file) && !(block.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True))
        {
            FileRead(file, ResultText(block).Length);
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            Meter.Text(part, content.GetString()?.Length ?? 0);
            return;
        }

        if (content.ValueKind != JsonValueKind.Array) return;
        foreach (var item in content.EnumerateArray())
        {
            if (Text(item, "type") == "image")
            {
                var (width, height) = item.TryGetProperty("source", out var source) ? SpendMeter.ImageSize(Text(source, "data")) : (0, 0);
                Meter.Tokens(SpendPart.Images, SpendMeter.ImageTokens(width, height));
            }
            else
            {
                Meter.Text(part, Text(item, "text").Length);
            }
        }
    }

    /// <summary>What a tool call's result goes to: reading a file, searching, the model's own edit, or a tool's work.</summary>
    private static SpendPart PartOf(string tool, string command) => tool switch
    {
        "Read" or "NotebookRead" => SpendPart.Files,
        "WebSearch" or "WebFetch" => SpendPart.Search,
        _ when EditTools.Contains(tool) => SpendPart.Writing,
        _ when SearchTools.Contains(tool) || (ShellTools.Contains(tool) && IsSearchCommand(command)) => SpendPart.Search,
        _ => SpendPart.Commands
    };

    /// <summary>
    /// The window of the main model: the result lists the models of a run, and the one that read the most is the
    /// session's (a helper model reads little). Null when the result does not say.
    /// </summary>
    private static long? WindowOf(JsonElement result)
    {
        if (!result.TryGetProperty("modelUsage", out var models) || models.ValueKind != JsonValueKind.Object) return null;
        long? window = null;
        var most = -1L;
        foreach (var model in models.EnumerateObject())
        {
            var size = Number(model.Value, "contextWindow");
            var read = Number(model.Value, "inputTokens") + Number(model.Value, "cacheReadInputTokens") + Number(model.Value, "cacheCreationInputTokens");
            if (size > 0 && read > most) (window, most) = (size, read);
        }

        return window;
    }

    private void ReadAssistant(JsonElement block, List<AgentEvent> events, bool main = true)
    {
        switch (Text(block, "type"))
        {
            // A helper's words and its own list are its answer to the session, not the task's: only its steps show.
            case "tool_use" when !main && Text(block, "name") is "TodoWrite" or "TaskCreate" or "TaskUpdate" or "TaskList" or "TaskGet":
            case "text" when !main:
                break;
            case "text" when Text(block, "text").Trim() is { Length: > 0 } text:
                events.Add(new AgentEvent(AgentEventKind.Output, text));
                break;
            case "tool_use":
                var name = Text(block, "name");
                var input = block.TryGetProperty("input", out var value) ? value : default;
                // The agent's own plan is no step of the work: the Task tab shows it as a list.
                if (name == "TodoWrite" && input.ValueKind == JsonValueKind.Object && input.TryGetProperty("todos", out var todos) &&
                    todos.ValueKind == JsonValueKind.Array)
                {
                    var list = todos.EnumerateArray()
                        .Select(todo => new AgentPlanItem(Text(todo, "content"), Text(todo, "status") == "completed", Text(todo, "status") == "in_progress",
                            Text(todo, "activeForm") is { Length: > 0 } doing ? doing : null))
                        .Where(item => item.Text.Length > 0)
                        .ToArray();
                    events.Add(PlanEvent(list));
                    break;
                }

                // Its tasks come one call at a time; a new one is numbered by the result, an old one is named by that number.
                if (name == "TaskCreate" && Text(input, "subject") is { Length: > 0 } subject)
                {
                    _creating[Text(block, "id")] = new AgentPlanItem(subject, false, false, Text(input, "activeForm") is { Length: > 0 } active ? active : null);
                    break;
                }

                if (name == "TaskUpdate" && input.ValueKind == JsonValueKind.Object)
                {
                    UpdateTask(input, events);
                    break;
                }

                // Reading the list changes nothing.
                if (name is "TaskList" or "TaskGet") break;

                var command = Text(input, "command");
                var target = Text(input, "file_path") is { Length: > 0 } file ? file
                    : command.Length > 0 ? command
                    : Text(input, "pattern") is { Length: > 0 } pattern ? pattern
                    : Text(input, "url");
                var search = SearchTools.Contains(name) || (ShellTools.Contains(name) && IsSearchCommand(command));
                // A command's description is the model's own words and may differ for the very same call.
                var arguments = input.ValueKind == JsonValueKind.Object
                    ? string.Join(", ", input.EnumerateObject().Where(field => field.Name != "description").Select(field => $"{field.Name}={field.Value.GetRawText()}"))
                    : string.Empty;
                // An MCP tool is named mcp__<server>__<tool>.
                var mcp = name.StartsWith("mcp__", StringComparison.Ordinal) ? name[5..].Split("__", 2) : [];
                var row = mcp.Length == 2 ? McpCall(mcp[0], mcp[1], input)
                    // A helper is handed a part of the work: which one and what.
                    : name is "Agent" or "Task" && Text(input, "subagent_type") is { Length: > 0 } helper ? $"{name}: {helper} · {Text(input, "description")}"
                    : target.Length > 0 ? $"{name}: {target}" : name;
                var work = mcp.Length == 2 || (ShellTools.Contains(name) && RunsCode(command));
                var handOver = name is "Agent" or "Task" || (name == "Bash" && command.StartsWith(ClaudeCodeProvider.CodexCommand, StringComparison.Ordinal));
                Called(name, row, arguments, search, events, work, image: name == "Read" && RunImages.IsImage(target) ? target : null, handOver);
                var id = Text(block, "id");
                _pendingTools[id] = name;
                _pendingParts[id] = PartOf(name, command);
                if (name == "Read" && Text(input, "file_path") is { Length: > 0 } read && !RunImages.IsImage(read)) _pendingReads[id] = read;
                if (EditTools.Contains(name) && Text(input, "file_path") is { Length: > 0 } edited) _pendingEdits[id] = edited;
                break;
        }
    }

    private void ReadToolResult(JsonElement block, List<AgentEvent> events)
    {
        if (Text(block, "type") != "tool_result") return;
        var id = Text(block, "tool_use_id");
        var failed = block.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True;
        if (_creating.Remove(id, out var created))
        {
            if (!failed) AddTask(created, ResultText(block), events);
            return;
        }

        if (_pendingTools.Remove(id, out var tool) && failed) ToolFailed(tool, ResultText(block), events);
        if (_pendingEdits.Remove(id, out var file) && !failed) Changed(file, events);
    }

    /// <summary>
    /// A created task joins the plan under the number the result tells ("Task #3 created successfully"); one that tells
    /// none gets the next number, as Claude Code counts.
    /// </summary>
    private void AddTask(AgentPlanItem created, string result, List<AgentEvent> events)
    {
        var told = System.Text.RegularExpressions.Regex.Match(result, @"#(\d+)");
        var number = told.Success && int.TryParse(told.Groups[1].Value, out var read) ? read : (_tasks.Max(item => item.Number) ?? 0) + 1;
        var at = _tasks.FindIndex(item => item.Number == number);
        if (at >= 0) _tasks[at] = created with { Number = number };
        else _tasks.Add(created with { Number = number });
        events.Add(PlanEvent([.. _tasks]));
    }

    /// <summary>
    /// TaskUpdate changes a task named by its number: its status, and its words when it gives them; "deleted" takes it
    /// off the plan. A number the plan does not know is not guessed at.
    /// </summary>
    private void UpdateTask(JsonElement input, List<AgentEvent> events)
    {
        var named = input.TryGetProperty("taskId", out var id) && int.TryParse(id.ToString(), out var number) ? number : 0;
        var at = _tasks.FindIndex(item => item.Number == named);
        if (at < 0) return;
        var status = Text(input, "status");
        if (status == "deleted")
        {
            _tasks.RemoveAt(at);
        }
        else
        {
            var task = _tasks[at];
            var known = status is "pending" or "in_progress" or "completed";
            _tasks[at] = task with
            {
                Text = Text(input, "subject") is { Length: > 0 } subject ? subject : task.Text,
                Doing = Text(input, "activeForm") is { Length: > 0 } doing ? doing : task.Doing,
                Done = known ? status == "completed" : task.Done,
                Active = known ? status == "in_progress" : task.Active
            };
        }

        events.Add(PlanEvent([.. _tasks]));
    }

    /// <summary>A tool result's text: a string, or text blocks.</summary>
    private static string ResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content)) return string.Empty;
        if (content.ValueKind == JsonValueKind.String) return content.GetString() ?? string.Empty;
        return content.ValueKind == JsonValueKind.Array
            ? string.Join('\n', content.EnumerateArray().Select(part => Text(part, "text")).Where(text => text.Length > 0))
            : string.Empty;
    }

    private void ReadResult(JsonElement root, List<AgentEvent> events)
    {
        SessionId = Text(root, "session_id") is { Length: > 0 } session ? session : SessionId;
        Turns = (int)Number(root, "num_turns");
        if (root.TryGetProperty("usage", out var usage))
        {
            // The API counts fresh, cache-written and cache-read input apart; together they are all the model read.
            var cached = Number(usage, "cache_read_input_tokens");
            Spent(
                Number(usage, "input_tokens") + Number(usage, "cache_creation_input_tokens") + cached,
                cached,
                Number(usage, "output_tokens"),
                root.TryGetProperty("total_cost_usd", out var cost) && cost.TryGetDecimal(out var usd) ? usd : null,
                cacheWrites: Number(usage, "cache_creation_input_tokens"));
            // The cache keeps a write for 5 minutes or, where the account has it, an hour.
            if (usage.TryGetProperty("cache_creation", out var written))
            {
                CacheMinutes = Number(written, "ephemeral_1h_input_tokens") > 0 ? 60 : Number(written, "ephemeral_5m_input_tokens") > 0 ? 5 : CacheMinutes;
            }
        }

        if (Number(root, "duration_api_ms") is > 0 and var api) ApiTime = TimeSpan.FromMilliseconds(api);

        // The window is told only here; the size it is told with is the last message's.
        if (ContextTokens is { } context && WindowOf(root) is { } window) Context(context, window, events);

        if (root.TryGetProperty("permission_denials", out var denials) && denials.ValueKind == JsonValueKind.Array)
        {
            foreach (var denial in denials.EnumerateArray())
            {
                var tool = Text(denial, "tool_name");
                var input = denial.TryGetProperty("tool_input", out var value) ? value : default;
                // A command is allowed by its own rule, so that "allow" opens only what was asked for.
                var rule = tool == "Bash" && Text(input, "command") is { Length: > 0 } command ? $"Bash({command})" : tool;
                Denied(rule, events, $"Not allowed: {Short(rule)}");
            }
        }

        var failed = root.TryGetProperty("is_error", out var isError) && isError.ValueKind == JsonValueKind.True;
        var text = Text(root, "result").Trim();
        Summary = text;
        if (failed || Text(root, "subtype") is { Length: > 0 } subtype && subtype != "success")
        {
            Failed = true;
            var reason = text.Length > 0 ? text : Text(root, "subtype") == "error_max_turns" ? "Stopped at the turn limit." : "Claude Code failed.";
            events.Add(new AgentEvent(AgentEventKind.Error, reason));
            return;
        }

        events.Add(new AgentEvent(AgentEventKind.Completed, text, Turns > 0 ? $"{Turns} turns" : null));
    }

    private static IEnumerable<JsonElement> Content(JsonElement root) =>
        root.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var content) &&
        content.ValueKind == JsonValueKind.Array
            ? content.EnumerateArray()
            : [];

    /// <summary>The model and the MCP servers the session started with, as the provider reports them.</summary>
    private static (string Text, bool Servers) Describe(JsonElement init)
    {
        var model = Text(init, "model");
        var servers = init.TryGetProperty("mcp_servers", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(server => $"{Text(server, "name")} ({Text(server, "status")})").ToArray()
            : [];
        var text = model.Length > 0 ? $"Model {model}" : "Session started";
        return servers.Length > 0 ? ($"{text}; MCP: {string.Join(", ", servers)}", true) : (text, false);
    }
}
