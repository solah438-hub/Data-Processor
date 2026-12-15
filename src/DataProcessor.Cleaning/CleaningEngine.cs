using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DataProcessor.Cleaning;

public sealed partial class CleaningEngine
{
    private readonly CleaningOptions options;
    private readonly MatchThresholds thresholds;
    private readonly CultureInfo culture;
    private readonly FuzzyIndex dictionary;
    private readonly Dictionary<string, string> replacements = new(StringComparer.Ordinal);
    private readonly OfflineSpelling? spelling;

    public CleaningEngine(CleaningOptions options, CorrectionCollection? collection = null)
    {
        this.options = options;
        thresholds = options.Thresholds ?? new MatchThresholds();
        thresholds.Validate();
        culture = options.CasingCulture ?? CultureInfo.InvariantCulture;
        if (collection is not null)
        {
            ValidateCollection(collection);
            foreach (var rule in collection.Replacements)
                replacements.TryAdd(TextNormalization.Key(rule.Original), rule.Replacement);
        }

        dictionary = new FuzzyIndex(collection?.Words ?? []);
        spelling = OfflineSpelling.For(options.Spelling);
    }

    public CleaningResult Analyze(string original)
    {
        ArgumentNullException.ThrowIfNull(original);
        if (LooksStructured(original))
            return new(original, original, null, CleaningDecision.Unchanged, null, "Structured value");

        var key = TextNormalization.Key(original);
        if (key.Length > 0 && replacements.TryGetValue(key, out var replacement))
            return Decide(original, replacement, 1, true, "Explicit replacement rule");

        var cleaned = options.NormalizeUnicode ? original.Normalize(NormalizationForm.FormC) : original;
        if (options.NormalizeWhitespace)
            cleaned = TextNormalization.Whitespace(cleaned, options.PreserveLineBreaks);
        if (options.NormalizePunctuation)
            cleaned = TextNormalization.Punctuation(cleaned);

        var match = dictionary.Find(TextNormalization.Key(cleaned), cleaned, options.DetectRepeatedLetters, thresholds);
        if (match is not null)
        {
            if (original == match.Value)
                return new(original, original, null, CleaningDecision.Unchanged, null, "Already matches the dictionary");

            var reason = match.Ambiguous ? $"{match.Reason}. Multiple dictionary entries have similar confidence" : match.Reason;
            var knownWord = match.Score < 1 && spelling?.Knows(TextNormalization.Key(cleaned)) == true;
            return Decide(original, match.Value, match.Score, match.Automatic && !match.Ambiguous && !knownWord,
                reason, match.Value);
        }

        if (spelling?.Suggest(cleaned, thresholds, options.DetectRepeatedLetters) is { } suggestion)
            return Decide(original, TextNormalization.Case(suggestion.Value, options.LetterCase, culture), suggestion.Score,
                false, suggestion.Ambiguous ? "Offline spelling suggestion. Several spellings have similar confidence" : "Offline spelling suggestion");

        cleaned = TextNormalization.Case(cleaned, options.LetterCase, culture);
        return Decide(original, cleaned, null, true, "Text normalization");
    }

    private CleaningResult Decide(string original, string suggestion, double? confidence,
        bool canApply, string reason, string? dictionaryWord = null)
    {
        if (original == suggestion)
            return new(original, original, null, CleaningDecision.Unchanged, null, "No change needed");

        var eligible = canApply && (confidence is null || confidence >= thresholds.Automatic);
        var automatic = options.ApplyAutomatically && eligible;
        return automatic
            ? new(original, suggestion, null, CleaningDecision.Automatic, confidence, reason, dictionaryWord, eligible)
            : new(original, original, suggestion, CleaningDecision.Review, confidence, reason, dictionaryWord, eligible);
    }

    public static void ValidateCollection(CorrectionCollection collection)
    {
        if (string.IsNullOrWhiteSpace(collection.Name) || collection.Name.Length > 100)
            throw new ArgumentException("Give the collection a name of up to 100 characters.");
        if (collection.Words.Count > 20_000 || collection.Replacements.Count > 20_000)
            throw new ArgumentException("A collection can contain up to 20,000 words and 20,000 replacement rules.");
        if (collection.Words.Any(word => !SafeEntry(word)) ||
            collection.Replacements.Any(rule => !SafeEntry(rule.Original) || !SafeEntry(rule.Replacement)))
            throw new ArgumentException("Each entry needs 1–160 characters. Entries cannot start with a spreadsheet formula marker.");

        var originals = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rule in collection.Replacements)
        {
            var key = TextNormalization.Key(rule.Original);
            if (!originals.TryAdd(key, rule.Replacement) && originals[key] != rule.Replacement)
                throw new ArgumentException("Conflicting replacement rules share the same original value.");
        }
    }

    private static bool SafeEntry(string value) => value.Length <= 160 && !value.Contains('\n') && !value.Contains('\r') &&
        TextNormalization.Key(value) is { Length: > 0 } key && key[0] is not ('=' or '+' or '-' or '@');

    private static bool LooksStructured(string value)
    {
        if (value.Length == 0)
            return false;

        var trimmed = value.AsSpan().TrimStart();
        while (!trimmed.IsEmpty && trimmed[0] is '\uFEFF' or '\u200B' or '\u2060' or '\u00AD')
            trimmed = trimmed[1..].TrimStart();
        if (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@')
            return true;

        return value.EnumerateRunes().Any(Rune.IsDigit) || value.AsSpan().IndexOfAny("@:/\\_=") >= 0;
    }

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M}]*(?:['\- ][\p{L}\p{M}]+)*$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PhrasePattern();

    internal static bool IsPhrase(string value) => PhrasePattern().IsMatch(value);
}
