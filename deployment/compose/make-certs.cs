#:property PublishAot=false
// Development certificates for the Docker Compose stack (never for production: the enterprise PKI issues those).
// Run by setup.sh: dotnet run make-certs.cs -- <output dir>   Env: API_TLS_PASSWORD, KEYRING_PASSWORD.
// Creates a development CA, a TLS certificate for localhost and keycloak.localhost (PEM for Keycloak, PKCS#12 for the
// Api) and the Data Protection key ring certificate (PKCS#12).
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : ".local");
Directory.CreateDirectory(output);
var apiPassword = Environment.GetEnvironmentVariable("API_TLS_PASSWORD") ?? throw new InvalidOperationException("API_TLS_PASSWORD missing");
var keyRingPassword = Environment.GetEnvironmentVariable("KEYRING_PASSWORD") ?? throw new InvalidOperationException("KEYRING_PASSWORD missing");
var now = DateTimeOffset.UtcNow.AddMinutes(-5);

using var caKey = RSA.Create(3072);
var caRequest = new CertificateRequest("CN=MCP Sentinel Development CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
using var ca = caRequest.CreateSelfSigned(now, now.AddYears(2));
File.WriteAllText(Path.Combine(output, "ca.crt"), ca.ExportCertificatePem());

using var tlsKey = RSA.Create(2048);
var tlsRequest = new CertificateRequest("CN=localhost", tlsKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var san = new SubjectAlternativeNameBuilder();
foreach (var name in new[] { "localhost", "keycloak.localhost", "api" }) san.AddDnsName(name);
san.AddIpAddress(System.Net.IPAddress.Loopback);
tlsRequest.CertificateExtensions.Add(san.Build());
tlsRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
tlsRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
tlsRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
tlsRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
using var tlsPublic = tlsRequest.Create(ca, now, now.AddDays(397), RandomNumberGenerator.GetBytes(16));
using var tls = tlsPublic.CopyWithPrivateKey(tlsKey);
File.WriteAllText(Path.Combine(output, "tls.crt"), tls.ExportCertificatePem() + ca.ExportCertificatePem());
File.WriteAllText(Path.Combine(output, "tls.key"), tlsKey.ExportPkcs8PrivateKeyPem());
File.WriteAllBytes(Path.Combine(output, "api-tls.pfx"), tls.Export(X509ContentType.Pkcs12, apiPassword));

using var ringKey = RSA.Create(3072);
var ringRequest = new CertificateRequest("CN=MCP Sentinel key ring (development)", ringKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
ringRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment | X509KeyUsageFlags.DataEncipherment, true));
using var ring = ringRequest.CreateSelfSigned(now, now.AddYears(2));
File.WriteAllBytes(Path.Combine(output, "keyring.pfx"), ring.Export(X509ContentType.Pkcs12, keyRingPassword));

Console.WriteLine($"certificates written to {output}");
