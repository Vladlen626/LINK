using System.Windows.Media;
using Link.Desktop.Models;
using Link.Desktop.Services;
using Link.Desktop.Windows;

namespace Link.Desktop;

// Captures: a screenshot goes to the agents, with the card or the open task's reply, else on a new task's card.
public partial class MainWindow
{
    private bool _selectingRegion;

    // While the region selector is open another capture would photograph its dimmed overlay.
    private bool CanCapture => !_selectingRegion;

    public async Task CaptureCurrentMonitorAsync()
    {
        if (!CanCapture) return;
        await CaptureWithLinkHiddenAsync(async () => [await _capture.CaptureCurrentMonitorAsync()]);
    }

    public async Task CaptureDesktopAsync()
    {
        if (!CanCapture) return;
        await CaptureWithLinkHiddenAsync(async () => [await _capture.CaptureDesktopAsync()]);
    }

    public async Task CaptureAllMonitorsAsync()
    {
        if (!CanCapture) return;
        await CaptureWithLinkHiddenAsync(_capture.CaptureAllMonitorsAsync);
    }

    /// <summary>
    /// The window the user works in, as it draws itself: Link stays where it is, the focus stays where it was, and the
    /// window gets a short outline. Hidden, Link comes up without taking the focus to show what it took.
    /// </summary>
    public async Task CaptureActiveWindowAsync()
    {
        if (!CanCapture) return;
        var target = _currentApplication.WorkTarget;
        try
        {
            if (!_currentApplication.IsExternalWindow(target))
            {
                throw new InvalidOperationException("No window to capture yet: press the hotkey in the window you mean.");
            }

            var result = await _capture.CaptureWindowAsync(target);
            Outline(target);
            SetStatus("Window captured");
            GiveToAgents([Screenshot(result, WindowLabel(target))], wasActive: IsActive);
        }
        catch (Exception exception)
        {
            SetError(exception.Message);
            ShowPassive();
        }
    }

    public async Task CaptureRegionAsync()
    {
        // A second hotkey press while the selector is open is ignored instead of stacking selectors.
        if (!CanCapture) return;
        _selectingRegion = true;
        var wasVisible = IsVisible;
        var wasActive = IsActive;
        if (wasVisible) Hide();
        await Task.Delay(80);

        try
        {
            var selector = new RegionSelectionWindow();
            if (selector.ShowDialog() == true && selector.SelectedRegion is { } region)
            {
                // The selector's dimmed overlay leaves the screen with the next frame.
                await Task.Delay(50);
                var result = await _capture.CaptureRegionAsync(region);
                SetStatus("Region captured");
                _selectingRegion = false;
                GiveToAgents([Screenshot(result, "Region")], wasActive);
                return;
            }
        }
        catch (Exception exception)
        {
            SetError(exception.Message);
        }
        finally
        {
            _selectingRegion = false;
        }

        PresentAfterCapture(wasActive);
    }

    /// <summary>A monitor, the desktop or all monitors: Link would be in the picture, so it hides for a moment.</summary>
    private async Task CaptureWithLinkHiddenAsync(Func<Task<IReadOnlyList<ScreenshotResult>>> capture)
    {
        var wasVisible = IsVisible;
        var wasActive = IsActive;
        if (wasVisible) Hide();
        await Task.Delay(80);

        try
        {
            var results = await capture();
            SetStatus(results.Count == 1 ? "Screenshot captured" : $"Captured {results.Count} monitors");
            GiveToAgents([.. results.Select(result => Screenshot(result, ScreenLabel(result.Source)))], wasActive);
        }
        catch (Exception exception)
        {
            SetError(exception.Message);
            PresentAfterCapture(wasActive);
        }
    }

    /// <summary>A screenshot as the agents get it: kept out of the screenshots' rotation while a card or a task needs it.</summary>
    private ContextItem Screenshot(ScreenshotResult result, string label) => new()
    {
        Type = ContextItemType.Screenshot,
        Label = label,
        FilePath = _history.Keep(result.FilePath),
        MimeType = "image/png"
    };

    /// <summary>
    /// Screenshots go with the card or the open task's reply, Link coming up as it was (active only if it was active);
    /// with neither open, a new task's card takes them, ready for its goal.
    /// </summary>
    private void GiveToAgents(IReadOnlyList<ContextItem> shots, bool wasActive)
    {
        if (_agentPanel?.TakePictures([.. shots.Select(shot => shot.FilePath!)]) == true)
        {
            PresentAfterCapture(wasActive);
            return;
        }

        var snapshot = TakeSnapshot(_projects.ActiveProject);
        OpenAgentCard(snapshot with { Context = [.. snapshot.Context, .. shots] });
    }

    /// <summary>After a capture Link is back as it was: active only if it was active, so the app in front keeps its focus.</summary>
    private void PresentAfterCapture(bool wasActive)
    {
        if (wasActive) ShowAndActivate();
        else ShowPassive();
    }

    /// <summary>A short outline around the captured window, unless the user turned it off or the window fills its screen.</summary>
    private void Outline(IntPtr window)
    {
        if (!_settings.Current.OutlineCapturedWindow || Fullscreen.Of(window) != FullscreenKind.None) return;
        CaptureOutline.Flash(window, (Brush)FindResource("AccentBrush"));
    }

    private string WindowLabel(IntPtr window) =>
        _currentApplication.GetContext(window)?.ProcessName is { Length: > 0 } name ? $"{name} window" : "Window";

    private static string ScreenLabel(string source) => source switch
    {
        "desktop" => "Screen",
        "monitor" => "Monitor",
        _ when source.StartsWith("monitor-", StringComparison.Ordinal) => source.Replace("monitor-", "Monitor "),
        _ => "Screenshot"
    };

    /// <summary>A game in exclusive fullscreen is in front: a window over it would throw it out of full screen.</summary>
    private static bool OverExclusiveFullscreen() =>
        Fullscreen.Of(NativeMethods.GetForegroundWindow()) == FullscreenKind.Exclusive;
}
