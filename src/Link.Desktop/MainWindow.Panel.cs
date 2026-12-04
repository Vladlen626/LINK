using System.Globalization;
using Link.Desktop.Models;

namespace Link.Desktop;

// The project itself (its note and workspace) in the window's right column.
public partial class MainWindow
{
    private readonly ProjectPanel _projectPanel = new();

    /// <summary>The project's settings in the Link window's right column, its note ready for typing.</summary>
    private void ShowProjectSettings()
    {
        ShowLinkWindow();
        ShowProjectColumn();
        _projectPanel.FocusNote();
    }

    /// <summary>The project note as it goes with every task: first in its context. Null when the project has none.</summary>
    private static ContextItem? ProjectNote(LinkProject project) =>
        project.State is { } note
            ? new ContextItem
            {
                Type = ContextItemType.ProjectState,
                Label = $"Project note · {note.UpdatedAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}",
                Text = note.Text
            }
            : null;

    /// <summary>The project's column: wired once, with the window.</summary>
    private void WirePanels()
    {
        _projectPanel.NoteChanged += OnNoteChanged;
        _projectPanel.EditEnded += _projects.Save;
        _projectPanel.WorkspaceChosen += OnWorkspaceChosen;
        _projectPanel.MapRequested += () => _ = WriteProjectMapAsync(_projects.ActiveProject);
        _projectPanel.FileRequested += ShowFile;
        _projectPanel.MemoryRequested += ShowMemory;
        // Saved with the note, when the field is left.
        _projectPanel.CheckCommandChanged += command => _projects.ActiveProject.CheckCommand = command.Length == 0 ? null : command;
        ProjectHost.Child = _projectPanel;
    }

    /// <summary>The active project anew in the window: its column and its tasks.</summary>
    private void RefreshProjectPanel() => RefreshStudioProject();

    // Typing goes into the project at once, so a task started meanwhile takes it; it is saved when the field is left.
    private void OnNoteChanged(string text)
    {
        var note = text.Length == 0 ? null : new ProjectState { Text = text };
        _projects.ActiveProject.State = note;
        _projectPanel.ShowNoteDate(note);
    }

    private void OnWorkspaceChosen(string? folder)
    {
        _projects.ActiveProject.WorkspaceRoot = folder;
        _projects.Save();
        _projectPanel.ShowProject(_projects.ActiveProject);
        UpdateProjectTabs();
        SetStatus(folder is null ? "Workspace folder forgotten" : $"Workspace: {folder}");
    }
}
