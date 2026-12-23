using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using McpSentinel.Scenarios.Json;

namespace McpSentinel.Scenarios.Tests;

public sealed class JsonSchemaValidatorTests
{
    [Fact]
    public void Reports_failing_locations()
    {
        using var v = JsonSchemaValidator.Compile("""{"type":"object","properties":{"qty":{"type":"integer","minimum":0}},"required":["qty"]}""");
        Assert.True(v.IsValid(JsonNode.Parse("""{"qty":3}""")));
        Assert.Contains(v.Validate(JsonNode.Parse("""{"qty":-1}""")), e => e.InstancePath == "/qty");
        Assert.NotEmpty(v.Validate(JsonNode.Parse("{}")));
    }

    [Fact]
    public async Task Network_references_are_never_fetched()
    {
        // MCP 2026-07-28: clients MUST NOT dereference network $refs. Count connections on a local listener.
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connections = 0;
        using var cts = new CancellationTokenSource();
        var accept = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    using var c = await listener.AcceptTcpClientAsync(cts.Token);
                    Interlocked.Increment(ref connections);
                }
            }
            catch (OperationCanceledException) { }
        }, TestContext.Current.CancellationToken);

        var schema = """{"type":"object","properties":{"x":{"$ref":"http://127.0.0.1:PORT/evil.json"}}}"""
            .Replace("PORT", port.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        try
        {
            using var v = JsonSchemaValidator.Compile(schema);
            _ = v.Validate(JsonNode.Parse("""{"x":1}"""));
        }
        catch (SchemaCompilationException)
        {
            // acceptable: unresolvable reference
        }

        await Task.Delay(300, TestContext.Current.CancellationToken);
        await cts.CancelAsync();
        listener.Stop();
        await accept;
        Assert.Equal(0, connections);
    }

    [Fact]
    public void Catastrophic_regex_patterns_do_not_hang()
    {
        using var v = JsonSchemaValidator.Compile("""{"type":"string","pattern":"^(a+)+$"}""");
        var sw = Stopwatch.StartNew();
        Assert.False(v.IsValid(JsonValue.Create(new string('a', 40) + "!")));
        Assert.True(sw.ElapsedMilliseconds < 2000, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void Schemas_with_the_same_id_do_not_collide()
    {
        // The Corvus facade caches by $id process-wide; two servers publishing different schemas under one $id must not interfere.
        using var a = JsonSchemaValidator.Compile("""{"$id":"https://example.invalid/s.json","type":"string"}""");
        using var b = JsonSchemaValidator.Compile("""{"$id":"https://example.invalid/s.json","type":"integer"}""");
        Assert.True(a.IsValid(JsonValue.Create("x")));
        Assert.True(b.IsValid(JsonValue.Create(5)));
        Assert.False(b.IsValid(JsonValue.Create("x")));
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{"sku":{"type":"string"}}}""", true)]
    [InlineData("""{"type":"objekt"}""", false)]
    [InlineData("""{"type":"object","properties":{"x":{"type":17}}}""", false)]
    [InlineData("""{"minLength":-1}""", false)]
    public void Schema_documents_are_checked_against_the_2020_12_meta_schema(string schema, bool valid) =>
        Assert.Equal(valid, JsonSchemaValidator.ValidateSchemaDocument(JsonNode.Parse(schema)).Count == 0);
}
