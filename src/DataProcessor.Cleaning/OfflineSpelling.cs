using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace DataProcessor.Cleaning;

internal sealed partial class OfflineSpelling
{
    private static readonly Lazy<OfflineSpelling> American = new(() => new OfflineSpelling("en_US.txt"));
    private static readonly Lazy<OfflineSpelling> British = new(() => new OfflineSpelling("en_GB-ise.txt"));
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ'";
    private readonly FrozenDictionary<string, string> words;

    private OfflineSpelling(string resource)
    {
        using var stream = typeof(OfflineSpelling).Assembly.GetManifestResourceStream($"DataProcessor.Cleaning.Lexicons.{resource}")
            ?? throw new InvalidOperationException("The offline spelling word list is missing.");
        using var reader = new StreamReader(stream);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } word)
        {
            var key = TextNormalization.Key(word);
            if (key.Length is > 0 and <= 40 && !key.Contains(' ') && CleaningEngine.IsPhrase(key))
                entries.TryAdd(key, word.Trim());
        }

        words = entries.ToFrozenDictionary(StringComparer.Ordinal);
    }

    internal static OfflineSpelling? For(SpellingLanguage language) => language switch
    {
        SpellingLanguage.EnglishUS => American.Value,
        SpellingLanguage.EnglishUK => British.Value,
        _ => null
    };

    internal bool Knows(string key) => words.ContainsKey(key);

    internal FuzzyIndex.Match? Suggest(string text, MatchThresholds thresholds, bool detectRepeats)
    {
        var changed = false;
        var ambiguous = false;
        var confidence = 1d;
        var suggested = Words().Replace(text, match =>
        {
            var token = match.Value;
            if (token.Length is < 3 or > 32 || token.All(char.IsUpper))
                return token;

            var key = TextNormalization.Key(token);
            if (Knows(key))
                return token;

            var best = FuzzyIndex.Pick(Candidates(key).Distinct(StringComparer.Ordinal)
                .Where(candidate => words.TryGetValue(candidate, out var word) && word.Any(char.IsLower))
                .Select(candidate => FuzzyIndex.Score(key, new FuzzyIndex.Entry(words[candidate], candidate), detectRepeats))
                .OfType<FuzzyIndex.Match>(), thresholds);

            if (best is null)
                return token;

            changed = true;
            ambiguous |= best.Ambiguous;
            confidence = Math.Min(confidence, best.Score);
            return char.IsUpper(token[0]) ? char.ToUpperInvariant(best.Value[0]) + best.Value[1..] : best.Value;
        });

        return changed ? new FuzzyIndex.Match(suggested, confidence, false, ambiguous, "Offline spelling suggestion") : null;
    }

    private static IEnumerable<string> Candidates(string key)
    {
        foreach (var deletion in FuzzyIndex.DeleteOne(key))
            yield return deletion;
        for (var index = 0; index <= key.Length; index++)
        {
            foreach (var letter in Alphabet)
            {
                yield return key.Insert(index, letter.ToString());
                if (index < key.Length && key[index] != letter)
                    yield return key.Remove(index, 1).Insert(index, letter.ToString());
            }

            if (index + 1 < key.Length && key[index] != key[index + 1])
                yield return string.Concat(key.AsSpan(0, index), new string([key[index + 1], key[index]]), key.AsSpan(index + 2));
        }
    }

    [GeneratedRegex(@"\p{L}[\p{L}\p{M}]*(?:['’]\p{L}+)*", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Words();
}
