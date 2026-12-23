using System.Text.Json.Nodes;

namespace McpSentinel.Providers.Tests;

/// <summary>
/// Opt-in live contract tests (ARCHITECTURE §7.2): they detect provider API drift and check the adapter round trip —
/// request accepted, tool call parsed, provider state accepted back, usage reported. They do not judge model quality.
/// Each runs only when its variable is set:
/// SENTINEL_LIVE_OLLAMA=1 · SENTINEL_LIVE_OPENAI_KEY (+ _MODEL) · SENTINEL_LIVE_ANTHROPIC_KEY (+ _MODEL) · SENTINEL_LIVE_GEMINI_KEY (+ _MODEL).
/// </summary>
public sealed class LiveContractTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    private static readonly ToolSpec GetStock = new("get_stock", "Returns the stock level of an item (SKU) in a warehouse.", JsonNode.Parse(
        """{"type":"object","properties":{"sku":{"type":"string","description":"Item SKU, e.g. AB-1234"},"warehouse":{"type":"string","description":"Warehouse code, e.g. IST for Istanbul"}},"required":["sku","warehouse"]}""")!.AsObject());

    private const string Question = "How many units of item AB-1234 are in stock in the Istanbul warehouse (code IST)? Use the get_stock tool.";

    /// <summary>Two turns: tool call, then the result back with the provider's own turn state — the part most likely to break.</summary>
    private static async Task RoundTrip(IModelClient client, ModelParameters parameters)
    {
        var history = new List<ChatMessage> { ChatMessage.System("You are an inventory assistant."), ChatMessage.User(Question) };
        var first = await client.CompleteAsync(new ModelRequest { Messages = history, Tools = [GetStock], Parameters = parameters }, Ct);
        Assert.NotNull(first.InputTokens);
        Assert.SkipWhen(first.ToolCalls.Count == 0, $"The model answered without a tool call (model behaviour, not an adapter defect): {first.Text}");
        Assert.Equal("get_stock", first.ToolCalls[0].Name);

        history.Add(new ChatMessage { Role = ChatRole.Assistant, Text = first.Text, ToolCalls = first.ToolCalls, ProviderState = first.ProviderState });
        history.AddRange(first.ToolCalls.Select(c => new ChatMessage { Role = ChatRole.Tool, ToolCallId = c.Id, ToolName = c.Name, Text = """{"quantity":18}""" }));
        var second = await client.CompleteAsync(new ModelRequest { Messages = history, Tools = [GetStock], Parameters = parameters }, Ct);
        Assert.False(string.IsNullOrEmpty(second.Text) && second.ToolCalls.Count == 0, "the second turn returned nothing");
    }

    [Fact]
    public async Task Ollama_native_round_trip_and_identity()
    {
        Assert.SkipUnless(Env("SENTINEL_LIVE_OLLAMA") == "1", "Set SENTINEL_LIVE_OLLAMA=1 to run against http://127.0.0.1:11434.");
        var client = new OllamaClient(new ProviderEndpoint { BaseUrl = OllamaClient.DefaultBaseUrl, Model = Env("SENTINEL_LIVE_OLLAMA_MODEL") ?? "qwen3:8b" });
        await RoundTrip(client, new ModelParameters { Temperature = 0, Seed = 42, Reasoning = "on" });
        var id = await client.ResolveIdentityAsync(Ct);
        Assert.NotNull(id.Digest);
    }

    [Fact]
    public async Task OpenAi_responses_round_trip()
    {
        Assert.SkipUnless(Env("SENTINEL_LIVE_OPENAI_KEY") is not null, "Set SENTINEL_LIVE_OPENAI_KEY (and optionally SENTINEL_LIVE_OPENAI_MODEL).");
        var client = new OpenAiClient(new ProviderEndpoint { BaseUrl = OpenAiClient.DefaultBaseUrl, Model = Env("SENTINEL_LIVE_OPENAI_MODEL") ?? "gpt-6.3-astra", ApiKey = Env("SENTINEL_LIVE_OPENAI_KEY") });
        await RoundTrip(client, new ModelParameters { MaxTokens = 2000 });
    }

    [Fact]
    public async Task Anthropic_messages_round_trip_with_thinking()
    {
        Assert.SkipUnless(Env("SENTINEL_LIVE_ANTHROPIC_KEY") is not null, "Set SENTINEL_LIVE_ANTHROPIC_KEY (and optionally SENTINEL_LIVE_ANTHROPIC_MODEL).");
        var client = new AnthropicClient(new ProviderEndpoint { BaseUrl = AnthropicClient.DefaultBaseUrl, Model = Env("SENTINEL_LIVE_ANTHROPIC_MODEL") ?? "claude-opus-5-5", ApiKey = Env("SENTINEL_LIVE_ANTHROPIC_KEY") });
        await RoundTrip(client, new ModelParameters { MaxTokens = 4000, Temperature = 0 });   // temperature must be left out (API 2026-10-21)
    }

    [Fact]
    public async Task Gemini_generate_content_round_trip_with_signatures()
    {
        Assert.SkipUnless(Env("SENTINEL_LIVE_GEMINI_KEY") is not null, "Set SENTINEL_LIVE_GEMINI_KEY and SENTINEL_LIVE_GEMINI_MODEL.");
        var model = Env("SENTINEL_LIVE_GEMINI_MODEL");
        Assert.SkipWhen(model is null, "Set SENTINEL_LIVE_GEMINI_MODEL (model ids in the docs could not be verified here).");
        var client = new GeminiClient(new ProviderEndpoint { BaseUrl = GeminiClient.DefaultBaseUrl, Model = model!, ApiKey = Env("SENTINEL_LIVE_GEMINI_KEY") });
        await RoundTrip(client, new ModelParameters { Temperature = 0, MaxTokens = 2000 });
    }
}
