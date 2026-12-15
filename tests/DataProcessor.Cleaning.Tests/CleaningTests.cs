using DataProcessor.Cleaning;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DataProcessor.Cleaning.Tests;

[TestClass]
public sealed class CleaningTests
{
    private static readonly CorrectionCollection Coffee = new("Food", ["Coffee"], []);

    [TestMethod]
    [DataRow("Cofee")]
    [DataRow("Cofffee")]
    [DataRow("Coffe")]
    [DataRow("CoFfee")]
    [DataRow("COFFEE")]
    [DataRow("Cofefe")]
    public void StrongDictionaryMatchesAreAutomatic(string original)
    {
        var result = new CleaningEngine(new CleaningOptions(), Coffee).Analyze(original);
        Assert.AreEqual(CleaningDecision.Automatic, result.Decision);
        Assert.AreEqual("Coffee", result.Cleaned);
        Assert.AreEqual(original, result.Original);
    }

    [TestMethod]
    [DataRow("Caffee")]
    [DataRow("Coffffee")]
    public void WeakerTypoRequiresReview(string original)
    {
        var result = new CleaningEngine(new CleaningOptions(), Coffee).Analyze(original);
        Assert.AreEqual(CleaningDecision.Review, result.Decision);
        Assert.AreEqual("Coffee", result.Suggestion);
        Assert.AreEqual(original, result.Cleaned);
    }

    [TestMethod]
    [DataRow("Tea")]
    [DataRow("Coffee")]
    [DataRow("  AB-222 ")]
    [DataRow("2025-11-03")]
    [DataRow(" \u200B=SUM(A:A)")]
    public void UnrelatedAndStructuredValuesStayUnchanged(string original)
    {
        var result = new CleaningEngine(new CleaningOptions(), Coffee).Analyze(original);
        Assert.AreEqual(CleaningDecision.Unchanged, result.Decision);
        Assert.AreEqual(original, result.Cleaned);
    }

    [TestMethod]
    public void UnicodeAndWhitespaceAreNormalizedWhileIntentionalLinesArePreserved()
    {
        var result = new CleaningEngine(new CleaningOptions()).Analyze("  Cafe\u0301\u00A0\tshop\u200B  \r\n  Open  ");
        Assert.AreEqual("Café shop\nOpen", result.Cleaned);
        Assert.AreEqual("a\u200Db", new CleaningEngine(new CleaningOptions()).Analyze("a\u200Db").Cleaned);
    }

    [TestMethod]
    [DataRow(LetterCase.Title, "Coffee Shop. Tea")]
    [DataRow(LetterCase.Sentence, "Coffee shop. Tea")]
    [DataRow(LetterCase.Upper, "COFFEE SHOP. TEA")]
    [DataRow(LetterCase.Lower, "coffee shop. tea")]
    public void AppliesSelectedCapitalization(LetterCase casing, string expected) =>
        Assert.AreEqual(expected, new CleaningEngine(new CleaningOptions(LetterCase: casing)).Analyze("CoFfee sHoP. tEa").Cleaned);

    [TestMethod]
    public void AmbiguityForcesReviewAndUnrelatedWordsRemainUntouched()
    {
        var engine = new CleaningEngine(new CleaningOptions(), new CorrectionCollection("People", ["Marina", "Maria"], []));
        var match = engine.Analyze("Marna");
        Assert.AreEqual(CleaningDecision.Review, match.Decision);
        StringAssert.Contains(match.Reason, "similar confidence");
        Assert.AreEqual(CleaningDecision.Unchanged, engine.Analyze("Eleanor").Decision);
    }

    [TestMethod]
    public void ReorderedTokensAreReviewOnlyAndExplicitRulesTakePriority()
    {
        var collection = new CorrectionCollection("Food", ["Coffee House"], [new("kofee", "House Coffee")]);
        var engine = new CleaningEngine(new CleaningOptions(), collection);
        Assert.AreEqual(CleaningDecision.Review, engine.Analyze("House Coffee").Decision);
        Assert.AreEqual("House Coffee", engine.Analyze("  KOfee ").Cleaned);
        Assert.ThrowsExactly<ArgumentException>(() => CleaningEngine.ValidateCollection(
            collection with { Replacements = [new("kofee", "Coffee"), new("KOFEE", "Tea")] }));
    }

    [TestMethod]
    public void ConfidenceAndAutoSettingsAreEnforced()
    {
        var highReview = new CleaningEngine(new CleaningOptions(Thresholds: new MatchThresholds(0.98, 1)), Coffee);
        Assert.AreEqual(CleaningDecision.Unchanged, highReview.Analyze("Cofee").Decision);
        var disabled = new CleaningEngine(new CleaningOptions(ApplyAutomatically: false), Coffee);
        Assert.AreEqual(CleaningDecision.Review, disabled.Analyze("CoFfee").Decision);
        Assert.AreEqual("  CoFfee ", disabled.Analyze("  CoFfee ").Cleaned);
        Assert.ThrowsExactly<ArgumentException>(() => new CleaningEngine(new CleaningOptions(Thresholds: new MatchThresholds(0.9, 0.8))));
    }

    [TestMethod]
    public void BundledSpellingSuggestsOfflineWithoutChangingKnownWords()
    {
        var engine = new CleaningEngine(new CleaningOptions(Spelling: SpellingLanguage.EnglishUS));
        Assert.AreEqual(CleaningDecision.Unchanged, engine.Analyze("coffee").Decision);
        var misspelled = engine.Analyze("recieve");
        Assert.AreEqual(CleaningDecision.Review, misspelled.Decision);
        Assert.AreEqual("receive", misspelled.Suggestion);
        Assert.AreEqual("the", engine.Analyze("teh").Suggestion);
        var british = new CleaningEngine(new CleaningOptions(Spelling: SpellingLanguage.EnglishUK));
        Assert.AreEqual(CleaningDecision.Unchanged, british.Analyze("colour").Decision);
    }
}
