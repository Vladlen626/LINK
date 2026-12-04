using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;

namespace Link.Desktop.Services;

public sealed class ScreenshotHistoryService
{
    private readonly StoragePaths _paths;
    private readonly SettingsService _settings;

    public ScreenshotHistoryService(StoragePaths paths, SettingsService settings)
    {
        _paths = paths;
        _settings = settings;
        Prune();
    }

    public ScreenshotResult Save(Bitmap bitmap, string source, bool prune = true)
    {
        var path = CreatePath(source, _paths.Screenshots);
        bitmap.Save(path, ImageFormat.Png);
        if (prune) Prune();
        return new ScreenshotResult(path, LoadPreview(path), source);
    }

    /// <summary>
    /// A picture pasted from the clipboard. One for the agents (a card or a reply in the Studio) is <paramref name="kept"/>:
    /// it goes with the pictures sent to the bot, out of the screenshots' rotation, which would delete it after five
    /// more while the card waits or the task still reads it.
    /// </summary>
    public string SaveClipboardImage(BitmapSource bitmap, bool kept = false)
    {
        var path = CreatePath("clipboard", kept ? _paths.Images : _paths.Screenshots);
        using (var stream = File.Create(path))
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }

        if (!kept) Prune();
        return path;
    }

    /// <summary>
    /// A screenshot for the agents goes where the pasted pictures are, out of the screenshots' rotation: a card may wait
    /// across a restart and a task still reads it. Returns its new path.
    /// </summary>
    public string Keep(string path)
    {
        var kept = Path.Combine(_paths.Images, Path.GetFileName(path));
        File.Move(path, kept);
        return kept;
    }

    public void Prune(IEnumerable<string>? additionallyProtected = null)
    {
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (additionallyProtected is not null)
        {
            protectedPaths.UnionWith(additionallyProtected.Select(Path.GetFullPath));
        }

        var files = new DirectoryInfo(_paths.Screenshots)
            .EnumerateFiles("*.png")
            .OrderByDescending(file => file.CreationTimeUtc)
            .Where(file => !protectedPaths.Contains(file.FullName))
            .Skip(_settings.Current.ScreenshotHistorySize)
            .ToArray();

        foreach (var file in files)
        {
            try
            {
                file.Delete();
            }
            catch (IOException)
            {
                // A preview can briefly hold a file; it will be pruned next time.
            }
        }
    }

    private static string CreatePath(string source, string folder) =>
        Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{source}-{Guid.NewGuid():N}.png");

    private static BitmapImage LoadPreview(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 640;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}

public sealed record ScreenshotResult(string FilePath, BitmapImage Preview, string Source);
