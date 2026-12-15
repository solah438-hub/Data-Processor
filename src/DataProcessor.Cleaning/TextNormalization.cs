using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DataProcessor.Cleaning;

internal static partial class TextNormalization
{
    [GeneratedRegex(@"[\u00AD\u200B\u2060\uFEFF]", RegexOptions.CultureInvariant)]
    private static partial Regex Invisible();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Space();

    [GeneratedRegex(@"([!?])\1+", RegexOptions.CultureInvariant)]
    private static partial Regex RepeatedPunctuation();

    internal static string Key(string value) =>
        Whitespace(value.Normalize(NormalizationForm.FormKC), false).Replace('’', '\'').ToUpperInvariant();

    internal static string Whitespace(string value, bool preserveLines)
    {
        value = Invisible().Replace(value, "");
        if (!preserveLines)
            return Space().Replace(value, " ").Trim();

        return string.Join('\n', value.ReplaceLineEndings("\n").Split('\n')
            .Select(line => Space().Replace(line, " ").Trim())).Trim('\n');
    }

    internal static string Punctuation(string value) => RepeatedPunctuation().Replace(value, "$1");

    internal static string Case(string value, LetterCase casing, CultureInfo culture)
    {
        if (casing == LetterCase.Preserve || value.Length == 0)
            return value;

        return casing switch
        {
            LetterCase.Upper => value.ToUpper(culture),
            LetterCase.Lower => value.ToLower(culture),
            LetterCase.Title => culture.TextInfo.ToTitleCase(value.ToLower(culture)),
            LetterCase.Sentence => Sentence(value, culture),
            _ => value
        };
    }

    private static string Sentence(string value, CultureInfo culture)
    {
        var lower = value.ToLower(culture);
        var result = new StringBuilder(lower.Length);
        var beginsSentence = true;
        foreach (var rune in lower.EnumerateRunes())
        {
            var text = rune.ToString();
            if (beginsSentence && Rune.IsLetter(rune))
            {
                text = text.ToUpper(culture);
                beginsSentence = false;
            }
            else if (rune.Value is '.' or '!' or '?' or '\n')
                beginsSentence = true;

            result.Append(text);
        }

        return result.ToString();
    }
}
