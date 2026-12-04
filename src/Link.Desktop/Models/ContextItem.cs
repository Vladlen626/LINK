namespace Link.Desktop.Models;

public sealed class ContextItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ContextItemType Type { get; init; }
    public required string Label { get; init; }
    public string? Text { get; init; }
    public string? FilePath { get; init; }
    public string? MimeType { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
}

public enum ContextItemType
{
    Screenshot,

    /// <summary>The project note. It goes with a new task.</summary>
    ProjectState
}
