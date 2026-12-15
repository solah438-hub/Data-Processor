using System.Globalization;

namespace DataProcessor.Cleaning;

public enum LetterCase { Preserve, Title, Sentence, Upper, Lower }
public enum SpellingLanguage { Disabled, EnglishUS, EnglishUK }
public enum CleaningDecision { Unchanged, Automatic, Review }

public sealed record MatchThresholds(double Review = 0.78, double Automatic = 0.90, double AmbiguityMargin = 0.05)
{
    internal void Validate()
    {
        if (!double.IsFinite(Review) || !double.IsFinite(Automatic) || !double.IsFinite(AmbiguityMargin) ||
            Review < 0 || Automatic < Review || Automatic > 1 || AmbiguityMargin is < 0 or > 1)
            throw new ArgumentException("Confidence thresholds must be between 0 and 1, with review at or below automatic.");
    }
}

public sealed record CleaningOptions(
    LetterCase LetterCase = LetterCase.Preserve,
    bool NormalizeWhitespace = true,
    bool NormalizeUnicode = true,
    bool PreserveLineBreaks = true,
    bool NormalizePunctuation = false,
    bool DetectRepeatedLetters = true,
    bool ApplyAutomatically = true,
    SpellingLanguage Spelling = SpellingLanguage.Disabled,
    MatchThresholds? Thresholds = null,
    CultureInfo? CasingCulture = null);

public sealed record ReplacementRule(string Original, string Replacement);
public sealed record CorrectionCollection(string Name, IReadOnlyList<string> Words, IReadOnlyList<ReplacementRule> Replacements);

public sealed record CleaningResult(string Original, string Cleaned, string? Suggestion, CleaningDecision Decision,
    double? Confidence, string Reason, string? DictionaryWord = null, bool EligibleForAutomatic = false);
