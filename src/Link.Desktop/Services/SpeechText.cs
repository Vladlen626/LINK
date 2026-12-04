using System.Text.RegularExpressions;

namespace Link.Desktop.Services;

/// <summary>Plain text for the voices: which language it is in, and the sentences to say one at a time.</summary>
public static partial class SpeechText
{
    // A sentence this long is split at a comma or a dash, so its first words sound sooner.
    private const int LongSentence = 220;
    private const int SplitTarget = 160;

    /// <summary>Russian text keeps English terms, so a quarter of Cyrillic letters already means Russian.</summary>
    public static bool IsRussian(string text)
    {
        int cyrillic = 0, latin = 0;
        foreach (var ch in text)
        {
            // А–я, Ё, ё
            if (ch is >= 'А' and <= 'я' or 'Ё' or 'ё') cyrillic++;
            else if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z') latin++;
        }

        return cyrillic > 0 && cyrillic * 3 >= latin;
    }

    /// <summary>Sentences of plain text; one longer than a breath is split at a comma or a dash.</summary>
    public static IEnumerable<string> SplitSentences(string text) =>
        SentenceBreak().Split(text)
            .Select(sentence => sentence.Trim())
            .Where(sentence => sentence.Any(char.IsLetterOrDigit))
            .SelectMany(SplitLong);

    private static IEnumerable<string> SplitLong(string sentence)
    {
        while (sentence.Length > LongSentence)
        {
            var cut = PhraseBreak().Matches(sentence[..SplitTarget]).LastOrDefault();
            // Too early a break would leave a scrap; then the sentence is said whole.
            if (cut is null || cut.Index < SplitTarget / 3) break;
            yield return sentence[..(cut.Index + 1)].Trim();
            sentence = sentence[(cut.Index + cut.Length)..].Trim();
        }

        if (sentence.Length > 0) yield return sentence;
    }

    // A stop, then a space and a capital, a digit or an opening quote: "т. е." and "1.5" stay whole.
    [GeneratedRegex(@"(?<=[.!?…][""»”)\]]*)\s+(?=[\p{Lu}\d«""“(\[])")]
    private static partial Regex SentenceBreak();

    // Where a long sentence may pause: after a comma, a semicolon or a colon, or at a dash.
    [GeneratedRegex(@"[,;:](?=\s)|\s[—–-](?=\s)")]
    private static partial Regex PhraseBreak();
}
