using McpSentinel.Domain.Ops;
using McpSentinel.Domain.Registry;

namespace McpSentinel.Application.Secrets;

/// <summary>Who a secret is: ciphertext is bound to this identity, so it cannot be moved to another secret's row.</summary>
public readonly record struct SecretIdentity(SecretScope Scope, Guid? ProjectId, string Name);

/// <summary>
/// Encryption of secret values (built-in store: ASP.NET Core Data Protection with a certificate-protected key ring in SQL,
/// ADR-012). <c>KeyId</c> names the key that encrypted the value, so values under retired keys can be found.
/// </summary>
public interface ISecretProtector
{
    (byte[] Ciphertext, string KeyId) Protect(SecretIdentity identity, string value);

    /// <summary>Throws <see cref="System.Security.Cryptography.CryptographicException"/> when the ciphertext does not
    /// belong to this identity or its key is unavailable.</summary>
    string Unprotect(SecretIdentity identity, byte[] ciphertext);
}

public interface ISecretRepository
{
    Task<IReadOnlyList<Secret>> ListSecretsAsync(SecretScope scope, Guid? projectId, CancellationToken ct);

    Task<Secret?> FindSecretAsync(SecretScope scope, Guid? projectId, string name, CancellationToken ct);

    void AddSecret(Secret secret);

    void RemoveSecret(Secret secret);

    void AddBinding(SecretBinding binding);

    /// <summary>Active bindings that use the secret: server environments of the project (project secrets) or model
    /// providers (global secrets).</summary>
    Task<int> CountActiveBindingsAsync(SecretScope scope, Guid? projectId, string name, CancellationToken ct);

    Task<IReadOnlyList<SecretBinding>> ActiveBindingsAsync(SecretBindingTarget target, Guid targetId, CancellationToken ct);

    /// <summary>The project a server environment belongs to (its secrets are that project's).</summary>
    Task<Guid?> ProjectOfServerEnvironmentAsync(Guid serverEnvironmentId, CancellationToken ct);
}
