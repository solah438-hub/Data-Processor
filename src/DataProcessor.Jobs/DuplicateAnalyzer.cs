using System.Text;
using DataProcessor.Workbooks;

namespace DataProcessor.Jobs;

public sealed record DuplicateFinding(string Kind, string Example, string Locations, int Count)
{
    public string Display => $"{Kind} · {Count:N0} cells · {Example} · {Locations}";
}

public sealed record DuplicateScan(IReadOnlyList<DuplicateFinding> Findings, int Count, bool NearLimitReached);

public sealed class DuplicateAnalyzer(WorkbookReader reader)
{
    public DuplicateScan Read(WorkbookInfo workbook, Worksheet worksheet, JobRecipe recipe, CancellationToken token)
    {
        var groups = new Dictionary<string, Group>(StringComparer.Ordinal);
        var targets = WorkbookTargets.Parse(recipe.Targets, recipe.ExcludeHeader);
        foreach (var cell in reader.ReadSelectedText(workbook, worksheet, targets, recipe.IncludeHidden, token))
        {
            var key = string.Join(' ', cell.Text.Normalize(NormalizationForm.FormC).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .ToUpperInvariant();
            if (key.Length == 0)
                continue;
            if (!groups.TryGetValue(key, out var group))
                groups.Add(key, group = new Group(cell.Text));
            group.Add(cell);
        }

        var findings = new List<DuplicateFinding>();
        var count = 0;
        foreach (var group in groups.Values.Where(group => group.Count > 1))
            Add(new DuplicateFinding(group.Kind, group.First, string.Join(", ", group.Locations), group.Count));

        // Index near matches only for plain, short labels. Exact and normalized grouping still covers the full selection.
        var limited = groups.Count > 25_000;
        if (!limited)
        {
            var indexed = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (key, group) in groups)
            {
                token.ThrowIfCancellationRequested();
                if (key.Length is < 5 or > 48 || key.Any(c => !char.IsLetter(c) && c is not (' ' or '\'' or '-')))
                    continue;
                var candidates = new HashSet<string>(StringComparer.Ordinal);
                if (indexed.TryGetValue(key, out var direct))
                    candidates.UnionWith(direct);
                foreach (var signature in Signatures(key))
                {
                    if (indexed.TryGetValue(signature, out var variants))
                        candidates.UnionWith(variants);
                }
                foreach (var related in candidates.Where(value => IsOneEdit(key, value)))
                {
                    var other = groups[related];
                    Add(new DuplicateFinding("Near duplicate", $"{other.First} / {group.First}",
                        $"{other.Locations[0]}, {group.Locations[0]}", other.Count + group.Count));
                }

                foreach (var signature in Signatures(key).Append(key).Distinct(StringComparer.Ordinal))
                {
                    if (!indexed.TryGetValue(signature, out var variants))
                        indexed.Add(signature, variants = []);
                    variants.Add(key);
                }
            }
        }

        return new DuplicateScan(findings, count, limited);

        void Add(DuplicateFinding finding)
        {
            count++;
            if (findings.Count < 100)
                findings.Add(finding);
        }
    }

    private static IEnumerable<string> Signatures(string text)
    {
        for (var index = 0; index < text.Length; index++)
            yield return text.Remove(index, 1);
    }

    private static bool IsOneEdit(string left, string right)
    {
        if (left.Length < right.Length)
            (left, right) = (right, left);
        if (left.Length - right.Length > 1)
            return false;
        var index = 0;
        while (index < right.Length && left[index] == right[index])
            index++;
        if (left.Length != right.Length)
            return left.AsSpan(index + 1).SequenceEqual(right.AsSpan(index));
        if (index == right.Length)
            return false;
        return left.AsSpan(index + 1).SequenceEqual(right.AsSpan(index + 1)) ||
            (index + 1 < right.Length && left[index] == right[index + 1] && right[index] == left[index + 1] &&
                left.AsSpan(index + 2).SequenceEqual(right.AsSpan(index + 2)));
    }

    private sealed class Group(string first)
    {
        public string First { get; } = first;
        public string Kind { get; private set; } = "Exact duplicate";
        public int Count { get; private set; }
        public List<string> Locations { get; } = [];

        public void Add(WorkbookTextCell cell)
        {
            Count++;
            if (Locations.Count < 8)
                Locations.Add(cell.Address.ToString());
            if (Kind == "Whitespace or Unicode normalized" || cell.Text == First)
                return;
            Kind = cell.Text.Equals(First, StringComparison.OrdinalIgnoreCase) ? "Case-insensitive duplicate" : "Whitespace or Unicode normalized";
        }
    }
}
