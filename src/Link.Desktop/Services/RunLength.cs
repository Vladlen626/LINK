using Link.Desktop.Models;

namespace Link.Desktop.Services;

/// <summary>
/// How long an agent's runs in a project usually are, by their tool calls. A run far beyond its usual length is more
/// often going round than nearly done, and each of its steps re-sends the whole session: Link asks the user then whether
/// it goes on (<c>MainWindow.OfferLongRun</c>), and stops nothing by itself.
/// </summary>
public static class RunLength
{
    // So many runs of an agent make its usual length; fewer say too little to ask by.
    private const int FewestRuns = 5;

    /// <summary>
    /// The tool calls that three of four of the agent's runs in the project stayed within (the 75th percentile); the
    /// final check's runs and runs that made no call are not counted. Null when the agent has fewer than five such runs.
    /// </summary>
    public static int? Usual(IEnumerable<AgentTaskRecord> tasks, AgentProviderKind provider)
    {
        var calls = tasks.SelectMany(task => task.Runs)
            .Where(run => run.Provider == provider && !run.Judge && run.ToolCalls > 0)
            .Select(run => run.ToolCalls)
            .Order()
            .ToArray();
        return calls.Length < FewestRuns ? null : calls[(int)Math.Ceiling(calls.Length * 0.75) - 1];
    }
}
