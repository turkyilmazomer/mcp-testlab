using System.Diagnostics;
using System.Reflection;
using YamlDotNet.RepresentationModel;

namespace McpSentinel.Api.Tests;

/// <summary>
/// The Helm chart (deployment/helm/mcp-sentinel) rendered with its two examples (with an identity provider, and with
/// local accounts and worker keys instead): the security settings every pod
/// must have, secrets only by reference, worker isolation per pool, and every Sentinel setting it writes naming a real
/// option, so a renamed option cannot leave the chart silently stale. Needs helm on PATH; CI sets SENTINEL_REQUIRE_HELM.
/// </summary>
public sealed class HelmChartTests
{
    private static readonly string Chart = Path.Combine(RepoRoot(), "deployment", "helm", "mcp-sentinel");

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "Directory.Packages.props"))) dir = Path.GetDirectoryName(dir)!;
        return dir;
    }

    private const string Production = "production-values.yaml";
    private const string LocalAccounts = "local-accounts-values.yaml";

    [Theory]
    [InlineData(Production, "Deployment/sentinel-api,Deployment/sentinel-worker-general,Deployment/sentinel-worker-orders-zone,Job/sentinel-migrate-1")]
    [InlineData(LocalAccounts, "Deployment/sentinel-api,Deployment/sentinel-worker-general,Job/sentinel-migrate-1")]
    public void Every_pod_runs_non_root_on_a_read_only_file_system_without_a_service_account_token(string values, string expected)
    {
        var pods = Workloads(RenderWith(values)).ToList();
        Assert.Equal(expected.Split(','), pods.Select(p => p.Name).Order(StringComparer.Ordinal));
        foreach (var (name, spec) in pods)
        {
            Assert.True(Text(spec, "automountServiceAccountToken") == "false", name);
            Assert.True(Text(spec, "securityContext", "runAsNonRoot") == "true", name);
            Assert.True(Text(spec, "securityContext", "seccompProfile", "type") == "RuntimeDefault", name);
            foreach (var container in Seq(spec, "containers"))
            {
                Assert.True(Text(container, "securityContext", "allowPrivilegeEscalation") == "false", name);
                Assert.True(Text(container, "securityContext", "readOnlyRootFilesystem") == "true", name);
                Assert.Equal(["ALL"], Seq(container, "securityContext", "capabilities", "drop").Select(n => ((YamlScalarNode)n).Value));
                Assert.NotNull(Node(container, "resources", "limits", "memory"));
            }
        }
    }

    [Theory]
    [InlineData(Production)]
    [InlineData(LocalAccounts)]
    public void Secrets_are_only_referenced_never_written_into_the_manifests(string values)
    {
        var documents = RenderWith(values);
        Assert.DoesNotContain(documents, d => Text(d, "kind") == "Secret");
        foreach (var (name, spec) in Workloads(documents))
            foreach (var container in Seq(spec, "containers"))
                foreach (var env in Seq(container, "env"))
                {
                    var variable = Text(env, "name")!;
                    if (!System.Text.RegularExpressions.Regex.IsMatch(variable, "(Password|Secret|WorkerKey)$|Connection|RabbitMqUri|RabbitMq__Uri")) continue;
                    Assert.True(Node(env, "valueFrom", "secretKeyRef") is not null, $"{name}: {variable} must come from a Secret");
                    Assert.Null(Node(env, "value"));
                }

        // The migration Job hands the connection to the bundle by Kubernetes $(VAR) expansion, not in the manifest.
        var job = Workloads(documents).Single(w => w.Name.StartsWith("Job/", StringComparison.Ordinal));
        Assert.Equal(["--connection", "$(SENTINEL_MIGRATOR_CONNECTION)"], Seq(job.Spec, "containers").Single() is var c ? Seq(c, "args").Select(n => ((YamlScalarNode)n).Value) : []);
        var hook = documents.Single(d => Text(d, "kind") == "Job");
        Assert.Equal("pre-install,pre-upgrade", Text(hook, "metadata", "annotations", "helm.sh/hook"));
    }

    [Fact]
    public void Each_worker_pool_is_isolated_by_its_own_network_policy()
    {
        var policies = Render().Where(d => Text(d, "kind") == "NetworkPolicy").ToDictionary(d => Text(d, "metadata", "name")!);
        Assert.Equal(["sentinel-api", "sentinel-worker-general", "sentinel-worker-orders-zone"], policies.Keys.Order(StringComparer.Ordinal));

        var orders = policies["sentinel-worker-orders-zone"];
        Assert.Equal(["Ingress", "Egress"], Seq(orders, "spec", "policyTypes").Select(n => ((YamlScalarNode)n).Value));
        Assert.Empty(Seq(orders, "spec", "ingress"));
        Assert.Equal("orders-zone", Text(orders, "spec", "podSelector", "matchLabels", "mcp-sentinel/pool"));
        var cidrs = Seq(orders, "spec", "egress").SelectMany(rule => Seq(rule, "to")).Select(peer => Text(peer, "ipBlock", "cidr")).OfType<string>().ToList();
        Assert.Equal(["10.10.5.0/24", "10.20.1.10/32", "10.70.12.0/24", "10.60.0.0/16"], cidrs);   // broker, IdP, then this pool's targets
        Assert.DoesNotContain(policies.Values.SelectMany(p => Seq(p, "spec", "egress")).SelectMany(rule => Seq(rule, "to")),
            peer => Text(peer, "ipBlock", "cidr") == "0.0.0.0/0");
        Assert.DoesNotContain("10.70.12.0/24", Seq(policies["sentinel-worker-general"], "spec", "egress").SelectMany(rule => Seq(rule, "to"))
            .Select(peer => Text(peer, "ipBlock", "cidr")));   // one pool's targets are not another's

        // The worker refuses the platform's own networks as targets too (SECURITY §8.2), whatever a project's rules say.
        var worker = Env(Workloads(Render()).Single(w => w.Name == "Deployment/sentinel-worker-orders-zone").Spec);
        Assert.Equal(("orders-zone", "sentinel-worker-orders", "10.42.0.0/16"),
            (worker["Sentinel__Worker__Pool"], worker["Sentinel__Worker__ClientId"], worker["Sentinel__Worker__PlatformNetworks__0"]));
        var api = Env(Workloads(Render()).Single(w => w.Name == "Deployment/sentinel-api").Spec);
        Assert.Equal(("sentinel-worker-orders", "orders-zone"), (api["Sentinel__Workers__Clients__1__ClientId"], api["Sentinel__Workers__Clients__1__Pools__0"]));
    }

    [Theory]
    [InlineData(Production)]
    [InlineData(LocalAccounts)]
    public void Every_setting_the_chart_writes_names_a_real_option(string values)
    {
        var sections = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            ["Sentinel__Authentication"] = typeof(Auth.SentinelAuthOptions),
            ["Sentinel__Authentication__LocalAccounts"] = typeof(Application.Iam.LocalAccountOptions),
            ["Sentinel__DataProtection"] = typeof(Infrastructure.Security.KeyRingOptions),
            ["Sentinel__RabbitMq"] = typeof(Infrastructure.Dispatch.RabbitMqOptions),
            ["Sentinel__ReverseProxy"] = typeof(ReverseProxyOptions),
            ["Sentinel__Retention"] = typeof(Application.Executions.RetentionOptions),
            ["Sentinel__Workers"] = typeof(Application.Workers.WorkerProtocolOptions),
            ["Sentinel__Bootstrap"] = typeof(Application.Iam.BootstrapOptions),
            ["Sentinel__Worker"] = typeof(Worker.WorkerOptions),
        };
        var settings = Workloads(RenderWith(values)).SelectMany(w => Seq(w.Spec, "containers")).SelectMany(c => Seq(c, "env"))
            .Select(e => (Name: Text(e, "name")!, Value: Text(e, "value"))).Distinct().ToList();
        Assert.Contains("Sentinel__Retention__TraceDetailDays", settings.Select(s => s.Name));
        foreach (var (name, value) in settings.Where(s => s.Name.StartsWith("Sentinel__", StringComparison.Ordinal)))
        {
            var parts = name.Split("__");
            // The most specific section wins: Sentinel__Authentication__LocalAccounts binds its own options class.
            var depth = Enumerable.Range(2, parts.Length - 2).Reverse().FirstOrDefault(n => sections.ContainsKey(string.Join("__", parts[..n])));
            Assert.True(depth > 0, $"{name}: no options class for this section");
            var type = sections[string.Join("__", parts[..depth])];
            foreach (var part in parts[depth..])
            {
                if (int.TryParse(part, out _))
                {
                    type = type!.IsArray ? type.GetElementType() : type!.GetGenericArguments().Single();
                    continue;
                }

                var property = type!.GetProperty(part, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
                Assert.True(property is { CanWrite: true }, $"{name}: {type.Name} has no settable '{part}'");
                type = property!.PropertyType;
            }

            // The value must bind as the configuration binder would convert it: Helm renders large numbers as floats
            // (3.3554432e+07), which an Int64 option refuses at startup.
            if (value is null) continue;
            var target = Nullable.GetUnderlyingType(type!) ?? type!;
            var converted = Record.Exception(() => System.ComponentModel.TypeDescriptor.GetConverter(target).ConvertFromInvariantString(value));
            Assert.True(converted is null, $"{name}: '{value}' does not convert to {target.Name}");
        }
    }

    [Fact]
    public void After_a_key_ring_rotation_the_previous_certificate_is_mounted_so_older_keys_still_decrypt()
    {
        var api = Workloads(Render()).Single(w => w.Name == "Deployment/sentinel-api").Spec;
        Assert.Equal("/secrets/previous-0.pfx", Env(api)["Sentinel__DataProtection__PreviousCertificates__0__Path"]);
        var password = Seq(api, "containers").Single() is var c
            ? Seq(c, "env").Single(e => Text(e, "name") == "Sentinel__DataProtection__PreviousCertificates__0__Password") : null;
        Assert.Equal(("mcp-sentinel-api", "keyring-2025-password"), (Text(password!, "valueFrom", "secretKeyRef", "name"), Text(password!, "valueFrom", "secretKeyRef", "key")));
        var items = Seq(Seq(api, "volumes").Single(v => Text(v, "name") == "secrets"), "secret", "items").Select(i => (Text(i, "key"), Text(i, "path")));
        Assert.Contains(("keyring-2025.pfx", "previous-0.pfx"), items);
        Assert.DoesNotContain(Env(Workloads(Render("api.previousKeyringCertificates=null")).Single(w => w.Name == "Deployment/sentinel-api").Spec).Keys,
            k => k.Contains("PreviousCertificates", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_an_identity_provider_people_sign_in_with_local_accounts_and_workers_with_worker_keys()
    {
        var workloads = Workloads(RenderWith(LocalAccounts)).ToList();
        var apiSpec = workloads.Single(w => w.Name == "Deployment/sentinel-api").Spec;
        var api = Env(apiSpec);
        Assert.Equal("true", api["Sentinel__Authentication__LocalAccounts__Enabled"]);
        Assert.Equal("admin", api["Sentinel__Bootstrap__LocalAdminUserName"]);
        Assert.Equal(("mcp-sentinel-api", "local-admin-password"), SecretRef(apiSpec, "Sentinel__Bootstrap__LocalAdminPassword"));
        // Nothing of an identity provider: no issuer, no client secret the Secret would have to hold, no IdP worker clients.
        Assert.DoesNotContain(api.Keys, k => k.StartsWith("Sentinel__Authentication__", StringComparison.Ordinal) && !k.Contains("LocalAccounts", StringComparison.Ordinal));
        Assert.DoesNotContain(api.Keys, k => k.StartsWith("Sentinel__Workers__Clients", StringComparison.Ordinal) || k.StartsWith("Sentinel__Bootstrap__PlatformAdminSubject", StringComparison.Ordinal));

        var workerSpec = workloads.Single(w => w.Name == "Deployment/sentinel-worker-general").Spec;
        Assert.Equal(("mcp-sentinel-worker", "worker-key"), SecretRef(workerSpec, "Sentinel__Worker__WorkerKey"));
        Assert.DoesNotContain(Env(workerSpec).Keys, k => k is "Sentinel__Worker__Authority" or "Sentinel__Worker__ClientSecret" or "Sentinel__Worker__ClientId");

        // With an identity provider the default stays client credentials; a pool can still be switched to a worker key,
        // and local accounts can be enabled next to the IdP.
        var production = Workloads(Render()).ToList();
        Assert.Contains("Sentinel__Worker__ClientSecret", Env(production.Single(w => w.Name == "Deployment/sentinel-worker-general").Spec).Keys);
        var mixed = Workloads(Render("workers.pools[1].credentials=workerKey", "api.localAccounts.enabled=true")).ToList();
        Assert.Contains("Sentinel__Worker__WorkerKey", Env(mixed.Single(w => w.Name == "Deployment/sentinel-worker-orders-zone").Spec).Keys);
        Assert.Contains("Sentinel__Worker__ClientSecret", Env(mixed.Single(w => w.Name == "Deployment/sentinel-worker-general").Spec).Keys);
        var mixedApi = Env(mixed.Single(w => w.Name == "Deployment/sentinel-api").Spec);
        Assert.Equal(("true", "https://idp.internal.example/realms/sentinel"),
            (mixedApi["Sentinel__Authentication__LocalAccounts__Enabled"], mixedApi["Sentinel__Authentication__Authority"]));
        Assert.DoesNotContain("Sentinel__Bootstrap__LocalAdminUserName", mixedApi.Keys);   // no bootstrap user unless named
    }

    [Theory]
    [InlineData("api.authentication.authority=", "api.authentication.authority (an identity provider) or api.localAccounts.enabled is required")]
    [InlineData("workers.credentials=clientCredentials,api.authentication.authority=,api.localAccounts.enabled=true", "workers.authority or api.authentication.authority is required for clientCredentials")]
    [InlineData("workers.credentials=password", "credentials must be auto, clientCredentials or workerKey")]
    [InlineData("networkPolicy.brokerEgress=null", "networkPolicy.brokerEgress is required for workers")]
    [InlineData("workers.pools[0].name=Bad_Pool", "must be lower-case letters, digits and hyphens")]
    [InlineData("ingress.host=", "ingress.host is required")]
    public void Missing_or_invalid_values_stop_the_render(string set, string message)
    {
        var (code, output) = Helm("template", "sentinel", Chart, "-f", Path.Combine(Chart, "ci", "production-values.yaml"), "--set", set);
        Assert.NotEqual(0, code);
        Assert.Contains(message, output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_single_api_replica_gets_no_disruption_budget_that_would_block_node_drains()
    {
        Assert.Contains(Render(), d => Text(d, "kind") == "PodDisruptionBudget");
        Assert.DoesNotContain(Render("api.replicas=1"), d => Text(d, "kind") == "PodDisruptionBudget");
    }

    private static List<YamlMappingNode> Render(params string[] sets) => RenderWith(Production, sets);

    private static List<YamlMappingNode> RenderWith(string values, params string[] sets)
    {
        var args = new List<string> { "template", "sentinel", Chart, "-f", Path.Combine(Chart, "ci", values) };
        foreach (var set in sets) args.AddRange(["--set", set]);
        var (code, output) = Helm([.. args]);
        Assert.True(code == 0, output);
        var stream = new YamlStream();
        stream.Load(new StringReader(output));
        return stream.Documents.Select(d => d.RootNode).OfType<YamlMappingNode>().ToList();
    }

    private static IEnumerable<(string Name, YamlMappingNode Spec)> Workloads(IEnumerable<YamlMappingNode> documents) =>
        documents.Where(d => Text(d, "kind") is "Deployment" or "Job")
            .Select(d => ($"{Text(d, "kind")}/{Text(d, "metadata", "name")}", (YamlMappingNode)Node(d, "spec", "template", "spec")!));

    private static Dictionary<string, string?> Env(YamlMappingNode spec) =>
        Seq(spec, "containers").Single() is var c ? Seq(c, "env").ToDictionary(e => Text(e, "name")!, e => Text(e, "value")) : [];

    private static (string?, string?) SecretRef(YamlMappingNode spec, string variable)
    {
        var env = Seq(spec, "containers").Single() is var c ? Seq(c, "env").Single(e => Text(e, "name") == variable) : null;
        return (Text(env!, "valueFrom", "secretKeyRef", "name"), Text(env!, "valueFrom", "secretKeyRef", "key"));
    }

    private static YamlNode? Node(YamlNode node, params string[] path)
    {
        foreach (var key in path)
        {
            if (node is not YamlMappingNode map || !map.Children.TryGetValue(new YamlScalarNode(key), out var next)) return null;
            node = next;
        }

        return node;
    }

    private static string? Text(YamlNode node, params string[] path) => (Node(node, path) as YamlScalarNode)?.Value;

    private static IEnumerable<YamlNode> Seq(YamlNode node, params string[] path) => Node(node, path) as YamlSequenceNode ?? [];

    private static (int Code, string Output) Helm(params string[] args)
    {
        var helm = FindHelm();
        if (helm is null)
        {
            Assert.True(Environment.GetEnvironmentVariable("SENTINEL_REQUIRE_HELM") != "1", "SENTINEL_REQUIRE_HELM is set but helm is not on PATH");
            Assert.Skip("helm is not on PATH (CI sets SENTINEL_REQUIRE_HELM=1)");
        }

        var start = new ProcessStartInfo(helm) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout.Result + stderr);
    }

    private static string? FindHelm() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Select(dir => Path.Combine(dir, OperatingSystem.IsWindows() ? "helm.exe" : "helm")).FirstOrDefault(File.Exists);
}
