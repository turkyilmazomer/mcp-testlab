using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using McpSentinel.Contracts.Models;
using McpSentinel.Contracts.Secrets;
using McpSentinel.Contracts.Workspace;
using McpSentinel.Domain.Common;
using McpSentinel.Infrastructure.Tests;
using Microsoft.EntityFrameworkCore;
using static McpSentinel.Api.Tests.ApiTokenTests;

namespace McpSentinel.Api.Tests;

/// <summary>Providers, allowed models, versioned model configurations and agent profiles; data classification policy (SECURITY §7).</summary>
public sealed class ModelRegistryTests(SqlServerFixture sql) : ApiTestBase(sql)
{
    [Fact]
    public async Task Providers_carry_location_and_classification_limits()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("cloud", "anthropic", null, "ANTHROPIC_KEY", "external", "restricted"), Ct), 400, "classification");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("cloud", "anthropic", null, "sk-ant-literal-value!", "external", "internal"), Ct), 400, "invalid-secret-name");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("gateway", "openai-compatible", null, null, "on-prem", "internal"), Ct), 400, "base-url-required");
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("gateway", "openai-compatible", "https://key:secret@llm.internal/v1", null, "on-prem", "internal"), Ct), 400, "invalid-base-url");

        var created = await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("cloud", "anthropic", null, "ANTHROPIC_KEY", "external", "internal"), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var provider = (await created.Content.ReadFromJsonAsync<ProviderDto>(Ct))!;
        Assert.Equal(("anthropic", "external", "internal", "ANTHROPIC_KEY"), (provider.Type, provider.NetworkLocation, provider.MaxDataClassification, provider.CredentialSecretName));
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("cloud", "openai", null, null, "external", "public"), Ct), 409, "provider-exists");
    }

    [Fact]
    public async Task Projects_see_only_enabled_models_of_enabled_providers()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (cloud, onPrem) = await ProvidersAsync(admin);
        var nobody = Host.WithBearer(Idp.AccessToken(new IdpUser("nobody", "Nobody")));

        Assert.Equal(["claude-opus-5-5", "qwen3:8b"], (await nobody.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models", Ct))!.Select(m => m.ModelId));

        await admin.PutAsJsonAsync($"/api/v1/allowed-models/{onPrem.Id}", new UpdateAllowedModelRequest(false, null, new JsonObject { ["inputPerMTok"] = 0 }), Ct);
        await admin.PutAsJsonAsync("/api/v1/model-providers/cloud", new UpdateProviderRequest(null, "ANTHROPIC_KEY", "external", "internal", Enabled: false), Ct);
        Assert.Empty((await nobody.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models", Ct))!);
        Assert.NotEqual(cloud.Id, onPrem.Id);
    }

    [Fact]
    public async Task A_project_may_use_a_model_only_if_the_provider_may_receive_its_data()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (cloud, onPrem) = await ProvidersAsync(admin);
        var project = await Host.ProjectAsync("billing");
        await using (var db = Host.Db())
        {
            var p = await db.Projects.SingleAsync(x => x.Key == "billing", Ct);
            p.Classify(DataClassification.Restricted);
            await db.SaveChangesAsync(Ct);
        }

        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        await AssertProblemAsync(owner.PostAsJsonAsync("/api/v1/projects/billing/model-configurations",
            new CreateModelConfigurationRequest("claude", cloud.Id, null), Ct), 400, "classification-not-permitted");

        var created = await owner.PostAsJsonAsync("/api/v1/projects/billing/model-configurations",
            new CreateModelConfigurationRequest("local", onPrem.Id, new JsonObject { ["temperature"] = 0, ["seed"] = 7, ["reasoning"] = "off" }), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var configuration = (await created.Content.ReadFromJsonAsync<ModelConfigurationDto>(Ct))!;
        Assert.Equal(1, configuration.CurrentVersion);
        Assert.Equal(("on-prem-gw", "qwen3:8b", 7), (configuration.Versions[0].ProviderKey, configuration.Versions[0].ModelId, configuration.Versions[0].Parameters["seed"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Model_configurations_are_versioned_and_old_versions_stay_unchanged()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (cloud, onPrem) = await ProvidersAsync(admin);
        var project = await Host.ProjectAsync("stock");
        var (owner, ownerUser) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var path = "/api/v1/projects/stock/model-configurations";

        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateModelConfigurationRequest("m", onPrem.Id, new JsonObject { ["temperature"] = 5 }), Ct), 400, "invalid-parameters");
        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateModelConfigurationRequest("m", onPrem.Id, new JsonObject { ["topK"] = 5 }), Ct), 400, "invalid-parameters");
        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateModelConfigurationRequest("m", Guid.NewGuid(), null), Ct), 400, "model-not-allowed");

        var v1 = (await (await owner.PostAsJsonAsync(path, new CreateModelConfigurationRequest("default", onPrem.Id, new JsonObject { ["temperature"] = 0 }), Ct))
            .Content.ReadFromJsonAsync<ModelConfigurationDto>(Ct))!;
        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateModelConfigurationRequest("default", onPrem.Id, null), Ct), 409, "model-configuration-exists");

        var v2 = (await (await owner.PostAsJsonAsync(path + "/default/versions", new ModelConfigurationVersionRequest(cloud.Id, new JsonObject { ["temperature"] = 0.2 }), Ct))
            .Content.ReadFromJsonAsync<ModelConfigurationDto>(Ct))!;
        Assert.Equal(2, v2.CurrentVersion);
        Assert.Equal([1, 2], v2.Versions.Select(v => v.Version));
        Assert.Equal(Json(v1.Versions[0]), Json(v2.Versions[0]));   // version 1 is untouched (content, hash, author, time)
        Assert.NotEqual(v2.Versions[0].ContentHash, v2.Versions[1].ContentHash);
        Assert.Equal(ownerUser.Id, v2.Versions[1].CreatedByUserId);

        var read = await owner.GetFromJsonAsync<ModelConfigurationDto>(path + "/default", Ct);
        Assert.Equal(Json(v2), Json(read));

        // Disabling the provider stops new versions with its models; the stored versions remain.
        await admin.PutAsJsonAsync("/api/v1/model-providers/cloud", new UpdateProviderRequest(null, "ANTHROPIC_KEY", "external", "internal", Enabled: false), Ct);
        await AssertProblemAsync(owner.PostAsJsonAsync(path + "/default/versions", new ModelConfigurationVersionRequest(cloud.Id, null), Ct), 400, "provider-disabled");
        Assert.Equal(2, (await owner.GetFromJsonAsync<ModelConfigurationDto>(path + "/default", Ct))!.Versions.Count);
    }

    [Fact]
    public async Task Agent_profiles_use_the_sentinel_yaml_schema_and_are_versioned()
    {
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var path = "/api/v1/projects/stock/agent-profiles";
        var profile = new JsonObject { ["systemPrompt"] = "Sen bir stok asistanısın.", ["toolChoice"] = "auto", ["limits"] = new JsonObject { ["maxTurns"] = 8 } };

        var created = await owner.PostAsJsonAsync(path, new CreateAgentProfileRequest("assistant", profile), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var v1 = (await created.Content.ReadFromJsonAsync<AgentProfileDto>(Ct))!;
        Assert.Equal("Sen bir stok asistanısın.", v1.Versions[0].Profile["systemPrompt"]!.GetValue<string>());
        Assert.False(v1.Versions[0].Profile.ContainsKey("$v"));

        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateAgentProfileRequest("xyz", new JsonObject { ["toolChoice"] = "always" }), Ct), 400, "invalid-profile");
        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateAgentProfileRequest("xyz", new JsonObject { ["key"] = "x" }), Ct), 400, "invalid-profile");
        await AssertProblemAsync(owner.PostAsJsonAsync(path, new CreateAgentProfileRequest("xyz", new JsonObject { ["limits"] = new JsonObject { ["maxTurns"] = 500 } }), Ct), 400, "invalid-profile");

        var v2 = (await (await owner.PostAsJsonAsync(path + "/assistant/versions", new AgentProfileVersionRequest(new JsonObject { ["toolChoice"] = "required" }), Ct))
            .Content.ReadFromJsonAsync<AgentProfileDto>(Ct))!;
        Assert.Equal(2, v2.CurrentVersion);
        Assert.Equal(Json(v1.Versions[0]), Json(v2.Versions[0]));

        var developer = (await Host.CallerWithRoleAsync("dev", "developer", project)).Client;
        Assert.Equal(2, (await developer.GetFromJsonAsync<AgentProfileDto>(path + "/assistant", Ct))!.CurrentVersion);
        Assert.Equal(HttpStatusCode.Forbidden, (await developer.PostAsJsonAsync(path + "/assistant/versions", new AgentProfileVersionRequest(profile), Ct)).StatusCode);
    }

    [Fact]
    public async Task Disabled_models_stay_on_the_administrators_list_and_can_be_enabled_again()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (cloud, onPrem) = await ProvidersAsync(admin);
        var pricing = new JsonObject { ["inputPerMTok"] = 3 };
        await admin.PutAsJsonAsync($"/api/v1/allowed-models/{onPrem.Id}", new UpdateAllowedModelRequest(false, null, pricing), Ct);
        await admin.PutAsJsonAsync("/api/v1/model-providers/cloud", new UpdateProviderRequest(null, "ANTHROPIC_KEY", "external", "internal", Enabled: false), Ct);

        var all = (await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models/all", Ct))!;
        Assert.Equal([("cloud", "claude-opus-5-5", true), ("on-prem-gw", "qwen3:8b", false)], all.Select(m => (m.ProviderKey, m.ModelId, m.Enabled)));
        Assert.Empty((await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models", Ct))!);

        var enabled = await admin.PutAsJsonAsync($"/api/v1/allowed-models/{onPrem.Id}", new UpdateAllowedModelRequest(true, null, pricing), Ct);
        Assert.Equal(3, (await enabled.Content.ReadFromJsonAsync<AllowedModelDto>(Ct))!.Pricing["inputPerMTok"]!.GetValue<int>());
        Assert.Equal(["qwen3:8b"], (await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models", Ct))!.Select(m => m.ModelId));
        Assert.NotEqual(cloud.Id, onPrem.Id);
    }

    [Fact]
    public async Task A_deleted_model_is_gone_from_every_list_and_can_be_allowed_again()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        var (_, onPrem) = await ProvidersAsync(admin);
        var project = await Host.ProjectAsync("stock");
        var (owner, _) = await Host.CallerWithRoleAsync("owner", "project-owner", project);
        var path = "/api/v1/projects/stock/model-configurations";
        await owner.PostAsJsonAsync(path, new CreateModelConfigurationRequest("local", onPrem.Id, null), Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/allowed-models/{onPrem.Id}", Ct)).StatusCode);
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models/all", Ct))!, m => m.Id == onPrem.Id);
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models", Ct))!, m => m.Id == onPrem.Id);
        await AssertProblemAsync(admin.DeleteAsync($"/api/v1/allowed-models/{onPrem.Id}", Ct), 404, "model-not-found");
        await AssertProblemAsync(admin.PutAsJsonAsync($"/api/v1/allowed-models/{onPrem.Id}", new UpdateAllowedModelRequest(true, null, null), Ct), 404, "model-not-found");

        // What used it still says what it was; nothing new can use it.
        var local = (await owner.GetFromJsonAsync<ModelConfigurationDto>(path + "/local", Ct))!;
        Assert.Equal(("on-prem-gw", "qwen3:8b"), (local.Versions[0].ProviderKey, local.Versions[0].ModelId));
        await AssertProblemAsync(owner.PostAsJsonAsync(path + "/local/versions", new ModelConfigurationVersionRequest(onPrem.Id, null), Ct), 400, "model-not-allowed");

        var again = await admin.PostAsJsonAsync("/api/v1/model-providers/on-prem-gw/models", new AllowModelRequest("qwen3:8b", null, null), Ct);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.NotEqual(onPrem.Id, (await again.Content.ReadFromJsonAsync<AllowedModelDto>(Ct))!.Id);
    }

    [Fact]
    public async Task Deleting_a_provider_deletes_its_models_and_its_key_and_frees_its_name()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        Assert.Equal(HttpStatusCode.Created, (await admin.PutAsJsonAsync("/api/v1/secrets/LLM_GATEWAY", new PutSecretRequest("synthetic-key-value", null), Ct)).StatusCode);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("gateway", "openai-compatible", "https://llm.example.test/v1", "LLM_GATEWAY", "external", "internal"), Ct);
        await admin.PostAsync("/api/v1/model-providers/gateway/credential-binding", null, Ct);
        var model = (await (await admin.PostAsJsonAsync("/api/v1/model-providers/gateway/models", new AllowModelRequest("model-a", null, null), Ct))
            .Content.ReadFromJsonAsync<AllowedModelDto>(Ct))!;
        await admin.PostAsJsonAsync("/api/v1/model-providers/gateway/models", new AllowModelRequest("model-b", null, null), Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/model-providers/gateway", Ct)).StatusCode);
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<ProviderDto>>("/api/v1/model-providers", Ct))!, p => p.Key == "gateway");
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models/all", Ct))!, m => m.ProviderKey == "gateway");
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<SecretDto>>("/api/v1/secrets", Ct))!, s => s.Name == "LLM_GATEWAY");
        await AssertProblemAsync(admin.DeleteAsync("/api/v1/model-providers/gateway", Ct), 404, "provider-not-found");
        await AssertProblemAsync(admin.GetAsync("/api/v1/model-providers/gateway/credential-binding", Ct), 404, "provider-not-found");
        await AssertProblemAsync(admin.DeleteAsync($"/api/v1/allowed-models/{model.Id}", Ct), 404, "model-not-found");

        // The same name and model again: a new provider, nothing carried over.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/model-providers",
            new CreateProviderRequest("gateway", "openai-compatible", "https://llm.example.test/v1", null, "external", "internal"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/model-providers/gateway/models", new AllowModelRequest("model-a", null, null), Ct)).StatusCode);
        Assert.Equal(["model-a"], (await admin.GetFromJsonAsync<List<AllowedModelDto>>("/api/v1/allowed-models/all", Ct))!.Where(m => m.ProviderKey == "gateway").Select(m => m.ModelId));
        Assert.Empty((await admin.GetFromJsonAsync<List<SecretBindingDto>>("/api/v1/model-providers/gateway/credential-binding", Ct))!);
    }

    [Fact]
    public async Task A_key_another_provider_still_names_is_kept()
    {
        var (admin, _) = await Host.CallerWithRoleAsync("admin", "platform-admin");
        await admin.PutAsJsonAsync("/api/v1/secrets/SHARED_KEY", new PutSecretRequest("synthetic-key-value", null), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("first", "openai-compatible", "https://a.example.test/v1", "SHARED_KEY", "external", "internal"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("second", "openai-compatible", "https://b.example.test/v1", "SHARED_KEY", "external", "internal"), Ct);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/model-providers/first", Ct)).StatusCode);
        Assert.Contains((await admin.GetFromJsonAsync<List<SecretDto>>("/api/v1/secrets", Ct))!, s => s.Name == "SHARED_KEY");
    }

    private static string Json(object? value) => System.Text.Json.JsonSerializer.Serialize(value);

    private async Task<(AllowedModelDto Cloud, AllowedModelDto OnPrem)> ProvidersAsync(HttpClient admin)
    {
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("cloud", "anthropic", null, "ANTHROPIC_KEY", "external", "internal"), Ct);
        await admin.PostAsJsonAsync("/api/v1/model-providers", new CreateProviderRequest("on-prem-gw", "ollama", "http://ollama.internal:11434", null, "on-prem", "restricted"), Ct);
        var cloud = await (await admin.PostAsJsonAsync("/api/v1/model-providers/cloud/models", new AllowModelRequest("claude-opus-5-5", null, null), Ct))
            .Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        var onPrem = await (await admin.PostAsJsonAsync("/api/v1/model-providers/on-prem-gw/models", new AllowModelRequest("qwen3:8b", null, null), Ct))
            .Content.ReadFromJsonAsync<AllowedModelDto>(Ct);
        await AssertProblemAsync(admin.PostAsJsonAsync("/api/v1/model-providers/on-prem-gw/models", new AllowModelRequest("qwen3:8b", null, null), Ct), 409, "model-exists");
        return (cloud!, onPrem!);
    }
}
