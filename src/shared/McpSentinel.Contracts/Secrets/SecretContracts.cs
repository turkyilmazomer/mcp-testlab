namespace McpSentinel.Contracts.Secrets;

/// <summary>Write-only: the value is accepted here and never returned by any endpoint (SECURITY §6).</summary>
public sealed record PutSecretRequest(string Value, string? Description);

/// <summary>Metadata only. <paramref name="Version"/> increases with every rotation.</summary>
public sealed record SecretDto(string Name, string Scope, int Version, string? Description, DateTime CreatedUtc, DateTime? RotatedUtc);

public sealed record BindSecretRequest(string SecretName);
