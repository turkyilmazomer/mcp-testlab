namespace McpSentinel.Scenarios.Tests;

public sealed class ProjectLoaderTests
{
    private const string Project = """
        apiVersion: sentinel/v1
        kind: Project
        metadata: { project: inventory-sample }
        servers:
          - key: inventory
            environments:
              local:
                transport: stdio
                command: dotnet
                args: [server.dll, --stdio]
                env: { INVENTORY_TOKEN: "${secret:INVENTORY_TOKEN}", LOG_LEVEL: debug }
              test:
                transport: streamable-http
                url: https://inventory.test.example.internal/mcp
                auth: { type: bearer, token: "${secret:INVENTORY_TEST_TOKEN}" }
        models:
          - key: local-qwen
            provider: openai-compatible
            endpoint: http://127.0.0.1:11434/v1
            model: qwen3:8b
            parameters: { temperature: 0, seed: 42, reasoning: off }
        agentProfiles:
          - key: default
            systemPrompt: You are a helpful assistant with tools.
        defaults: { environment: local, models: [local-qwen], agentProfile: default }
        """;

    [Fact]
    public void Valid_project_loads()
    {
        var result = DocumentLoader.LoadProject(Project, "/tmp/sentinel.yaml");
        Assert.True(result.Succeeded, string.Join("\n", result.Issues));
        var p = result.Value!.Document;
        Assert.Equal("stdio", p.Servers[0].Environments["local"].Transport);
        Assert.Equal("off", p.Models[0].Parameters.Reasoning);
        Assert.Equal("INVENTORY_TOKEN", SecretReference.NameOf(p.Servers[0].Environments["local"].Env["INVENTORY_TOKEN"]));
    }

    [Fact]
    public void Literal_credentials_in_sensitive_env_vars_are_rejected()
    {
        var result = DocumentLoader.LoadProject(Project.Replace("\"${secret:INVENTORY_TOKEN}\"", "abc123", StringComparison.Ordinal), "sentinel.yaml");
        Assert.Contains(result.Errors, i => i.Code == "PRJ003");
    }

    [Theory]
    [InlineData("{ X-Test-User: U1002 }", null)]
    [InlineData("{ user_token: '${secret:USER_TOKEN}', X-Test-User: U1002 }", null)]
    [InlineData("{ authorization: '${secret:X}' }", "PRJ005")]             // auth: bearer sets it, whatever the case
    [InlineData("{ X-A: a, x-a: b }", "PRJ005")]
    [InlineData("{ mcp-session-id: abc }", "PRJ006")]
    [InlineData("{ Content-Type: text/plain }", "PRJ006")]
    [InlineData("{ X-Auth: 'Token ${secret:X}' }", "PRJ007")]
    [InlineData("{ user_token: abc }", "PRJ003")]
    [InlineData("{ X-Api-Key: abc }", "PRJ003")]
    [InlineData("{ Cookie: a=b }", "PRJ003")]
    [InlineData("{ X-A: '${secret:b73993825bdde13c791af70e147be552227a74229bdeadbeefcafe00}' }", "PRJ004")]
    [InlineData("{ 'X A': b }", "SCHEMA")]
    [InlineData("{ X-A: 1002 }", "SCHEMA")]                                 // a number needs quotes
    [InlineData("{ X-A: 'İzin' }", "SCHEMA")]
    public void Headers_are_checked_before_anything_is_sent(string headers, string? code)
    {
        var yaml = Project.Replace("token: \"${secret:INVENTORY_TEST_TOKEN}\" }", "token: \"${secret:INVENTORY_TEST_TOKEN}\" }\n        headers: " + headers, StringComparison.Ordinal);
        var result = DocumentLoader.LoadProject(yaml, "sentinel.yaml");
        Assert.True(result.Succeeded == code is null, string.Join("\n", result.Issues));
        if (code is not null) Assert.Contains(result.Errors, i => i.Code == code);
        Assert.DoesNotContain(result.Issues, i => i.Message.Contains("b73993825b", StringComparison.Ordinal));
    }

    [Fact]
    public void A_production_like_environment_cannot_allow_live_writes()
    {
        LoadResult<LoadedProject> Load(string more) => DocumentLoader.LoadProject(Project.Replace("token: \"${secret:INVENTORY_TEST_TOKEN}\" }", "token: \"${secret:INVENTORY_TEST_TOKEN}\" }\n        " + more, StringComparison.Ordinal), "sentinel.yaml");
        Assert.Equal(["adjust_stock"], Load("allowLiveTools: [adjust_stock]").Value!.Document.Servers[0].Environments["test"].AllowLiveTools);
        Assert.Equal("PRJ008", Assert.Single(Load("allowLiveTools: [adjust_stock]\n        isProductionLike: true").Errors).Code);
        Assert.True(Load("allowLiveTools: []\n        isProductionLike: true").Succeeded);
    }

    [Theory]
    [InlineData("{ T: { exec: { command: get-token, args: [--user, a], timeout: 10s } } }", null)]
    [InlineData("{ T: { exec: { args: [a] } } }", "SCHEMA")]
    [InlineData("{ T: { exec: { command: get-token, timeout: soon } } }", "SCHEMA")]
    [InlineData("{ T: a-literal-value }", "SCHEMA")]
    [InlineData("{ 'T-1': { exec: { command: get-token } } }", "SCHEMA")]
    [InlineData("{ T: { exec: { command: get-token, args: ['${secret:OTHER}'] } } }", "PRJ009")]
    public void Secrets_from_commands_are_checked(string secrets, string? code)
    {
        var result = DocumentLoader.LoadProject(Project + "\nsecrets: " + secrets + "\n", "sentinel.yaml");
        Assert.True(result.Succeeded == code is null, string.Join("\n", result.Issues));
        if (code is null) Assert.Equal(("get-token", "10s"), (result.Value!.Document.Secrets["T"].Exec.Command, result.Value.Document.Secrets["T"].Exec.Timeout));
        else Assert.Contains(result.Errors, i => i.Code == code);
    }

