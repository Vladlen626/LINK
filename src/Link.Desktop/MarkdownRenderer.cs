using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Link.Desktop;

/// <summary>
/// Markdown as document blocks, for the agents' answers: headings, rules, tables, quotes, lists,
/// code, bold, inline code and links. Each block comes with its source, so that a streaming answer keeps the blocks
/// that did not change. The brushes are those <paramref name="resources"/> finds, so the theme of its window holds.
/// A file or folder named in inline code or a link becomes a link; a relative one starts from <paramref name="folder"/>.
/// </summary>
public sealed class MarkdownRenderer(FrameworkElement resources, Action<Uri> openLink, string? folder = null)
{
    /// <summary>
    /// Gives each block of <paramref name="text"/> to <paramref name="add"/>, in order, with its source and a way to build
    /// it. A complete fenced block that <paramref name="fence"/> knows by its language (and its code) is built by it.
    /// </summary>
    public void Render(string text, Action<string, Func<Block>> add, Func<string, string, Func<Block>?>? fence = null)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var index = 0;
        while (index < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
            {
                index++;
                continue;
            }

            var start = index;
            var source = () => string.Join('\n', lines, start, index - start);
            if (lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                var language = lines[index].TrimStart()[3..].Trim();
                index++;
                var codeLines = new List<string>();
                while (index < lines.Length && !lines[index].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[index++]);
                }

                var closed = index < lines.Length;
                if (closed) index++;
                var code = string.Join('\n', codeLines);
                if (closed && fence?.Invoke(language, code) is { } special)
                {
                    add(source(), special);
                    continue;
                }

                add(source(), () => new Paragraph(new Run(code))
                {
                    Margin = new Thickness(0, 3, 0, 10),
                    Padding = new Thickness(9, 7, 9, 7),
                    Background = Brush("ResponseCodeBrush"),
                    FontFamily = Mono,
                    FontSize = 12.5,
                    LineHeight = 18
                });
                continue;
            }

            if (TryGetHeading(lines[index], out var headingLevel, out var headingText))
            {
                index++;
                add(source(), () =>
                {
                    var heading = new Paragraph
                    {
                        Margin = new Thickness(0, start == 0 ? 0 : 5, 0, 5),
                        FontSize = headingLevel switch { 1 => 17, 2 => 15.5, _ => 14.5 },
                        FontWeight = FontWeights.SemiBold,
                        LineHeight = 22
                    };
                    AddInlineContent(heading.Inlines, headingText);
                    return heading;
                });
                continue;
            }

            if (IsRuleLine(lines[index]))
            {
                index++;
                add(source(), () => new Paragraph
                {
                    Margin = new Thickness(0, 2, 0, 11),
                    BorderBrush = Brush("HairlineBrush"),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    FontSize = 1,
                    LineHeight = 1
                });
                continue;
            }

            if (IsTableLine(lines[index]))
            {
                while (index < lines.Length && IsTableLine(lines[index])) index++;
                var rows = lines[start..index];
                add(source(), () => CreateTable(rows));
                continue;
            }

            if (IsQuoteLine(lines[index]))
            {
                while (index < lines.Length && IsQuoteLine(lines[index])) index++;
                var quoteLines = lines[start..index].Select(line => line.TrimStart()[1..].Trim()).Where(line => line.Length > 0).ToArray();
                add(source(), () =>
                {
                    var quote = new Paragraph
                    {
                        Margin = new Thickness(0, 0, 0, 9),
                        Padding = new Thickness(9, 1, 0, 1),
                        BorderBrush = Brush("AquaBrush"),
                        BorderThickness = new Thickness(2.5, 0, 0, 0),
                        Foreground = Brush("MutedBrush")
                    };
                    AddInlineContent(quote.Inlines, string.Join(' ', quoteLines));
                    return quote;
                });
                continue;
            }

            if (TryGetListItem(lines[index], numbered: false, out _) || TryGetListItem(lines[index], numbered: true, out _))
            {
                var numbered = !TryGetListItem(lines[index], numbered: false, out _);
                var items = new List<string>();
                while (index < lines.Length)
                {
                    if (TryGetListItem(lines[index], numbered, out var item)) items.Add(item);
                    // A wrapped item goes on in the lines under it that start nothing of their own.
                    else if (!string.IsNullOrWhiteSpace(lines[index]) && !StartsBlock(lines[index])) items[^1] += " " + lines[index].Trim();
                    else break;
                    index++;
                }

                add(source(), () => CreateList(items, numbered));
                continue;
            }

