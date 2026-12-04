namespace Link.Desktop.Models;

/// <summary>What Link is up to, as its tray icon shows it while Link is hidden.</summary>
public enum LinkState
{
    Idle,

    /// <summary>An agent works.</summary>
    Working,

    /// <summary>Link waits for the user: an agent asks, or a task failed while Link was hidden.</summary>
    NeedsDecision,

    /// <summary>A task finished while Link was hidden; it stays so until Link is shown again.</summary>
    Done
}
