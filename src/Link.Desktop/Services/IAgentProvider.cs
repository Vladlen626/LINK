using Link.Desktop.Models;

namespace Link.Desktop.Services;

/// <summary>
/// What an agent can do and where the user's code goes, for the inspector and the recommendations: whether it runs on a
/// subscription (and has usage windows), reads images, takes an effort setting, and who sees the code.
/// </summary>
public sealed record AgentCapabilities(bool Subscription, bool Images, bool Effort, string SeesCode)
{
    /// <summary>What an agent is taken to do until its provider says otherwise.</summary>
    public static AgentCapabilities Usual { get; } = new(true, true, true, "the provider");
}

/// <summary>
/// A command-line agent that works in a workspace: Claude Code or Codex. Its own sign-in, tools and
/// permissions do the work; Link starts it, follows its events and stops it.
/// </summary>
public interface IAgentProvider
{
    AgentProviderKind Kind { get; }

    /// <summary>The name the user sees: "Claude Code" or "Codex".</summary>
    string Name { get; }

    AgentCapabilities Capabilities => AgentCapabilities.Usual;

    /// <summary>The effort levels its CLI takes, lowest first; the card offers them beside the CLI's own default.</summary>
    IReadOnlyList<AgentChoice> Efforts { get; }

    /// <summary>The models Settings offers beside the CLI's own default; reading them may touch the disk.</summary>
    IReadOnlyList<AgentChoice> Models { get; }

    /// <summary>
    /// The name the CLI is given for <paramref name="model"/>, as Settings or a task keeps it. The same, unless the
    /// provider maps it: Claude Code on another provider's address takes a family's alias for a full Claude name.
    /// </summary>
    string? Takes(string? model) => model;

    /// <summary>The effort the CLI is given for <paramref name="effort"/>, one of <see cref="Efforts"/>' values where the provider folds levels (GLM's plan).</summary>
    string? TakesEffort(string? effort) => effort;

    /// <summary>The agent's CLI, null when it is not installed: the task card offers no agent without one.</summary>
    string? FindExecutable();

    /// <summary>The effort levels <paramref name="model"/> takes, lowest first, each with what it is for; null: the CLI's own model.</summary>
    IReadOnlyList<AgentChoice> EffortsOf(string? model);

    /// <summary>The model and effort the CLI runs on when Link leaves them to it, as its own config says; null when unknown.</summary>
    (string? Model, string? Effort) OwnSetup { get; }

    /// <summary>
    /// Whether the CLI is found and signed in, and its version, by <paramref name="setup"/>'s file (null finds it) and
    /// account, which may not be saved yet. Runs the CLI, so call it off the UI path.
    /// </summary>
    Task<AgentProviderStatus> CheckAsync(AgentSettings setup, CancellationToken cancellationToken);

    /// <summary>
    /// Runs the task and reports its events as they come. Cancelling stops the agent and its child processes; the
    /// result then says it was stopped. Throws when the CLI is not found or cannot start.
    /// </summary>
    Task<AgentResult> RunAsync(AgentTask task, IProgress<AgentEvent> progress, CancellationToken cancellationToken);

    /// <summary>
    /// The subscription's usage windows as they stand now, asked of the CLI without a model run (Claude Code's /usage,
    /// Codex's app-server); none when it cannot tell, such as without a subscription. Runs the CLI: off the UI path.
    /// </summary>
    Task<IReadOnlyList<AgentLimit>> ReadLimitsAsync(CancellationToken cancellationToken);
}
