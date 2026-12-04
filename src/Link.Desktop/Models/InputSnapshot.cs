namespace Link.Desktop.Models;

/// <summary>What the user gave for a task: its words and what goes with them.</summary>
public sealed record InputSnapshot
{
    public required Guid ProjectId { get; init; }
    public required string ProjectName { get; init; }

    /// <summary>The prompt, typed or dictated.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>The project note and the screenshots.</summary>
    public IReadOnlyList<ContextItem> Context { get; init; } = [];
}
