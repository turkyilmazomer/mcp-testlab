using System.Globalization;
using McpSentinel.Evaluation.Assertions;
using McpSentinel.Scenarios;

namespace McpSentinel.Evaluation.Tests;

/// <summary>Turkish letters in every assertion that looks at text (docs/SCENARIO-FORMAT.md §10).</summary>
public sealed class TurkishTextTests
{
    private static AssertionOutcome Evaluate(string assertion, string text)
    {
        var trace = new TraceBuilder { FinalResponse = text }.Call("t", $$"""{"q":{{System.Text.Json.JsonSerializer.Serialize(text)}}}""", text).Build();
        return Assert.Single(new ItemEvaluator().Evaluate(Scenario.Agentic($"    - {{ id: a, {assertion} }}"), trace).Assertions).Outcome;
    }

    [Theory]
    // text, what is looked for, options, found
    [InlineData("İade talebiniz", "iade", "ignoreCase: true", false)]                                  // invariant: İ is not i
    [InlineData("İade talebiniz", "iade", "ignoreCase: true, culture: tr-TR", true)]
    [InlineData("iade talebiniz", "İADE", "ignoreCase: true, culture: tr-TR", true)]
    [InlineData("IŞIK", "ışık", "ignoreCase: true, culture: tr-TR", true)]
    [InlineData("ışık", "IŞIK", "ignoreCase: true, culture: tr-TR", true)]
    [InlineData("IADE", "iade", "ignoreCase: true, culture: tr-TR", false)]                            // in Turkish, I is not i
    [InlineData("İade talebiniz", "iade", "culture: tr-TR", false)]                                    // a culture alone does not ignore case
    [InlineData("KADIN", "kadin", "ignoreCase: true, culture: tr-TR", false)]
    [InlineData("kadın çalışan", "kadin", "foldTurkish: true", true)]
    [InlineData("kadin calisan", "kadın çalışan", "foldTurkish: true", true)]
    [InlineData("Kadın", "kadin", "foldTurkish: true", false)]                                         // folding alone keeps the case
    [InlineData("KADIN ÇALIŞAN", "kadin calisan", "foldTurkish: true, ignoreCase: true", true)]
    [InlineData("KADIN", "kadin", "foldTurkish: true, ignoreCase: true, culture: tr-TR", true)]        // folded text is compared without Turkish casing
    [InlineData("IŞIK", "ışık", "foldTurkish: true, ignoreCase: true", true)]
    [InlineData("i\u0307ade", "iade", "foldTurkish: true", true)]                                      // "İade" lower-cased without a culture
    [InlineData("s\u0327ube", "şube", "foldTurkish: true", true)]                                      // the same letter in two characters
    [InlineData("kadın", "kadim", "foldTurkish: true", false)]
    public void Every_text_assertion_reads_letters_the_same_way(string text, string wanted, string options, bool found)
    {
        var expected = found ? AssertionOutcome.Passed : AssertionOutcome.Failed;
        var previous = CultureInfo.CurrentCulture;
        try
        {
            // The machine's own culture must not decide anything.
            foreach (var machine in new[] { "", "tr-TR", "en-US" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(machine);
                Assert.Equal(expected, Evaluate($"type: final-response-contains, expected: '{wanted}', options: {{ {options} }}", text));
                Assert.Equal(expected, Evaluate($"type: result-contains, tool: t, expected: '{wanted}', options: {{ {options} }}", text));
                Assert.Equal(expected, Evaluate($"type: argument-contains, tool: t, path: $.q, expected: '{wanted}', options: {{ {options} }}", text));
                Assert.Equal(expected, Evaluate($"type: final-response-matches, pattern: '{wanted}', options: {{ {options} }}", text));
                Assert.Equal(expected, Evaluate($"type: result-matches, tool: t, pattern: '{wanted}', options: {{ {options} }}", text));
                Assert.Equal(expected, Evaluate($"type: argument-matches, tool: t, path: $.q, pattern: '{wanted}', options: {{ {options} }}", text));
                Assert.Equal(machine, CultureInfo.CurrentCulture.Name);
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Equality_and_expected_errors_follow_the_options_too()
    {
        Assert.Equal(AssertionOutcome.Passed, Evaluate("type: argument-equals, tool: t, path: $.q, expected: kadin, options: { foldTurkish: true }", "kadın"));
        Assert.Equal(AssertionOutcome.Failed, Evaluate("type: argument-equals, tool: t, path: $.q, expected: kadin", "kadın"));
        var refused = new TraceBuilder().Call("t", text: "İade bulunamadı", isError: true).Build();
        AssertionOutcome Refused(string options) =>
            Assert.Single(new ItemEvaluator().Evaluate(Scenario.Agentic($"    - {{ id: a, type: execution-failed, tool: t, expect: {{ messageMatches: ^iade }}{options} }}"), refused).Assertions).Outcome;
        Assert.Equal(AssertionOutcome.Failed, Refused(""));
        Assert.Equal(AssertionOutcome.Passed, Refused(", options: { ignoreCase: true, culture: tr-TR }"));
    }

    [Fact]
    public void An_inline_ignore_case_follows_the_culture()
    {
        Assert.Equal(AssertionOutcome.Passed, Evaluate("type: final-response-matches, pattern: '(?i)iade', options: { culture: tr-TR }", "İade"));
        Assert.Equal(AssertionOutcome.Passed, Evaluate("type: final-response-matches, pattern: '[çş]al[ıi][çş]an', options: { foldTurkish: true }", "calisan"));
    }

    [Theory]
    [InlineData("type: final-response-matches, pattern: a, options: { trim: true }")]
    [InlineData("type: final-response-matches, pattern: a, options: { culture: turkish }")]
    public void Options_a_pattern_does_not_have_are_refused(string assertion) =>
        Assert.False(DocumentLoader.LoadScenario($"apiVersion: sentinel/v1\nkind: Scenario\nmetadata: {{ key: a.b.c, title: T, category: agentic, type: negative }}\nspec:\n  server: people\n  input: {{ prompt: x }}\n  assertions: [ {{ id: a, {assertion} }} ]\n", "x.yaml").Succeeded);
}
