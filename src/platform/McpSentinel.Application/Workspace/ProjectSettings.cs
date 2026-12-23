using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Application.Common;
using McpSentinel.Contracts.Workspace;

namespace McpSentinel.Application.Workspace;

/// <summary>The project's execution policies, stored in <c>Projects.Settings</c> (JSON) and pinned into each execution's manifest.</summary>
/// <param name="ServerInstructions">
/// Whether the AI model is told the MCP server's own instructions, as MCP hosts do: prepend (the default) | append | ignore.
/// </param>
public sealed record ProjectSettings(int RawCapturePercent, long? TokenBudgetPerExecution, decimal? CostBudgetPerExecution, string Currency,
    string ServerInstructions = ProjectSettings.DefaultServerInstructions)
{
    public const int DefaultRawCapturePercent = 10;
    public const string DefaultServerInstructions = "prepend";
    private static readonly string[] InstructionModes = ["ignore", "prepend", "append"];

    public static readonly ProjectSettings Default = new(DefaultRawCapturePercent, null, null, "USD");

    public static ProjectSettings Parse(string json)
    {
        var o = JsonNode.Parse(json) as JsonObject ?? [];
        var execution = o["execution"] as JsonObject ?? [];
        return new ProjectSettings(
            execution["rawCapturePercent"]?.GetValue<int>() ?? DefaultRawCapturePercent,
            execution["tokenBudget"]?.GetValue<long>(),
            execution["costBudget"]?.GetValue<decimal>(),
            execution["currency"]?.GetValue<string>() ?? "USD",
            execution["serverInstructions"]?.GetValue<string>() ?? DefaultServerInstructions);
    }

    /// <summary>The settings document with these values; other sections of <paramref name="current"/> are kept.</summary>
    public string Apply(string current)
    {
        var o = JsonNode.Parse(current) as JsonObject ?? [];
        o["execution"] = new JsonObject
        {
            ["rawCapturePercent"] = RawCapturePercent, ["tokenBudget"] = TokenBudgetPerExecution, ["costBudget"] = CostBudgetPerExecution, ["currency"] = Currency,
            ["serverInstructions"] = ServerInstructions,
        };
        return o.ToJsonString();
    }

    /// <summary>The new settings; a request without <c>ServerInstructions</c> (an older client) keeps the current choice.</summary>
    public static ProjectSettings From(ProjectSettingsDto dto, ProjectSettings? current = null)
    {
        var instructions = dto.ServerInstructions ?? current?.ServerInstructions ?? DefaultServerInstructions;
        if (!InstructionModes.Contains(instructions))
            throw new RequestValidationException("invalid-settings", "ServerInstructions is ignore, prepend or append.");
        if (dto.RawCapturePercent is < 0 or > 100) throw new RequestValidationException("invalid-settings", "RawCapturePercent is 0–100.");
        if (dto.TokenBudgetPerExecution is <= 0) throw new RequestValidationException("invalid-settings", "A token budget is positive (or null for none).");
        if (dto.CostBudgetPerExecution is <= 0) throw new RequestValidationException("invalid-settings", "A cost budget is positive (or null for none).");
        if (string.IsNullOrWhiteSpace(dto.Currency) || dto.Currency.Length != 3 || !dto.Currency.All(char.IsAsciiLetterUpper))
            throw new RequestValidationException("invalid-settings", "Currency is an ISO 4217 code such as USD, EUR or TRY.");
        return new ProjectSettings(dto.RawCapturePercent, dto.TokenBudgetPerExecution, dto.CostBudgetPerExecution, dto.Currency, instructions);
    }

    public ProjectSettingsDto ToDto() => new(RawCapturePercent, TokenBudgetPerExecution, CostBudgetPerExecution, Currency, ServerInstructions);
}
