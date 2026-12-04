using System.Linq;
using Link.Desktop.Services;

namespace Link.Desktop.Tests;

internal static class SpeechTextTests
{
    public static void Run()
    {
        Program.Equal("sentences are said one at a time",
            string.Join(" | ", SpeechText.SplitSentences("Claude начал работу. Codex закончил!")), "Claude начал работу. | Codex закончил!");
        Program.Equal("abbreviations and decimals do not split",
            SpeechText.SplitSentences("Это файл, т. е. конфиг версии 1.5. Он лежит рядом.").Count(), 2);

        var words = string.Join(", ", Enumerable.Repeat("и ещё одна деталь настройки", 12));
        var pieces = SpeechText.SplitSentences($"Сначала {words}.").ToList();
        Program.Equal("a very long sentence is split at commas", pieces.Count > 1 && pieces.All(piece => piece.Length <= 220), true);
        Program.Equal("the split keeps every word", string.Join(' ', pieces), $"Сначала {words}.");

        Program.Equal("Russian text", SpeechText.IsRussian("Открой Project Settings и включи Nanite."), true);
        Program.Equal("English text", SpeechText.IsRussian("Open Project Settings."), false);
    }
}
