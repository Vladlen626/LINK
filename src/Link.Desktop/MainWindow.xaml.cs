using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Link.Desktop.Models;
using Link.Desktop.Services;
using Link.Desktop.Windows;

namespace Link.Desktop;

public partial class MainWindow : Window
{
    private readonly SettingsService _settings;
    private readonly ProjectService _projects;
    private readonly ScreenCaptureService _capture;
    private readonly CurrentApplicationService _currentApplication;
    private readonly ScreenshotHistoryService _history;
    private readonly VoiceSession _voice;
    private readonly SoundCues _cues;
    // What came while Link was hidden, a finished or a failed task; it lasts until Link is shown.
    private LinkState? _unseen;
    private bool _loadingProject = true;

    public MainWindow(
        SettingsService settings,
        ProjectService projects,
        ScreenCaptureService capture,
        CurrentApplicationService currentApplication,
        ScreenshotHistoryService history,
        VoiceSession voice,
        AgentCoordinator agents,
        AgentLimits limits,
        UsageReport usage,
        UsageHistory spending,
        SoundCues cues,
        string cardDraftFile)
    {
        _cardDraftFile = cardDraftFile;
        _usage = usage;
        _spending = spending;
        _settings = settings;
        _projects = projects;
        _capture = capture;
        _currentApplication = currentApplication;
        _history = history;
        _voice = voice;
        _cues = cues;
        _agents = agents;
        _limits = limits;

        InitializeComponent();
        _voice.PhaseChanged += OnVoicePhaseChanged;
        _voice.DraftChanged += OnVoiceDraftChanged;
        SetUpWindow();
        LoadProject(_projects.ActiveProject);
        _loadingProject = false;

        SourceInitialized += OnSourceInitialized;
        PreviewKeyDown += OnPreviewKeyDown;
        KeyDown += OnKeyDown;
        IsVisibleChanged += OnVisibleChanged;
        Loaded += OnLoaded;
        Activated += OnActivated;
        Closing += OnClosing;
    }

    public event Action? SettingsRequested;

    /// <summary>A Windows notification is due: title, message, the project it opens and the agent's task, if it is of one.</summary>
    public event Action<string, string, Guid, Guid?>? NotificationRequested;

    /// <summary>What Link is up to, or its status line, changed: the tray shows both while Link is hidden.</summary>
    public event Action<LinkState, string>? LinkStateChanged;

    public bool AllowClose { get; set; }

    public void ApplySettings()
    {
        // The agents' models and levels, Auto or the context budget may have changed: an open card and the
        // Studio's header and inspector follow, without losing what the user typed or picked on the card.
        _agentPanel?.RefreshSetup();
        RefreshStudio();
    }

    /// <summary>The show/hide hotkey: Link in front hides; hidden, minimized or behind other windows, it comes forward.</summary>
    public void ToggleVisible()
    {
        if (IsVisible && IsActive && WindowState != WindowState.Minimized)
        {
            HideLinkWindow();
        }
        else if (OverExclusiveFullscreen())
        {
            NotificationRequested?.Invoke(
                "Link stays hidden over this game",
                "It would throw the game out of exclusive fullscreen. Switch the game to borderless to use Link over it.",
                _projects.ActiveProject.Id,
                null);
        }
        else
        {
            ShowAndActivate();
        }
    }

    public void ShowNonBlockingWarning(string message) => SetStatus(message);

    /// <summary>Brings Link up on a project when its notification is clicked, with the agent's task it was about.</summary>
    public void ShowProject(Guid projectId, Guid? taskId = null)
    {
        var work = taskId is { } id ? WorkOf(id) : null;
        if (_projects.Projects.FirstOrDefault(project => project.Id == projectId) is { } project) SwitchProject(project);
        ShowLinkWindow();
        if (work is not null) OpenAgentTask(work.Record);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        ThemeService.PaintFrame(this);
        ApplySettings();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // A task left waiting for a usage limit's reset goes on waiting; its file is read once Link has nothing else to do.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(RearmContinue));
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) return;
        // Shown, Link tells its news itself.
        _unseen = null;
        ReportState();
        // The Harness and the Spend are not built while Link is hidden.
        RefreshStudio();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        // Coming back from an app the user worked in makes it the target.
        _currentApplication.LatchRecent();
        // Back from editing a rules, role or skill file: the inspector reads it again.
        RefreshStudio();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveWindowState();
        if (!AllowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        SaveCardDraft();
        KeepRunsCutShort();
        StopAllRuns();
        _history.Prune();
    }

