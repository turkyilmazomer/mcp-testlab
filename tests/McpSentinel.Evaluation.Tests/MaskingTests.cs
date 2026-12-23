using System.Text;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Masking;

namespace McpSentinel.Evaluation.Tests;

public sealed class MaskingTests
{
    private static readonly byte[] Key = new byte[32];

    [Fact]
    public void Values_under_sensitive_keys_are_masked_and_propagated_into_text()
    {
        var masker = new Masker(new MaskingPolicy(), Key);
        var args = JsonNode.Parse("""{"user":"jane","password":"Sup3rSecret!","clientSecret":482913,"nested":{"apiToken":"tok-12345"}}""");
        masker.Learn(args);

        var masked = masker.Mask(args)!.ToJsonString();
        Assert.DoesNotContain("Sup3rSecret!", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("482913", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("tok-12345", masked, StringComparison.Ordinal);
        Assert.Contains("\"user\":\"jane\"", masked, StringComparison.Ordinal);

        // An assertion message quoting the value elsewhere is masked too.
        var message = masker.MaskText("'$.password' = \"Sup3rSecret!\", expected \"other\"");
        Assert.DoesNotContain("Sup3rSecret!", message, StringComparison.Ordinal);
        Assert.Contains("[masked:key:password:", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Structure_under_a_sensitive_key_is_not_learned_as_a_secret()
    {
        // The JSON Schema of a "password" property (e.g. in a tools/list response) is structure, not a secret value.
        var masker = new Masker(new MaskingPolicy(), Key);
        masker.Learn(JsonNode.Parse("""{"properties":{"password":{"type":"string","description":"The account password"}}}"""));
        Assert.Equal(0, masker.MaskedValues);
        Assert.Equal("type string expected", masker.MaskText("type string expected"));
    }

    [Fact]
    public void Short_values_are_masked_in_place_but_not_hunted_elsewhere()
    {
        var masker = new Masker(new MaskingPolicy(), Key);
        masker.Learn(JsonNode.Parse("""{"token":"IST"}"""));
        Assert.Equal("Warehouse IST", masker.MaskText("Warehouse IST"));                       // would destroy unrelated text
        Assert.DoesNotContain("IST", masker.Mask(JsonNode.Parse("""{"token":"IST"}"""))!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Secret_values_are_masked_in_plain_base64_and_url_encoded_form()
    {
        const string Secret = "s3cr3t/value+x";
        var masker = new Masker(new MaskingPolicy { SecretValues = [Secret] }, Key);
        var text = $"plain {Secret} b64 {Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret))} url {Uri.EscapeDataString(Secret)}";
        var masked = masker.MaskText(text);
        Assert.DoesNotContain(Secret, masked, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(Secret)), masked, StringComparison.Ordinal);
        Assert.DoesNotContain(Uri.EscapeDataString(Secret), masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("email", "Contact jane.doe@example.com today", "jane.doe@example.com", true)]
    [InlineData("payment-card", "Card 4111 1111 1111 1111 on file", "4111 1111 1111 1111", true)]
    [InlineData("payment-card", "Order 1234 5678 9012 3456 shipped", "1234 5678 9012 3456", false)]   // fails Luhn → not a card
    [InlineData("tr-national-id", "ID 10000000146 verified", "10000000146", true)]                     // valid checksum
    [InlineData("tr-national-id", "Ref 12345678901 noted", "12345678901", false)]                      // invalid checksum
    public void Detectors_use_validators_to_avoid_false_positives(string detector, string text, string value, bool masked)
    {
        var masker = new Masker(new MaskingPolicy { Detectors = [MaskingPolicy.BuiltIn(detector)] }, Key);
        Assert.Equal(!masked, masker.MaskText(text).Contains(value, StringComparison.Ordinal));
    }

    [Fact]
    public void Equal_values_get_equal_placeholders_within_a_run_but_not_across_runs()
    {
        var a = new Masker(new MaskingPolicy { SecretValues = ["same-secret"] });
        var b = new Masker(new MaskingPolicy { SecretValues = ["same-secret"] });
        Assert.Equal(a.MaskText("x same-secret"), a.MaskText("x same-secret"));
        Assert.NotEqual(a.MaskText("x same-secret"), b.MaskText("x same-secret"));
    }

    [Fact]
    public void Json_embedded_in_text_is_masked_structurally()
    {
        var masker = new Masker(new MaskingPolicy(), Key);
        const string Message = """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"login","arguments":{"password":"hunter2hunter2"}}}""";
        masker.Learn(JsonValue.Create(Message));
        var masked = masker.MaskText(Message);
        Assert.DoesNotContain("hunter2hunter2", masked, StringComparison.Ordinal);
        Assert.Contains("\"name\":\"login\"", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_detector_names_are_rejected() => Assert.Throws<ArgumentException>(() => MaskingPolicy.BuiltIn("ssn-us"));

    /// <summary>Every detector a project can name, on text that has one: "phone" used a pattern its regex engine refuses, and ended the run.</summary>
    [Theory]
    [InlineData("email", "Yazın: deneme.kisi@example.com, sonra", "deneme.kisi@example.com")]
    [InlineData("phone", "Tel: +90 212 555 01 23, dahili 4", "+90 212 555 01 23")]
    [InlineData("phone", "0212-555-01-23", "0212-555-01-23")]
    [InlineData("tr-national-id", "No 10000000146.", "10000000146")]
    [InlineData("iban", "TR33 0006 1005 1978 6457 8413 26", "TR33 0006 1005 1978 6457 8413 26")]
    [InlineData("payment-card", "4111 1111 1111 1111", "4111 1111 1111 1111")]
    public void Every_built_in_detector_finds_its_kind_and_leaves_the_rest(string detector, string text, string personal)
    {
        var masker = new Masker(new MaskingPolicy { Detectors = [MaskingPolicy.BuiltIn(detector)] });
        var masked = masker.MaskText(text);
        Assert.DoesNotContain(personal, masked, StringComparison.Ordinal);
        Assert.Contains(text.Split(personal)[0], masked, StringComparison.Ordinal);
        Assert.Equal("2026-12-28 10:30, 2026-12-31, 14 kitap, ODA-0042", new Masker(new MaskingPolicy { Detectors = [MaskingPolicy.BuiltIn(detector)] }).MaskText("2026-12-28 10:30, 2026-12-31, 14 kitap, ODA-0042"));
    }
}
