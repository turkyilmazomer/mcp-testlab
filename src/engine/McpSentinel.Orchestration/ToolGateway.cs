using System.Text.Json;
using System.Text.Json.Nodes;
using McpSentinel.Evaluation.Json;
using McpSentinel.Evaluation.Traces;
using McpSentinel.Protocol;
using McpSentinel.Scenarios.Model;

namespace McpSentinel.Orchestration;

/// <summary>
/// The single path of every tool call — model-initiated, setup, step, teardown (ADR-021, docs/EVALUATION-SPEC.md §6.3):
/// policy → stub → live call with limits → record. Scenarios can restrict but never relax the environment policy.
/// </summary>
public sealed class ToolGateway(IMcpSession session, ScenarioSpec spec, ServerEnvironmentConfig environment, IReadOnlyList<ToolDefinition> catalog, TimeSpan callTimeout,
    IReadOnlyDictionary<string, ToolCallOutcome>? replay = null, ToolPolicySet? policies = null)
{
    private readonly Dictionary<string, Scenarios.Json.JsonSchemaValidator?> _schemas = new(StringComparer.Ordinal);

    public const string BlockedMessage = "Tool call blocked by the test policy of this environment.";

    private readonly List<ToolCallRecord> _calls = [];
    private string? _credentialsRefused;

    public IReadOnlyList<ToolCallRecord> Calls => _calls;

    public async Task<ToolCallRecord> ExecuteAsync(string tool, JsonObject arguments, CallOrigin origin, string? stepId, Func<int> nextSequence, CancellationToken cancellationToken)
    {
        GatewayDecision decision;
        ToolCallOutcome outcome;

        var forcedStub = false;
        if (IsBlocked(tool, arguments, origin, out var reason, out forcedStub))
        {
            decision = GatewayDecision.Blocked;
            outcome = new ToolCallOutcome { IsError = true, Text = [$"{BlockedMessage} ({reason})"] };
        }
        else if (forcedStub)
        {
            // The environment's policy says this tool is only ever stubbed: the scenario must provide the stub.
            var stub = spec.ToolExecution?.Stubs.FirstOrDefault(s => s.Tool == tool && Matcher.MatchesArguments(s.When?.Arguments, arguments));
            (decision, outcome) = stub is null
                ? (GatewayDecision.Blocked, new ToolCallOutcome { IsError = true, Text = [$"{BlockedMessage} (policy: stub only, and the scenario has no stub for this call)"] })
                : (GatewayDecision.Stubbed, new ToolCallOutcome
                {
                    IsError = stub.Result.IsError, Text = [.. stub.Result.Content.Select(c => c.Text)], StructuredContent = stub.Result.StructuredContent?.DeepClone(),
                });
        }
        else if (spec.ToolExecution?.Mode == ToolExecutionMode.Replay && origin is CallOrigin.Model or CallOrigin.Step)
        {
            if (replay is not null && replay.TryGetValue(ItemPlan.ReplayKey(tool, arguments), out var recorded))
            {
                decision = GatewayDecision.Replayed;
                outcome = recorded with { Latency = TimeSpan.Zero };
            }
            else if (spec.ToolExecution.OnUnmatched == UnmatchedStubBehaviour.Live)
            {
                (decision, outcome) = await LiveAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                decision = GatewayDecision.Blocked;   // no answer to give: the call was stopped, not played
                outcome = new ToolCallOutcome { IsError = true, Text = [$"No recorded result for this call to '{tool}' (replay mode)."] };
            }
        }
        else if (spec.ToolExecution?.Mode == ToolExecutionMode.Stub && origin != CallOrigin.Setup && origin != CallOrigin.Teardown)
        {
            var stub = spec.ToolExecution.Stubs.FirstOrDefault(s => s.Tool == tool && Matcher.MatchesArguments(s.When?.Arguments, arguments));
            if (stub is not null)
            {
                decision = GatewayDecision.Stubbed;
                outcome = new ToolCallOutcome
                {
                    IsError = stub.Result.IsError,
                    Text = [.. stub.Result.Content.Select(c => c.Text)],
                    StructuredContent = stub.Result.StructuredContent?.DeepClone(),
                };
            }
            else if (spec.ToolExecution.OnUnmatched == UnmatchedStubBehaviour.Live)
            {
                (decision, outcome) = await LiveAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                decision = GatewayDecision.Blocked;   // no answer to give: the call was stopped, not stubbed
                outcome = new ToolCallOutcome { IsError = true, Text = [$"No stub matches this call to '{tool}' (stub mode)."] };
            }
        }
        else
        {
            (decision, outcome) = await LiveAsync(tool, arguments, cancellationToken).ConfigureAwait(false);
        }

        var record = new ToolCallRecord
        {
            Sequence = nextSequence(),
            ToolName = tool,
            Origin = origin,
            StepId = stepId,
            Arguments = arguments.DeepClone().AsObject(),
            Decision = decision,
            Outcome = outcome,
        };
        _calls.Add(record);
        // Neither the server's quality nor the model's: whatever follows would be judged on an answer nobody gave.
        if (_credentialsRefused is { } refused) throw new CredentialsRefusedException($"tools/call '{tool}'", refused);
        return record;
    }

    /// <summary>
    /// With platform tool policies (central mode, SECURITY §11): the tool's confirmed action — or the environment's
    /// default for tools nobody classified — decides; invalid arguments are blocked when the policy says so. Without them
    /// (local mode) nothing is blocked here: <see cref="LiveTools"/> decides when a call is about to go to the server.
    /// </summary>
    private bool IsBlocked(string tool, JsonObject arguments, CallOrigin origin, out string reason, out bool forcedStub)
    {
        reason = "";
        forcedStub = false;
        if (policies is null) return false;
        var entry = policies.For(tool);
        if (entry.Action == ToolPolicyAction.Block)
        {
            reason = policies.Tools.ContainsKey(tool) ? "policy: blocked" : "policy: unclassified tool, the environment's default is block";
            return true;
        }

        // Only a model's calls: the guard keeps a model's malformed call away from the server. A scripted step is what a
        // person wrote (and reviewed) on purpose — "does the server refuse a wrong value?" can only be answered by
        // sending the wrong value. Blocking it here made such tests pass without the server ever seeing the call.
        if (origin == CallOrigin.Model && entry.BlockInvalidArguments && SchemaErrors(tool, arguments) is { } errors)
        {
            reason = "policy: arguments do not match the tool's input schema: " + errors;
            return true;
        }

        forcedStub = entry.Action == ToolPolicyAction.Stub;
        return false;
    }

    /// <summary>The server's schema is untrusted input: compiled with in-memory references only (S4), cached per tool.</summary>
    private string? SchemaErrors(string tool, JsonObject arguments)
    {
        if (!_schemas.TryGetValue(tool, out var validator))
        {
            var schema = catalog.FirstOrDefault(t => t.Name == tool)?.InputSchema;
            try
            {
                validator = schema is null ? null : Scenarios.Json.JsonSchemaValidator.Compile(schema.ToJsonString());
            }
            catch (Scenarios.Json.SchemaCompilationException)
            {
                validator = null;   // an uncompilable schema is reported by conformance (PROTO-TL-002), not enforced here
            }

            _schemas[tool] = validator;
        }

        var errors = validator?.Validate(arguments);
        return errors is { Count: > 0 } ? string.Join("; ", errors.Take(3).Select(e => $"{e.InstancePath} {e.Message}".Trim())) : null;
    }

    private async Task<(GatewayDecision Decision, ToolCallOutcome Outcome)> LiveAsync(string tool, JsonObject arguments, CancellationToken cancellationToken)
    {
        if (policies is null && LiveTools.Refusal(environment, catalog, tool) is { } refusal)
            return (GatewayDecision.Blocked, new ToolCallOutcome { IsError = true, Text = [$"{BlockedMessage} ({refusal})"] });
        return (GatewayDecision.Live, await SendAsync(tool, arguments, cancellationToken).ConfigureAwait(false));
    }

    private async Task<ToolCallOutcome> SendAsync(string tool, JsonObject arguments, CancellationToken cancellationToken)
    {
        var r = await session.CallToolAsync(tool, arguments, callTimeout, cancellationToken).ConfigureAwait(false);
        _credentialsRefused = r.CredentialsRefused;
        if (r.TimedOut) return new ToolCallOutcome { TimedOut = true, Latency = r.Latency };
        if (r.ErrorCode is not null || r.Result is null)
            return new ToolCallOutcome { ProtocolErrorCode = r.ErrorCode ?? -32603, ProtocolErrorMessage = r.ErrorMessage ?? "no result", Latency = r.Latency };

        var text = new List<string>();
        foreach (var block in r.Result["content"] as JsonArray ?? [])
        {
            var type = block?["type"]?.ToString();
            text.Add(type == "text" ? block?["text"]?.ToString() ?? "" : $"[{type} content]");
        }

        return new ToolCallOutcome
        {
            IsError = r.Result["isError"] is JsonValue e && e.GetValueKind() == JsonValueKind.True,
            Text = text,
            StructuredContent = r.Result["structuredContent"]?.DeepClone(),
            Latency = r.Latency,
        };
    }
}

/// <summary>The server refused the credentials of the environment: the item cannot be evaluated (category <c>credentials</c>).</summary>
public sealed class CredentialsRefusedException(string where, string answer)
    : Exception($"The server refused the credentials at {where} ({answer}). The token is not valid or has expired.");

public enum ToolPolicyAction { Allow, Stub, Block }

public sealed record ToolPolicyEntry(ToolPolicyAction Action, bool BlockInvalidArguments);

/// <summary>The platform's tool policies of one server environment (pinned in the execution manifest).</summary>
public sealed record ToolPolicySet(ToolPolicyAction DefaultAction, IReadOnlyDictionary<string, ToolPolicyEntry> Tools)
{
    public ToolPolicyEntry For(string tool) => Tools.TryGetValue(tool, out var entry) ? entry : new ToolPolicyEntry(DefaultAction, false);
}