    [Theory]
    [InlineData("openai-compatible", true)]
    [InlineData("ollama", false)]
    public void Only_the_compatible_adapter_merges_the_system_prompt(string provider, bool accepted)
    {
        var result = DocumentLoader.LoadProject(Project.Replace("provider: openai-compatible", "provider: " + provider, StringComparison.Ordinal).Replace("reasoning: off }", "reasoning: off, mergeSystemIntoUser: true }", StringComparison.Ordinal), "sentinel.yaml");
        Assert.True(result.Succeeded == accepted, string.Join("\n", result.Issues));
    }

    [Fact]
    public void Literal_bearer_tokens_are_rejected_by_the_schema()
    {
        var result = DocumentLoader.LoadProject(Project.Replace("\"${secret:INVENTORY_TEST_TOKEN}\"", "eyJhbGciOi", StringComparison.Ordinal), "sentinel.yaml");
        Assert.Contains(result.Errors, i => i.Code == "SCHEMA");
    }

    [Theory]
    [InlineData("api_token", true)]            // found in real use: a server that takes its token in a header with an underscore
    [InlineData("X-Api-Key", true)]
    [InlineData("x.custom~name", true)]
    [InlineData("two words", false)]
    [InlineData("name:value", false)]
    [InlineData("Başlık", false)]
    public void A_header_sign_in_takes_every_name_http_allows(string header, bool valid)
    {
        var yaml = Project.Replace("auth: { type: bearer, token: \"${secret:INVENTORY_TEST_TOKEN}\" }",
            $"auth: {{ type: header, header: \"{header}\", value: \"${{secret:INVENTORY_TEST_TOKEN}}\" }}", StringComparison.Ordinal);
        var result = DocumentLoader.LoadProject(yaml, "sentinel.yaml");
        Assert.Equal(valid, result.Succeeded);
        if (valid) Assert.Equal(header, result.Value!.Document.Servers[0].Environments["test"].Auth!.Header);
    }

    [Theory]
    [InlineData("b73993825bdde13c791af70e147be552227a74229bdeadbeefcafe00", true)]    // a hexadecimal token
    [InlineData("sk9Zp3QwLm82XvTr5Ky1NbHd7GfJs4Ua0Ce", true)]                           // letters and digits, long and random
    [InlineData("INVENTORY_TEST_TOKEN", false)]
    [InlineData("AI_GATEWAY_TOKEN_FOR_THE_DEVELOPMENT_ENVIRONMENT_2026", false)]        // long, but words
    [InlineData("PRODUCTIONINVENTORYSERVICETOKEN2026", false)]
    public void A_secret_written_where_its_name_belongs_is_refused_without_repeating_it(string name, bool refused)
    {
        var yaml = Project.Replace("${secret:INVENTORY_TEST_TOKEN}", "${secret:" + name + "}", StringComparison.Ordinal)
                   + "\n";
        var result = DocumentLoader.LoadProject(yaml, "sentinel.yaml");
        Assert.Equal(refused, result.Errors.Any(i => i.Code == "PRJ004"));
        if (!refused) return;
        var issue = result.Errors.Single(i => i.Code == "PRJ004");
        Assert.Equal("/servers/0/environments/test/auth/token", issue.Path);
        Assert.DoesNotContain(name, issue.Message, StringComparison.Ordinal);      // it is a secret: not said again
        Assert.Contains("SENTINEL_SECRET_", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_model_key_and_an_environment_variable_are_checked_the_same_way()
    {
        const string Token = "b73993825bdde13c791af70e147be552227a74229bdeadbeefcafe00";
        var yaml = Project.Replace("model: qwen3:8b", "model: qwen3:8b\n    apiKey: ${secret:" + Token + "}", StringComparison.Ordinal)
            .Replace("\"${secret:INVENTORY_TOKEN}\"", "\"${secret:" + Token + "}\"", StringComparison.Ordinal);
        var result = DocumentLoader.LoadProject(yaml, "sentinel.yaml");
        Assert.Equal(["/models/0/apiKey", "/servers/0/environments/local/env/INVENTORY_TOKEN"], result.Errors.Where(i => i.Code == "PRJ004").Select(i => i.Path).Order());
    }

    [Fact]
    public void Defaults_must_resolve()
    {
        var result = DocumentLoader.LoadProject(Project.Replace("models: [local-qwen]", "models: [missing]", StringComparison.Ordinal), "sentinel.yaml");
        Assert.Contains(result.Errors, i => i.Code == "PRJ002");
    }

    [Fact]
    public void Stdio_servers_require_a_command()
    {
        var result = DocumentLoader.LoadProject(Project.Replace("        command: dotnet\n", "", StringComparison.Ordinal), "sentinel.yaml");
        Assert.Contains(result.Errors, i => i.Code == "SCHEMA");
    }

    [Fact]
    public void Http_servers_may_not_carry_process_settings()
    {
        var result = DocumentLoader.LoadProject(Project.Replace("        url: https://inventory.test.example.internal/mcp", "        url: https://inventory.test.example.internal/mcp\n        command: bash", StringComparison.Ordinal), "sentinel.yaml");
        Assert.Contains(result.Errors, i => i.Code == "SCHEMA");
    }
}