            while (index < lines.Length && !string.IsNullOrWhiteSpace(lines[index]) && !StartsBlock(lines[index])) index++;
            var words = string.Join(' ', lines[start..index].Select(line => line.Trim()));
            add(source(), () =>
            {
                var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 9) };
                AddInlineContent(paragraph.Inlines, words);
                return paragraph;
            });
        }
    }

    /// <summary>A line of dashes, stars or underscores: a rule between parts.</summary>
    public static bool IsRuleLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= 3 && (trimmed.All(ch => ch == '-') || trimmed.All(ch => ch == '*') || trimmed.All(ch => ch == '_'));
    }

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas");

    private Brush Brush(string key) => (Brush)resources.FindResource(key);

    private System.Windows.Documents.List CreateList(IEnumerable<string> items, bool numbered)
    {
        var list = new System.Windows.Documents.List
        {
            MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(18, 1, 0, 9),
            Padding = new Thickness(0)
        };

        foreach (var itemText in items)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 3) };
            AddInlineContent(paragraph.Inlines, itemText);
            list.ListItems.Add(new ListItem(paragraph));
        }

        return list;
    }

    private static bool StartsBlock(string line) =>
        line.TrimStart().StartsWith("```", StringComparison.Ordinal) ||
        TryGetHeading(line, out _, out _) ||
        IsRuleLine(line) ||
        IsTableLine(line) ||
        IsQuoteLine(line) ||
        TryGetListItem(line, numbered: false, out _) ||
        TryGetListItem(line, numbered: true, out _);

    private static bool IsTableLine(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length > 1 && trimmed[0] == '|' && trimmed.IndexOf('|', 1) > 0;
    }

    private static bool IsQuoteLine(string line) => line.TrimStart().StartsWith('>');

    private Paragraph CreateTable(IReadOnlyList<string> lines)
    {
        // Monospace columns keep tables readable without a grid control.
        var rows = lines
            .Select(SplitTableRow)
            .Where(cells => !cells.All(cell => cell.Length > 0 && cell.All(ch => ch is '-' or ':')))
            .ToList();
        var columns = rows.Max(row => row.Count);
        var widths = Enumerable.Range(0, columns)
            .Select(column => rows.Max(row => column < row.Count ? row[column].Length : 0))
            .ToArray();
        var formatted = rows
            .Select(row => string.Join("  ", Enumerable.Range(0, columns)
                .Select(column => (column < row.Count ? row[column] : string.Empty).PadRight(widths[column]))).TrimEnd())
            .ToList();

        var table = new Paragraph
        {
            Margin = new Thickness(0, 3, 0, 10),
            Padding = new Thickness(9, 7, 9, 7),
            Background = Brush("ResponseCodeBrush"),
            FontFamily = Mono,
            FontSize = 12.5,
            LineHeight = 18
        };
        table.Inlines.Add(new Bold(new Run(formatted[0])));
        if (formatted.Count > 1) table.Inlines.Add(new Run("\n" + string.Join('\n', formatted.Skip(1))));
        return table;
    }

    private static List<string> SplitTableRow(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|')) trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal)) trimmed = trimmed[..^1];
        return Regex.Split(trimmed, @"(?<!\\)\|")
            .Select(cell => cell.Trim().Replace("\\|", "|", StringComparison.Ordinal)
                .Replace("**", string.Empty, StringComparison.Ordinal)
                .Replace("`", string.Empty, StringComparison.Ordinal))
            .ToList();
    }

    private static bool TryGetHeading(string line, out int level, out string text)
    {
        var trimmed = line.TrimStart();
        level = 0;
        while (level < trimmed.Length && level < 6 && trimmed[level] == '#') level++;
        if (level == 0 || level >= trimmed.Length || trimmed[level] != ' ')
        {
            text = string.Empty;
            return false;
        }

        text = trimmed[(level + 1)..].Trim();
        return text.Length > 0;
    }

    private static bool TryGetListItem(string line, bool numbered, out string text)
    {
        var trimmed = line.TrimStart();
        if (!numbered)
        {
            if (trimmed.Length >= 2 && trimmed[1] == ' ' && trimmed[0] is '-' or '*' or '+')
            {
                text = trimmed[2..].Trim();
                return true;
            }
        }
        else
        {
            var separator = trimmed.IndexOf(". ", StringComparison.Ordinal);
            if (separator > 0 && trimmed[..separator].All(char.IsDigit))
            {
                text = trimmed[(separator + 2)..].Trim();
                return true;
            }
        }

        text = string.Empty;
        return false;
    }

    private void AddInlineContent(InlineCollection inlines, string text)
    {
        var plainStart = 0;
        var index = 0;
        while (index < text.Length)
        {
            if (!TryReadInline(text, index, out var inline, out var next))
            {
                index++;
                continue;
            }

            if (index > plainStart) inlines.Add(new Run(text[plainStart..index]));
            inlines.Add(inline);
            index = plainStart = next;
        }

        if (plainStart < text.Length) inlines.Add(new Run(text[plainStart..]));
    }

    private bool TryReadInline(string text, int index, [NotNullWhen(true)] out Inline? inline, out int next)
    {
        inline = null;
        next = index;
        if (text[index] == '`')
        {
            var end = text.IndexOf('`', index + 1);
            if (end < 0) return false;
            next = end + 1;
            if (LocalFile(text[(index + 1)..end], folder) is { } file)
            {
                inline = FileLink(new Run(text[(index + 1)..end]) { FontFamily = Mono, FontSize = 12.5 }, file);
                return true;
            }

            inline = new Run(text[(index + 1)..end])
            {
                Background = Brush("ResponseCodeBrush"),
                FontFamily = Mono,
                FontSize = 12.5
            };
            return true;
        }

        if (text[index] == '*' && index + 1 < text.Length && text[index + 1] == '*')
        {
            var end = text.IndexOf("**", index + 2, StringComparison.Ordinal);
            if (end < 0) return false;
            var bold = new Bold();
            AddInlineContent(bold.Inlines, text[(index + 2)..end]);
            inline = bold;
            next = end + 2;
            return true;
        }

        if (text[index] == '[')
        {
            var labelEnd = text.IndexOf(']', index + 1);
            if (labelEnd < 0 || labelEnd + 1 >= text.Length || text[labelEnd + 1] != '(') return false;
            var targetEnd = text.IndexOf(')', labelEnd + 2);
            if (targetEnd < 0) return false;
            var target = text[(labelEnd + 2)..targetEnd];
            Uri.TryCreate(target, UriKind.Absolute, out var uri);
            if (uri?.Scheme is not ("http" or "https"))
            {
                // [the map](docs/map.md): a file or folder of the task, shown in Link.
                if (LocalFile(uri is { IsFile: true } ? uri.LocalPath : Uri.UnescapeDataString(target), folder) is not { } file) return false;
                var label = new Span();
                AddInlineContent(label.Inlines, text[(index + 1)..labelEnd]);
                inline = FileLink(label, file);
                next = targetEnd + 1;
                return true;
            }

            var link = new Hyperlink
            {
                NavigateUri = uri,
                Foreground = Brush("LinkTextBrush"),
                ToolTip = uri.AbsoluteUri
            };
            AddInlineContent(link.Inlines, text[(index + 1)..labelEnd]);
            link.RequestNavigate += (_, e) =>
            {
                e.Handled = true;
                openLink(e.Uri);
            };
            inline = link;
            next = targetEnd + 1;
            return true;
        }

        return false;
    }

    private static readonly string[] Pictures = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];
    private static readonly Regex LineSuffix = new(@"(?<=\S):\d+(:\d+)?$");

    /// <summary>
    /// An existing file or folder the text names: by its full path (%TEMP% and the like expanded), or from
    /// <paramref name="folder"/>; "index.html:42" names the file. Null otherwise.
    /// </summary>
    internal static string? LocalFile(string code, string? folder = null)
    {
        var path = Environment.ExpandEnvironmentVariables(code.Trim());
        if (LineSuffix.Match(path) is { Success: true } line) path = path[..line.Index];
        try
        {
            if (!Path.IsPathFullyQualified(path))
            {
                if (folder is null || path.Length == 0) return null;
                path = Path.Combine(folder, path);
            }

            return File.Exists(path) || Directory.Exists(path) ? Path.GetFullPath(path) : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    internal static bool IsPicture(string path) => Pictures.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>A file or folder the answer names opens in Link's viewer on a click; a picture shows below its path, so the agent's frame is seen without opening it.</summary>
    private Inline FileLink(Inline text, string file)
    {
        var uri = new Uri(file);
        var link = new Hyperlink(text)
        {
            NavigateUri = uri,
            Foreground = Brush("LinkTextBrush"),
            ToolTip = "Open " + file
        };
        link.RequestNavigate += (_, e) =>
        {
            e.Handled = true;
            openLink(e.Uri);
        };
        if (!IsPicture(file) || Thumbnail(file) is not { } picture) return link;

        picture.Cursor = Cursors.Hand;
        picture.ToolTip = link.ToolTip;
        picture.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            openLink(uri);
        };
        var span = new Span(link);
        span.Inlines.Add(new LineBreak());
        span.Inlines.Add(new InlineUIContainer(picture) { BaselineAlignment = BaselineAlignment.Bottom });
        span.Inlines.Add(new LineBreak());
        return span;
    }

    /// <summary>The picture decoded small and read at once, so the agent can write the file again; null when it cannot be read.</summary>
    private static Image? Thumbnail(string file)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(file);
            bitmap.DecodePixelHeight = 360;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.EndInit();
            bitmap.Freeze();
            return new Image { Source = bitmap, MaxHeight = 180, MaxWidth = 360, Stretch = Stretch.Uniform, Margin = new Thickness(0, 4, 0, 4) };
        }
        catch (Exception exception) when (exception is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// <c>MarkdownText.Source</c> on a read-only RichTextBox: the text shown as formatted Markdown, rebuilt when it changes.
/// The box is as tall as its text, so the mouse wheel goes on to the list it sits in.
/// </summary>
public static class MarkdownText
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(string), typeof(MarkdownText), new PropertyMetadata(null, OnSourceChanged));

    public static string? GetSource(DependencyObject element) => (string?)element.GetValue(SourceProperty);

    public static void SetSource(DependencyObject element, string? value) => element.SetValue(SourceProperty, value);

    /// <summary>The folder the text's relative paths start from: the task's workspace, a Markdown file's own folder.</summary>
    public static readonly DependencyProperty FolderProperty = DependencyProperty.RegisterAttached(
        "Folder", typeof(string), typeof(MarkdownText), new PropertyMetadata(null, OnFolderChanged));

    public static string? GetFolder(DependencyObject element) => (string?)element.GetValue(FolderProperty);

    public static void SetFolder(DependencyObject element, string? value) => element.SetValue(FolderProperty, value);

    private static void OnSourceChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not RichTextBox box) return;
        if (e.OldValue is null)
        {
            box.PreviewMouseWheel -= PassWheel;
            box.PreviewMouseWheel += PassWheel;
        }

        Show(box);
    }

    // The folder can come after the text: the paths it names become links then.
    private static void OnFolderChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is RichTextBox box && GetSource(box) is not null) Show(box);
    }

    private static void Show(RichTextBox box)
    {
        var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 20 };
        // Bound, not copied: a box in a template can get its text before its style, and a copy kept the default black.
        foreach (var property in new[] { TextElement.FontFamilyProperty, TextElement.FontSizeProperty, TextElement.ForegroundProperty })
        {
            document.SetBinding(property, new Binding(property.Name) { Source = box });
        }

        new MarkdownRenderer(box, uri => Open(box, uri), GetFolder(box)).Render(GetSource(box) ?? string.Empty, (_, create) => document.Blocks.Add(create()));
        // The last block's space below would only pad the turn.
        if (document.Blocks.LastBlock is { } last) last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
        box.Document = document;
    }

    private static void PassWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject box || VisualTreeHelper.GetParent(box) is not UIElement parent) return;
        e.Handled = true;
        parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender });
    }

    /// <summary>A file the text names, asked of the window around the box: Link shows it in its own viewer.</summary>
    public static readonly RoutedEvent FileRequestedEvent = EventManager.RegisterRoutedEvent(
        "FileRequested", RoutingStrategy.Bubble, typeof(EventHandler<FileRequestedEventArgs>), typeof(MarkdownText));

    // A file goes to the window when it shows files itself; a page, or a file no window took, opens with its app.
    private static void Open(UIElement box, Uri uri)
    {
        if (uri.IsFile)
        {
            var request = new FileRequestedEventArgs(FileRequestedEvent, uri.LocalPath);
            box.RaiseEvent(request);
            if (request.Handled) return;
        }

        Open(uri);
    }

    internal static void Open(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.IsFile ? uri.LocalPath : uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // No browser took the link: the text still shows where it goes.
        }
    }
}

/// <summary>The file a Markdown text's link names, for <see cref="MarkdownText.FileRequestedEvent"/>.</summary>
public sealed class FileRequestedEventArgs(RoutedEvent routedEvent, string path) : RoutedEventArgs(routedEvent)
{
    public string Path { get; } = path;
}
