using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Link.Desktop.Models;
using Link.Desktop.Services;
using Microsoft.Win32;

namespace Link.Desktop;

/// <summary>
/// The project's column of the Link window: the project note and the workspace with its map, skills, check and version control.
/// It only shows and edits; the card does the work behind each action.
/// </summary>
public partial class ProjectPanel : UserControl
{
    private bool _showing;
    private string? _workspace;
    private string? _map;

    public ProjectPanel() => InitializeComponent();

    /// <summary>The note was typed: its first line is the focus, the rest what the project stands on.</summary>
    public event Action<string>? NoteChanged;

    /// <summary>The note or the check lost the keyboard: what was typed can be saved.</summary>
    public event Action? EditEnded;

    /// <summary>A workspace folder was chosen, or null when the user forgot it.</summary>
    public event Action<string?>? WorkspaceChosen;

    /// <summary>The map of the workspace is to be written or brought up to date.</summary>
    public event Action? MapRequested;

    /// <summary>A file or folder to show in Link's viewer: the workspace, a skill's SKILL.md, the map.</summary>
    public event Action<string>? FileRequested;

    /// <summary>The project's memory, to be shown in Link's viewer.</summary>
    public event Action? MemoryRequested;

    /// <summary>The check after edits was typed; empty runs none.</summary>
    public event Action<string>? CheckCommandChanged;

    public void ShowProject(LinkProject project)
    {
        _showing = true;
        NoteBox.Text = project.State?.Text ?? string.Empty;
        CheckCommandBox.Text = project.CheckCommand ?? string.Empty;
        _showing = false;
        ShowNoteDate(project.State);
        _workspace = project.WorkspaceRoot;
        // The folder's own name tells it apart; the whole path is in the tooltip.
        WorkspaceText.Text = _workspace is null ? "Not chosen yet"
            : Path.GetFileName(Path.TrimEndingDirectorySeparator(_workspace)) is { Length: > 0 } name ? name
            : _workspace;
        WorkspaceText.Foreground = (Brush)FindResource(_workspace is null ? "MutedBrush" : "LinkTextBrush");
        WorkspaceOpenButton.IsEnabled = _workspace is not null;
        WorkspaceOpenButton.ToolTip = _workspace is null ? null : $"Open its files in Link\n{_workspace}";
        ClearWorkspaceButton.Visibility = _workspace is null ? Visibility.Collapsed : Visibility.Visible;
        WorkspaceTools.Visibility = _workspace is null ? Visibility.Collapsed : Visibility.Visible;
        var map = _workspace is null ? null : new FileInfo(ProjectMap.PathIn(_workspace));
        // A repository that keeps its own map is the one map: Link writes none beside it.
        var shared = _workspace is null ? null : ProjectMap.Shared(_workspace);
        MapText.Text = shared is not null ? $"{ProjectMap.Relative(_workspace!, shared)} · the repository's own"
            : map is { Exists: true } ? $"{ProjectMap.RelativePath} · {map.LastWriteTime.ToString("d MMM", CultureInfo.InvariantCulture)}"
            : "No map yet";
        _map = shared ?? (map is { Exists: true } ? map.FullName : null);
        MapOpenButton.IsEnabled = _map is not null;
        MapText.Foreground = (Brush)FindResource(_map is null ? "MutedBrush" : "LinkTextBrush");
        MapButton.Visibility = shared is null ? Visibility.Visible : Visibility.Collapsed;
        MapButton.Content = map is { Exists: true } ? "Update map" : "Write map";
        VcsText.Text = _workspace is null ? string.Empty
            : AgentChanges.IsGit(_workspace) ? "Git: undo puts back what an agent changed"
            : AgentChanges.IsPerforce(_workspace) ? "Perforce: agents open files with p4 edit; Link lists what they changed but cannot undo it"
            : "No version control: Link lists what an agent changed but cannot undo it";
        var notes = _workspace is null ? 0 : ProjectMemory.Notes(_workspace).Count;
        MemoryText.Text = notes > 0 ? $"Memory · Claude's {notes} {(notes == 1 ? "note" : "notes")}" : "Memory · no notes kept yet";
        MemoryButton.IsEnabled = notes > 0 || _map is not null;
        MemoryText.Foreground = (Brush)FindResource(MemoryButton.IsEnabled ? "LinkTextBrush" : "MutedBrush");
        var skills = ProjectSkills.In(_workspace);
        SkillsList.ItemsSource = skills;
        SkillsEmptyText.Visibility = skills.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowNoteDate(ProjectState? note) =>
        NoteDateText.Text = note is null ? string.Empty : $"updated {note.UpdatedAt.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";

    public void FocusNote()
    {
        // The panel appears without taking the focus; typing needs it.
        Window.GetWindow(this)?.Activate();
        NoteBox.Focus();
        NoteBox.CaretIndex = NoteBox.Text.Length;
    }

    private void NoteBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        NotePlaceholder.Visibility = NoteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_showing) NoteChanged?.Invoke(NoteBox.Text.Trim());
    }

    private void CheckCommandBox_OnTextChanged(object sender, TextChangedEventArgs e)
    {
        CheckPlaceholder.Visibility = CheckCommandBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_showing) CheckCommandChanged?.Invoke(CheckCommandBox.Text.Trim());
    }

    private void Field_OnLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EditEnded?.Invoke();

    private void ChooseWorkspace_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder this project's work lives in",
            InitialDirectory = _workspace ?? string.Empty
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) WorkspaceChosen?.Invoke(dialog.FolderName);
    }

    private void ClearWorkspace_OnClick(object sender, RoutedEventArgs e) => WorkspaceChosen?.Invoke(null);

    private void WorkspaceOpen_OnClick(object sender, RoutedEventArgs e)
    {
        if (_workspace is not null) FileRequested?.Invoke(_workspace);
    }

    private void Map_OnClick(object sender, RoutedEventArgs e) => MapRequested?.Invoke();

    private void MapOpen_OnClick(object sender, RoutedEventArgs e)
    {
        if (_map is not null) FileRequested?.Invoke(_map);
    }

    private void Memory_OnClick(object sender, RoutedEventArgs e) => MemoryRequested?.Invoke();

    private void Skill_OnClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProjectSkill skill) FileRequested?.Invoke(skill.FilePath);
    }
}
