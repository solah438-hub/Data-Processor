using System.Text.Json;
using DataProcessor.Cleaning;
using DataProcessor.Storage;
using DataProcessor.Workbooks;

namespace DataProcessor.Jobs;

public sealed record ProcessingProfile(string Name, string Targets, bool ExcludeHeader, bool IncludeHidden,
    CleaningOptions Options, string? DictionaryName, bool BuiltIn = false);

public sealed class ProcessingProfiles(LocalStore store)
{
    public static IReadOnlyList<ProcessingProfile> Presets { get; } =
    [
        new("Conservative", "", true, false, new CleaningOptions(), null, true),
        new("Standard", "", true, false, new CleaningOptions(Spelling: SpellingLanguage.EnglishUS,
            Thresholds: new MatchThresholds(0.76, 0.90, 0.05)), null, true),
        new("Aggressive", "", true, false, new CleaningOptions(NormalizePunctuation: true, PreserveLineBreaks: false,
            Spelling: SpellingLanguage.EnglishUS, Thresholds: new MatchThresholds(0.72, 0.88, 0.05)), null, true)
    ];

    public IReadOnlyList<ProcessingProfile> Read() => [.. Presets, .. store.ReadProfiles()
        .Select(row => JsonSerializer.Deserialize<ProcessingProfile>(row.Payload)
            ?? throw new InvalidDataException("A saved processing profile is unreadable."))];

    public void Save(ProcessingProfile profile)
    {
        var name = profile.Name.Trim();
        if (Presets.Any(preset => preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Choose a name different from the three built-in presets.");
        if (!string.IsNullOrWhiteSpace(profile.Targets))
            _ = WorkbookTargets.Parse(profile.Targets, profile.ExcludeHeader);
        _ = new CleaningEngine(profile.Options with { Spelling = SpellingLanguage.Disabled });
        store.SaveProfile(name, JsonSerializer.Serialize(profile with { Name = name, BuiltIn = false,
            Options = profile.Options with { CasingCulture = null } }));
    }

    public void Delete(string name) => store.DeleteProfile(name);
}
