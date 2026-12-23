using System.Globalization;
using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Scenarios.Tests;

public sealed class JsonCanonicalizerTests
{
    // RFC 8785 Appendix B: IEEE-754 bit patterns and their required ECMAScript serialization.
    [Theory]
    [InlineData("0000000000000000", "0")]
    [InlineData("8000000000000000", "0")]
    [InlineData("0000000000000001", "5e-324")]
    [InlineData("8000000000000001", "-5e-324")]
    [InlineData("7fefffffffffffff", "1.7976931348623157e+308")]
    [InlineData("ffefffffffffffff", "-1.7976931348623157e+308")]
    [InlineData("4340000000000000", "9007199254740992")]
    [InlineData("c340000000000000", "-9007199254740992")]
    [InlineData("4430000000000000", "295147905179352830000")]
    [InlineData("44b52d02c7e14af5", "9.999999999999997e+22")]
    [InlineData("44b52d02c7e14af6", "1e+23")]
    [InlineData("44b52d02c7e14af7", "1.0000000000000001e+23")]
    [InlineData("444b1ae4d6e2ef4e", "999999999999999700000")]
    [InlineData("444b1ae4d6e2ef4f", "999999999999999900000")]
    [InlineData("444b1ae4d6e2ef50", "1e+21")]
    [InlineData("3eb0c6f7a0b5ed8c", "9.999999999999997e-7")]
    [InlineData("3eb0c6f7a0b5ed8d", "0.000001")]
    [InlineData("41b3de4355555553", "333333333.3333332")]
    [InlineData("41b3de4355555554", "333333333.33333325")]
    [InlineData("41b3de4355555555", "333333333.3333333")]
    [InlineData("41b3de4355555556", "333333333.3333334")]
    [InlineData("41b3de4355555557", "333333333.33333343")]
    [InlineData("becbf647612f3696", "-0.0000033333333333333333")]
    [InlineData("43143ff3c1cb0959", "1424953923781206.2")]
    public void Numbers_follow_ecmascript_serialization(string ieeeHex, string expected)
    {
        var value = BitConverter.Int64BitsToDouble(long.Parse(ieeeHex, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        Assert.Equal(expected, JsonCanonicalizer.FormatNumber(value));
    }

    [Fact]
    public void Keys_are_sorted_by_utf16_code_units()
    {
        // Key set from RFC 8785 §3.2.3.
        var obj = new JsonObject
        {
            ["\u20ac"] = "Euro Sign",
            ["\r"] = "Carriage Return",
            ["\ufb33"] = "Hebrew Letter Dalet With Dagesh",
            ["1"] = "One",
            ["\ud83d\ude00"] = "Emoji: Grinning Face",
            ["\u0080"] = "Control",
            ["\u00f6"] = "Latin Small Letter O With Diaeresis",
        };
        var canonical = JsonCanonicalizer.Canonicalize(obj);
        var expectedOrder = new[] { "Carriage Return", "One", "Control", "Latin Small", "Euro Sign", "Emoji", "Hebrew" };
        var positions = expectedOrder.Select(s => canonical.IndexOf(s, StringComparison.Ordinal)).ToList();
        Assert.Equal(positions.OrderBy(p => p), positions);
    }

    [Fact]
    public void Strings_use_minimal_escaping()
    {
        var canonical = JsonCanonicalizer.Canonicalize(JsonValue.Create("€$\u000f\nA'B\"\\/İ"));
        Assert.Equal("\"€$\\u000f\\nA'B\\\"\\\\/İ\"", canonical);
    }

    [Fact]
    public void Whitespace_and_key_order_do_not_change_the_hash()
    {
        var a = JsonNode.Parse("""{ "b": [1, 2.0, {"y": true, "x": null}], "a": "text" }""");
        var b = JsonNode.Parse("""{"a":"text","b":[1,2,{"x":null,"y":true}]}""");
        Assert.Equal(JsonCanonicalizer.Hash(a), JsonCanonicalizer.Hash(b));
        Assert.StartsWith("sha256:", JsonCanonicalizer.Hash(a), StringComparison.Ordinal);
    }

    [Fact]
    public void Clr_backed_and_parsed_values_canonicalize_identically()
    {
        var fromClr = new JsonObject { ["n"] = 42L, ["d"] = 1.5, ["s"] = "x", ["b"] = true };
        var parsed = JsonNode.Parse("""{"n":42,"d":1.5,"s":"x","b":true}""");
        Assert.Equal(JsonCanonicalizer.Canonicalize(parsed), JsonCanonicalizer.Canonicalize(fromClr));
    }
}
