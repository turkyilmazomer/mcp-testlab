using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Yaml;

namespace McpSentinel.Scenarios.Tests;

public sealed class SafeYamlLoaderTests
{
    [Fact]
    public void Alias_bomb_is_rejected_quickly()
    {
        // "Billion laughs": 9 levels × 9 aliases = 9^9 nodes if expanded.
        var sb = new StringBuilder("a0: &a0 [x, x, x, x, x, x, x, x, x]\n");
        for (var i = 1; i <= 9; i++)
            sb.Append(CultureInvariant($"a{i}: &a{i} [*a{i - 1}, *a{i - 1}, *a{i - 1}, *a{i - 1}, *a{i - 1}, *a{i - 1}, *a{i - 1}, *a{i - 1}, *a{i - 1}]\n"));

        var sw = Stopwatch.StartNew();
        var result = SafeYamlLoader.Load(sb.ToString());

        Assert.False(result.Succeeded);
        Assert.Contains(result.Issues, i => i.Code == "YAML-NODE-LIMIT");
        Assert.True(sw.ElapsedMilliseconds < 2000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Deep_nesting_is_cut_off_before_the_parser_gets_slow()
    {
        // Spike S4: 100,000 levels took 20.8 s in the plain parser.
        var yaml = new string('[', 100_000) + new string(']', 100_000);
        var sw = Stopwatch.StartNew();
        var result = SafeYamlLoader.Load(yaml);

        Assert.Contains(result.Issues, i => i.Code == "YAML-DEPTH-LIMIT");
        Assert.True(sw.ElapsedMilliseconds < 2000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Theory]
    [InlineData("x: !!python/object:os.system 'rm -rf /'")]
    [InlineData("x: !System.Diagnostics.Process {}")]
    [InlineData("x: !!str 42")]
    public void Explicit_tags_are_rejected(string yaml) =>
        Assert.Contains(SafeYamlLoader.Load(yaml).Issues, i => i.Code == "YAML-TAG");

    [Fact]
    public void Merge_keys_are_rejected() =>
        Assert.Contains(SafeYamlLoader.Load("base: &b {a: 1}\nother:\n  <<: *b\n  c: 2").Issues, i => i.Code == "YAML-MERGE-KEY");

    [Fact]
    public void Duplicate_keys_are_rejected_with_position()
    {
        var issue = Assert.Single(SafeYamlLoader.Load("a: 1\nb: 2\na: 3").Issues);
        Assert.Equal("YAML-DUPLICATE-KEY", issue.Code);
        Assert.Equal(3, issue.Line);
    }

    [Fact]
    public void Multiple_documents_are_rejected() =>
        Assert.Contains(SafeYamlLoader.Load("a: 1\n---\nb: 2").Issues, i => i.Code == "YAML-MULTIDOC");

    [Fact]
    public void Oversized_documents_are_rejected() =>
        Assert.Contains(SafeYamlLoader.Load(new string('x', 200), new YamlLimits { MaxBytes = 100 }).Issues, i => i.Code == "YAML-SIZE");

    [Fact]
    public void Scalars_follow_the_yaml_1_2_core_schema()
    {
        var doc = SafeYamlLoader.Load("""
            country: no
            answer: yes
            enabled: true
            quoted: "true"
            nothing: ~
            hex: 0x1F
            octal: 0o17
            big: 123456789012345678901234567890
            float: 1.5e3
            neg: -42
            text: İstanbul
            """).Document!.AsObject();

        Assert.Equal("no", doc["country"]!.GetValue<string>());   // YAML 1.1 would turn this into false
        Assert.Equal("yes", doc["answer"]!.GetValue<string>());
        Assert.True(doc["enabled"]!.GetValue<bool>());
        Assert.Equal("true", doc["quoted"]!.GetValue<string>());
        Assert.Null(doc["nothing"]);
        Assert.Equal(31, doc["hex"]!.GetValue<long>());
        Assert.Equal(15, doc["octal"]!.GetValue<long>());
        Assert.Equal("123456789012345678901234567890", doc["big"]!.ToJsonString()); // exact, no overflow
        Assert.Equal(1500d, doc["float"]!.GetValue<double>());
        Assert.Equal(-42, doc["neg"]!.GetValue<long>());
        Assert.Equal("İstanbul", doc["text"]!.GetValue<string>());
    }

    [Fact]
    public void Infinity_is_rejected_because_json_cannot_represent_it() =>
        Assert.Contains(SafeYamlLoader.Load("x: .inf").Issues, i => i.Code == "YAML-NUMBER");

    [Fact]
    public void Syntax_errors_report_a_position()
    {
        var issue = Assert.Single(SafeYamlLoader.Load("a: [1, 2\nb: 3").Issues);
        Assert.Equal("YAML-SYNTAX", issue.Code);
        Assert.NotNull(issue.Line);
    }

    [Fact]
    public void Aliases_are_expanded_as_independent_copies()
    {
        var doc = SafeYamlLoader.Load("a: &x {k: 1}\nb: *x").Document!.AsObject();
        doc["b"]!["k"] = 2;
        Assert.Equal(1, doc["a"]!["k"]!.GetValue<long>());
        Assert.IsType<JsonObject>(doc["b"]);
    }

    private static string CultureInvariant(FormattableString s) => FormattableString.Invariant(s);
}
