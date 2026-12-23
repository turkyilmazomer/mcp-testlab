using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace McpSentinel.Api.Tests;

/// <summary>Self-signed RSA certificates written as password-protected PKCS#12 files, as a deployment would mount them.</summary>
public static class TestCertificates
{
    private static readonly Lazy<(string Path, string Password)> Shared = new(() => Create("sentinel-test-keyring"));

    /// <summary>The certificate every test host uses unless a test chooses another.</summary>
    public static (string Path, string Password) Default => Shared.Value;

    public static (string Path, string Password) Create(string name, DateTimeOffset? notAfter = null)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), notAfter ?? DateTimeOffset.UtcNow.AddYears(1));
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        var path = Path.Combine(Path.GetTempPath(), $"sentinel-{name}-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pkcs12, password));
        return (path, password);
    }
}
