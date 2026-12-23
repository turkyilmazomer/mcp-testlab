using McpSentinel.Domain.Common;

namespace McpSentinel.Domain.Ops;

public sealed class SystemSetting
{
    private SystemSetting() { }

    public string Key { get; private set; } = "";
    public string Value { get; private set; } = """{"$v":1}""";

    public static SystemSetting Create(string key, string json) => new() { Key = Guard.Key(key, "Setting key"), Value = Guard.JsonDocument(json, "Setting value") };

    public void Replace(string json) => Value = Guard.JsonDocument(json, "Setting value");
}

public enum EgressPurpose { Mcp, Llm }

/// <summary>
/// An allowed egress destination for workers (SECURITY §8.2): a host pattern (<c>mcp.example.com</c>, <c>*.example.com</c>)
/// or a network (CIDR), with ports, for one purpose, globally or for one worker pool. A CIDR rule is the only way to reach a
/// denied range (e.g. a loopback fixture); plain http is refused unless the rule allows it (on-prem endpoints).
/// </summary>
public sealed class NetworkAllowRule : Entity
{
    private NetworkAllowRule() { }

    public Guid? WorkerPoolId { get; private set; }
    public EgressPurpose Purpose { get; private set; }
    public string? HostPattern { get; private set; }
    public string? Cidr { get; private set; }

    /// <summary>"*" or a sorted comma-separated list ("80,443").</summary>
    public string Ports { get; private set; } = "443";

    public bool AllowHttp { get; private set; }

    public static NetworkAllowRule Create(Guid? poolId, EgressPurpose purpose, string? hostPattern, string? cidr, string? ports, bool allowHttp)
    {
        if (string.IsNullOrWhiteSpace(hostPattern) == string.IsNullOrWhiteSpace(cidr))
            throw new DomainException("one-target", "A rule names either a host pattern or a CIDR.");
        return new NetworkAllowRule
        {
            WorkerPoolId = poolId, Purpose = purpose, AllowHttp = allowHttp,
            HostPattern = string.IsNullOrWhiteSpace(hostPattern) ? null : NormalizeHostPattern(hostPattern),
            Cidr = string.IsNullOrWhiteSpace(cidr) ? null : NormalizeCidr(cidr),
            Ports = NormalizePorts(ports ?? "443"),
        };
    }

    /// <summary>A host name or IP literal, or <c>*.</c> followed by a domain of at least two labels (no bare <c>*</c>).</summary>
    public static string NormalizeHostPattern(string pattern)
    {
        var p = pattern.Trim().ToLowerInvariant();
        var wildcard = p.StartsWith("*.", StringComparison.Ordinal);
        var host = wildcard ? p[2..] : p;
        var kind = Uri.CheckHostName(host);
        var valid = host.Length <= 253 && (wildcard ? kind == UriHostNameType.Dns && host.Contains('.', StringComparison.Ordinal) : kind != UriHostNameType.Unknown);
        if (!valid) throw new DomainException("invalid-host-pattern", $"'{pattern}' is not a host name, an IP address or '*.domain'.");
        return p;
    }

    /// <summary>A network in CIDR form with no host bits set; /0 is refused (it would open every denied range).</summary>
    public static string NormalizeCidr(string cidr)
    {
        var text = cidr.Trim();
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        // .NET masks host bits silently (10.1.2.3/16 → 10.1.0.0/16); a typo must not widen a rule, so it is refused.
        if (slash < 0 || !System.Net.IPNetwork.TryParse(text, out var network) || !network.BaseAddress.Equals(System.Net.IPAddress.Parse(text[..slash])))
            throw new DomainException("invalid-cidr", $"'{cidr}' is not a network in CIDR form (e.g. 10.20.0.0/16; host bits must be zero).");
        if (network.PrefixLength == 0) throw new DomainException("invalid-cidr", "A rule cannot allow every address (/0).");
        return network.ToString();
    }

    public static string NormalizePorts(string ports)
    {
        var p = ports.Trim();
        if (p == "*") return p;
        var list = new SortedSet<int>();
        foreach (var part in p.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
                throw new DomainException("invalid-ports", $"Ports are '*' or a comma-separated list of 1–65535 ('{ports}').");
            list.Add(port);
        }

        return Guard.Text(string.Join(',', list), "Ports", 100);
    }
}

public sealed class RetentionPolicy : Entity
{
    private RetentionPolicy() { }

    public Guid? ProjectId { get; private set; }
    public string DataClass { get; private set; } = "";
    public int RetainDays { get; private set; }

    public static RetentionPolicy Create(Guid? projectId, string dataClass, int retainDays)
    {
        if (retainDays < 1) throw new DomainException("invalid-retention", "Retention is at least one day.");
        return new RetentionPolicy { ProjectId = projectId, DataClass = Guard.Key(dataClass, "Data class"), RetainDays = retainDays };
    }
}

public enum SecretScope { Global, Project }

/// <summary>An application-encrypted secret (SECURITY §6). The ciphertext never leaves the store; read APIs never select it.</summary>
public sealed partial class Secret : Entity
{
    private Secret() { }

    public SecretScope Scope { get; private set; }
    public Guid? ProjectId { get; private set; }
    public string Name { get; private set; } = "";
    public byte[] Ciphertext { get; private set; } = [];
    public string KeyId { get; private set; } = "";
    public int Version { get; private set; }
    public string? Description { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime? RotatedUtc { get; private set; }

    public static Secret Create(SecretScope scope, Guid? projectId, string name, byte[] ciphertext, string keyId, string? description, DateTime nowUtc)
    {
        if ((scope == SecretScope.Project) != (projectId is not null)) throw new DomainException("scope-mismatch", "Project secrets name a project; global secrets do not.");
        return new Secret
        {
            Scope = scope, ProjectId = projectId, Name = ValidName(name), Ciphertext = ciphertext, KeyId = keyId,
            Version = 1, Description = Describe(description), CreatedUtc = Guard.Utc(nowUtc),
        };
    }

    /// <summary>Secret names are what <c>${secret:NAME}</c> references: letters, digits and '_', at most 128.</summary>
    public static string ValidName(string name) =>
        name is not null && NamePattern().IsMatch(name)
            ? name
            : throw new DomainException("invalid-secret-name", "Secret names use letters, digits and '_' (1–128), as in ${secret:NAME}.");

    public void Redescribe(string? description) => Description = Describe(description);

    private static string? Describe(string? description) =>
        string.IsNullOrWhiteSpace(description) ? null : Guard.Text(description, "Description", 500);

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_]{1,128}$")]
    private static partial System.Text.RegularExpressions.Regex NamePattern();

    public void Rotate(byte[] ciphertext, string keyId, DateTime nowUtc)
    {
        Ciphertext = ciphertext;
        KeyId = keyId;
        Version++;
        RotatedUtc = Guard.Utc(nowUtc);
    }
}