    /// <summary>The Link window in front.</summary>
    public void ShowAndActivate() => ShowLinkWindow();

    /// <summary>Hides Link completely: work already started goes on, and the show/hide hotkey brings it back.</summary>
    private void HideLinkWindow()
    {
        SaveWindowState();
        Hide();
    }

    /// <summary>
    /// Shows Link without taking the focus from the app in front. Over a game in exclusive fullscreen Link stays hidden:
    /// a window would throw the game out of full screen, so the news comes by voice and notification.
    /// </summary>
    private void ShowPassive()
    {
        if (IsVisible || OverExclusiveFullscreen()) return;
        ShowActivated = false;
        Show();
        ShowActivated = true;
    }

    private LinkState State => AnyRunning ? LinkState.Working : _unseen ?? LinkState.Idle;

    private void SetStatus(string message)
    {
        StatusText.Text = message;
        ReportState();
    }

    private void SetError(string message) => SetStatus($"Error: {message}");

    private void ReportState() => LinkStateChanged?.Invoke(State, StatusText.Text);

    private void LoadProject(LinkProject project)
    {
        UpdateProjectTabs();
        RefreshProjectPanel();
    }

    private void SwitchProject(LinkProject project)
    {
        if (_loadingProject || project.Id == _projects.ActiveProject.Id) return;
        _projects.SetActive(project);
        LoadProject(project);
        _projects.Save();
        RearmContinue();
    }

    private void CreateProject()
    {
        var dialog = new CreateProjectWindow { Owner = this };
        if (dialog.ShowDialog() != true) return;
        // A card is made for its project: it goes with the project Link leaves.
        if (_cardRun is not null) CancelCard();
        var project = _projects.Create(dialog.ProjectName);
        LoadProject(project);
        // A new project starts with its note and workspace.
        ShowProjectSettings();
    }

    /// <summary>A project for a folder, named by it and working there; it becomes the current one. Returns its name.</summary>
    public string AddProjectForFolder(string folder)
    {
        if (_cardRun is not null) CancelCard();
        var project = _projects.Create(Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)));
        project.WorkspaceRoot = folder;
        _projects.Save();
        LoadProject(project);
        return project.Name;
    }

    private void RenameCurrentProject()
    {
        var dialog = new CreateProjectWindow(_projects.ActiveProject.Name, isRename: true) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _projects.Rename(_projects.ActiveProject, dialog.ProjectName);
        UpdateProjectTabs();
        RefreshProjectPanel();
    }

    private void RemoveCurrentProject()
    {
        if (_projects.Projects.Count <= 1) return;
        var project = _projects.ActiveProject;
        var result = MessageBox.Show(
            $"Remove ‘{project.Name}’ from Link? Its local data folder will be kept.",
            "Remove project",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes) return;

        if (_cardRun is not null) CancelCard();
        var next = _projects.Remove(project);
        LoadProject(next);
        SetStatus("Project removed; local files were kept");
    }

    private void Settings_OnClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    /// <summary>
    /// The window's keys, wherever the focus is: Ctrl+B the sidebar; Ctrl+Shift+H the Harness; Ctrl+Shift+U the Spend;
    /// Ctrl+N a new task.
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var keys = Keyboard.Modifiers;
        if (keys == ModifierKeys.Control && e.Key == Key.B) ShowSidebar(!Place.SidebarOpen);
        else if (keys == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.H) ToggleSide(StudioSide.Harness);
        else if (keys == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.U) ToggleSide(StudioSide.Spend);
        else if (keys == ModifierKeys.Control && e.Key == Key.N) _agentPanel?.RequestNewTask();
        else return;
        e.Handled = true;
    }

    /// <summary>Esc, once what has the focus let it pass (a menu, a box of its own): it silences Link, then closes the viewer.</summary>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (_voice.IsSpeaking) _voice.StopSpeaking();
        else if (Viewer.Visibility == Visibility.Visible) CloseViewer();
        else return;
        e.Handled = true;
    }
}
