namespace DataProcessor.Cleaning;

internal sealed class FuzzyIndex
{
    private readonly Dictionary<string, List<Entry>> exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> deletions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> repetition = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Entry>> tokenOrder = new(StringComparer.Ordinal);

    internal FuzzyIndex(IEnumerable<string> words)
    {
        foreach (var word in words.Distinct(StringComparer.Ordinal))
        {
            var key = TextNormalization.Key(word);
            if (key.Length == 0)
                continue;

            var entry = new Entry(word, key);
            Add(exact, key, entry);
            if (key.Length is < 4 or > 96 || !CleaningEngine.IsPhrase(key))
                continue;

            foreach (var signature in DeleteOne(key).Distinct(StringComparer.Ordinal))
                Add(deletions, signature, entry);
            Add(repetition, CollapseRepeated(key), entry);
            if (key.Contains(' '))
                Add(tokenOrder, SortTokens(key), entry);
        }
    }

    internal Match? Find(string value, string displayValue, bool detectRepeats, MatchThresholds thresholds)
    {
        if (exact.TryGetValue(value, out var equivalents))
        {
            var best = equivalents.Find(entry => entry.Value == displayValue) ?? equivalents[0];
            return new Match(best.Value, 1, equivalents.Count == 1, equivalents.Count > 1, "Exact dictionary match");
        }

        if (value.Length is < 4 or > 96 || !CleaningEngine.IsPhrase(value))
            return null;

        var entries = new HashSet<Entry>();
        Collect(deletions, value, entries);
        foreach (var signature in DeleteOne(value))
        {
            Collect(exact, signature, entries);
            Collect(deletions, signature, entries);
        }

        if (detectRepeats)
            Collect(repetition, CollapseRepeated(value), entries);
        if (value.Contains(' '))
            Collect(tokenOrder, SortTokens(value), entries);

        return Pick(entries.Select(entry => Score(value, entry, detectRepeats)).OfType<Match>(), thresholds);
    }

    internal static Match? Pick(IEnumerable<Match> candidates, MatchThresholds thresholds)
    {
        Match? best = null;
        Match? closest = null;
        Match? nextClosest = null;
        foreach (var candidate in candidates)
        {
            if (best is null || candidate.Score > best.Score ||
                (candidate.Score == best.Score && string.CompareOrdinal(candidate.Value, best.Value) < 0))
                best = candidate;

            if (closest is null || candidate.ComparisonScore > closest.ComparisonScore)
            {
                nextClosest = closest;
                closest = candidate;
            }
            else if (nextClosest is null || candidate.ComparisonScore > nextClosest.ComparisonScore)
                nextClosest = candidate;
        }

        if (best is null || best.Score < thresholds.Review)
            return null;

        var rival = ReferenceEquals(closest, best) ? nextClosest : closest;
        return best with { Ambiguous = rival is not null && best.ComparisonScore - rival.ComparisonScore <= thresholds.AmbiguityMargin + 1e-9 };
    }

    internal static Match? Score(string input, Entry entry, bool detectRepeats)
    {
        var other = entry.Key;
        if (input == other)
            return new Match(entry.Value, 1, true, false, "Exact dictionary match");

        var repeated = detectRepeats && input.Length != other.Length && CollapseRepeated(input) == CollapseRepeated(other);
        var tokenMatch = input.Contains(' ') && other.Contains(' ') && SortTokens(input) == SortTokens(other);
        if (!repeated && !tokenMatch && Math.Abs(input.Length - other.Length) > 1)
            return null;

        var (levenshtein, damerau) = Distances(input, other);
        if (damerau > 1 && !repeated && !tokenMatch)
            return null;

        var maximum = (double)Math.Max(input.Length, other.Length);
        var score = 0.15 * (1 - levenshtein / maximum) + 0.42 * (1 - damerau / maximum) + 0.43 * JaroWinkler(input, other);
        var insertion = damerau == 1 && input.Length != other.Length;
        var transposed = damerau == 1 && levenshtein == 2 && input.Length == other.Length;
        var strongTypo = (insertion || transposed) && Math.Min(input.Length, other.Length) >= 5;
        if (transposed && input.Length == 3)
            score = Math.Max(score, 0.90);
        if (repeated && damerau > 1)
            score = Math.Max(score, 0.86);
        if (tokenMatch)
            score = Math.Max(score, 0.87);
        var comparable = score;
        if (strongTypo)
            score = Math.Min(score + 0.055, 0.99);
        if (repeated && damerau == 1)
            score = Math.Max(score, 0.94);

        var reason = repeated ? "Repeated letter variation" : tokenMatch ? "Same words in a different order" :
            transposed ? "Adjacent letters transposed" : insertion ? "One missing or extra character" : "One substituted character";

        return new Match(entry.Value, score, strongTypo && !tokenMatch, false, reason, comparable);
    }

