using System.Text.Json.Serialization;

namespace Link.Desktop.Models;

public sealed class LinkProject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; set; }
    public required string DataFolder { get; init; }

    /// <summary>Read from older projects only: the current task is the first line of the project note now.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CurrentTask { get; set; }

    /// <summary>
    /// The project note: its first line is what the user works on now, the rest what the project stands on (goal,
    /// decisions, facts). It goes with questions and tasks as a chip; null until the user writes it.
    /// </summary>
    public ProjectState? State { get; set; }

    /// <summary>The folder the project's work lives in, chosen by the user; null until chosen.</summary>
    public string? WorkspaceRoot { get; set; }

    /// <summary>The read-only runs' rules of an older Link: <see cref="Normalize"/> moves them into <see cref="AgentDoTools"/>.</summary>
    public List<string> AgentReadTools { get; set; } = [];

    /// <summary>Tool rules Claude Code may use without asking here: builds, exports, running code; "always for this project" adds here.</summary>
    public List<string> AgentDoTools { get; set; } = [];

    /// <summary>
    /// The user's own check of the workspace (a build, a linter, smoke tests), run as written after the agent's edits;
    /// null runs none.
    /// </summary>
    public string? CheckCommand { get; set; }

    /// <summary>
    /// Settles what older or hand-edited JSON may leave blank. The rules of an older Link's read-only list join the one
    /// list: no run is read only now.
    /// </summary>
    public void Normalize()
    {
        // The task and the state of older projects become one note, the task its first line.
        if (!string.IsNullOrWhiteSpace(CurrentTask))
        {
            var task = CurrentTask.Trim();
            State = new ProjectState
            {
                Text = State is { } state ? $"{task}\n{state.Text}" : task,
                UpdatedAt = State?.UpdatedAt ?? DateTimeOffset.Now
            };
        }

        CurrentTask = null;
        CheckCommand = string.IsNullOrWhiteSpace(CheckCommand) ? null : CheckCommand.Trim();
        AgentDoTools.AddRange(AgentReadTools.Where(rule => !AgentDoTools.Contains(rule)));
        AgentReadTools.Clear();
    }

    public override string ToString() => Name;
}

/// <summary>The project note: what the user works on now (its first line), decisions and key facts, and when it was written.</summary>
public sealed class ProjectState
{
    public required string Text { get; init; }
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;
}
