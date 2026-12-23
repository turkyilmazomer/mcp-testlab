using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using McpSentinel.Application.Secrets;
using McpSentinel.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;

namespace McpSentinel.Infrastructure.Security;

/// <summary>
/// Key ring settings (section <c>Sentinel:DataProtection</c>, DEPLOYMENT §4/§8). The certificate file is mounted read-only
/// and its password comes from the environment; neither is in the repository or an image.
/// </summary>
public sealed class KeyRingOptions
{
    public const string Section = "Sentinel:DataProtection";

    /// <summary>PKCS#12 file with the RSA certificate and private key that protect the key ring.</summary>
    public string? CertificatePath { get; set; }

    public string? CertificatePassword { get; set; }

    /// <summary>Certificates the key ring was protected with before a rotation; needed to read older keys.</summary>
    public List<PreviousCertificate> PreviousCertificates { get; set; } = [];

    /// <summary>Development only: keys stored unprotected in SQL. Refused in every other environment.</summary>
    public bool AllowUnprotectedKeys { get; set; }

    public sealed class PreviousCertificate
    {
        public string Path { get; set; } = "";
        public string? Password { get; set; }
    }
}

public static class KeyRing
{
    /// <summary>All Api instances must use the same name, or they cannot read each other's cookies and secrets.</summary>
    public const string ApplicationName = "mcp-sentinel";

    /// <summary>
    /// ASP.NET Core Data Protection with the key ring in <c>ops.DataProtectionKeys</c> (backed up with the database) and every
    /// key encrypted with the certificate (escrowed in the enterprise PKI). A database copy without the certificate reveals
    /// neither sessions nor secrets (ADR-012).
    /// </summary>
    public static IServiceCollection AddSentinelKeyRing(this IServiceCollection services, KeyRingOptions options, bool isDevelopment)
    {
        var builder = services.AddDataProtection().SetApplicationName(ApplicationName).PersistKeysToDbContext<SentinelDbContext>();
        if (!string.IsNullOrWhiteSpace(options.CertificatePath))
        {
            var current = Load(options.CertificatePath, options.CertificatePassword, requireValid: true);
            var previous = options.PreviousCertificates.Select(p => Load(p.Path, p.Password, requireValid: false));
            builder.ProtectKeysWithCertificate(current).UnprotectKeysWithAnyCertificate([current, .. previous]);
        }
        else if (!(options.AllowUnprotectedKeys && isDevelopment))
        {
            throw new InvalidOperationException(
                $"{KeyRingOptions.Section}:CertificatePath is required: the key ring protects sessions and stored secrets. " +
                $"({KeyRingOptions.Section}:AllowUnprotectedKeys is accepted only in the Development environment.)");
        }

        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        return services;
    }

    internal static X509Certificate2 Load(string path, string? password, bool requireValid)
    {
        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"The key ring certificate '{path}' cannot be loaded: {ex.Message}", ex);
        }

        if (!certificate.HasPrivateKey || certificate.GetRSAPrivateKey() is null)
            throw new InvalidOperationException($"The key ring certificate '{path}' needs an RSA private key.");
        if (requireValid && certificate.NotAfter.ToUniversalTime() < DateTime.UtcNow)
            throw new InvalidOperationException($"The key ring certificate '{path}' expired on {certificate.NotAfter:u}; rotate it and keep the old one as a previous certificate.");
        return certificate;
    }
}

/// <summary>
/// Secret values encrypted with Data Protection. The purpose chain includes the secret's scope, project and name, so a
/// ciphertext copied into another secret's row does not decrypt (authenticated encryption fails).
/// </summary>
internal sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private const uint MagicHeader = 0x09F0C9F0;   // Data Protection payload format: magic header, then the key id

    public (byte[] Ciphertext, string KeyId) Protect(SecretIdentity identity, string value)
    {
        var ciphertext = For(identity).Protect(Encoding.UTF8.GetBytes(value));
        if (ciphertext.Length < 20 || BinaryPrimitives.ReadUInt32BigEndian(ciphertext) != MagicHeader)
            throw new CryptographicException("Unexpected Data Protection payload format.");
        return (ciphertext, new Guid(ciphertext.AsSpan(4, 16)).ToString());
    }

    public string Unprotect(SecretIdentity identity, byte[] ciphertext) => Encoding.UTF8.GetString(For(identity).Unprotect(ciphertext));

    private IDataProtector For(SecretIdentity identity) =>
        provider.CreateProtector("McpSentinel.Secrets.v1", identity.Scope.ToString(), identity.ProjectId?.ToString("N") ?? "global", identity.Name);
}