    private static (int Levenshtein, int Damerau) Distances(string left, string right)
    {
        // All callers use bounded keys. Keep only the preceding rows needed for an adjacent transposition.
        Span<int> levPrevious = stackalloc int[right.Length + 1];
        Span<int> levCurrent = stackalloc int[right.Length + 1];
        Span<int> damEarlier = stackalloc int[right.Length + 1];
        Span<int> damPrevious = stackalloc int[right.Length + 1];
        Span<int> damCurrent = stackalloc int[right.Length + 1];
        for (var col = 0; col <= right.Length; col++)
            levPrevious[col] = damPrevious[col] = col;

        for (var row = 1; row <= left.Length; row++)
        {
            levCurrent[0] = damCurrent[0] = row;
            for (var col = 1; col <= right.Length; col++)
            {
                var cost = left[row - 1] == right[col - 1] ? 0 : 1;
                levCurrent[col] = Math.Min(levPrevious[col - 1] + cost, 1 + Math.Min(levCurrent[col - 1], levPrevious[col]));
                damCurrent[col] = Math.Min(damPrevious[col - 1] + cost, 1 + Math.Min(damCurrent[col - 1], damPrevious[col]));
                if (row > 1 && col > 1 && left[row - 1] == right[col - 2] && left[row - 2] == right[col - 1])
                    damCurrent[col] = Math.Min(damCurrent[col], damEarlier[col - 2] + 1);
            }

            var swap = levPrevious;
            levPrevious = levCurrent;
            levCurrent = swap;
            swap = damEarlier;
            damEarlier = damPrevious;
            damPrevious = damCurrent;
            damCurrent = swap;
        }

        return (levPrevious[^1], damPrevious[^1]);
    }

    private static double JaroWinkler(string left, string right)
    {
        Span<bool> leftMatches = stackalloc bool[left.Length];
        Span<bool> rightMatches = stackalloc bool[right.Length];
        leftMatches.Clear();
        rightMatches.Clear();
        var window = Math.Max(0, Math.Max(left.Length, right.Length) / 2 - 1);
        var matches = 0;
        for (var index = 0; index < left.Length; index++)
        {
            for (var candidate = Math.Max(0, index - window); candidate < Math.Min(right.Length, index + window + 1); candidate++)
            {
                if (rightMatches[candidate] || left[index] != right[candidate])
                    continue;
                leftMatches[index] = rightMatches[candidate] = true;
                matches++;
                break;
            }
        }

        if (matches == 0)
            return 0;

        var rightIndex = 0;
        var different = 0;
        for (var index = 0; index < left.Length; index++)
        {
            if (!leftMatches[index])
                continue;
            while (!rightMatches[rightIndex])
                rightIndex++;
            if (left[index] != right[rightIndex++])
                different++;
        }

        var jaro = (matches / (double)left.Length + matches / (double)right.Length + (matches - different / 2d) / matches) / 3;
        var prefix = 0;
        while (prefix < Math.Min(4, Math.Min(left.Length, right.Length)) && left[prefix] == right[prefix])
            prefix++;
        return jaro > 0.7 ? jaro + prefix * 0.1 * (1 - jaro) : jaro;
    }

    internal static IEnumerable<string> DeleteOne(string value)
    {
        for (var index = 0; index < value.Length; index++)
            yield return value.Remove(index, 1);
    }

    private static string CollapseRepeated(string value) => string.Concat(value.Where((c, i) => i == 0 || !char.IsLetter(c) || c != value[i - 1]));

    private static string SortTokens(string value) => string.Join(' ', value.Split(' ').Order(StringComparer.Ordinal));

    private static void Add(Dictionary<string, List<Entry>> index, string key, Entry entry)
    {
        if (!index.TryGetValue(key, out var matches))
            index.Add(key, matches = []);
        matches.Add(entry);
    }

    private static void Collect(Dictionary<string, List<Entry>> index, string key, HashSet<Entry> matches)
    {
        if (index.TryGetValue(key, out var values))
            matches.UnionWith(values);
    }

    internal sealed record Entry(string Value, string Key);
    internal sealed record Match(string Value, double Score, bool Automatic, bool Ambiguous, string Reason, double? Similarity = null)
    {
        internal double ComparisonScore => Similarity ?? Score;
    }
}
