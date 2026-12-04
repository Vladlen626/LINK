using System.Globalization;
using Link.Desktop.Models;
using Link.Desktop.Services;

namespace Link.Desktop;

// Input: what goes with a task besides its words, taken as one snapshot; and how Link tells news while it is away.
public partial class MainWindow
{
    /// <summary>What Link has to say for link.log: agent tasks not saved, remote commands.</summary>
    public event Action<string>? DiagnosticsReported;

    /// <summary>A task's start: the words and the project's note.</summary>
    private static InputSnapshot TakeSnapshot(LinkProject project, string prompt = "") => new()
    {
        ProjectId = project.Id,
        ProjectName = project.Name,
        Text = prompt.Trim(),
        Context = ProjectNote(project) is { } note ? [note] : []
    };

    private void NotifyIfAway(LinkProject project, string title, string message, TaskWork? work = null)
    {
        // Someone looking at Link already sees the result on its task, or by the Studio tab's dot.
        if (IsActive) return;
        NotificationRequested?.Invoke($"{title} · {project.Name}", message, project.Id, work?.Record.Id);
    }

    // A one-glance preview for a notification or the history: plain words without Markdown markers or code fences.
    private static string ToPreviewText(string markdown) =>
        string.Join(' ', markdown.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("```", StringComparison.Ordinal) && !MarkdownRenderer.IsRuleLine(line))
            .Select(line => line.TrimStart('#', '>', '-', '*', '+', ' ')
                .Replace("**", string.Empty, StringComparison.Ordinal)
                .Replace("`", string.Empty, StringComparison.Ordinal)));

    /// <summary>When something in the tasks happened: the time today, the day before that.</summary>
    private static string ShortTime(DateTimeOffset at)
    {
        var when = at.ToLocalTime();
        return when.Date == DateTime.Today
            ? when.ToString("HH:mm", CultureInfo.InvariantCulture)
            : when.ToString("d MMM", CultureInfo.InvariantCulture);
    }
}
