using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SyncBridge.Host;

/// <summary>
/// Manages the host's self-signed ECDSA P-256 certificate, persisted encrypted
/// with Windows DPAPI (CurrentUser) and exposed via its SHA-256 DER fingerprint.
/// </summary>
public sealed class CertificateStore : IDisposable
{
    private const string CertFileName = "host-cert.pfx.dpapi";
    private readonly string _certPath;
    private readonly X509Certificate2 _certificate;

    public CertificateStore(string? directoryPath = null)
    {
        var dir = string.IsNullOrWhiteSpace(directoryPath)
            ? GetDefaultDataDirectory()
            : directoryPath;
        Directory.CreateDirectory(dir);
        _certPath = Path.Combine(dir, CertFileName);

        _certificate = LoadOrCreateCertificate(_certPath);
        FingerprintHex = ComputeSha256Hex(_certificate.RawData);
    }

    public X509Certificate2 Certificate => _certificate;

    /// <summary>
    /// Lowercase hex SHA-256 of the certificate DER encoding (64 chars).
    /// </summary>
    public string FingerprintHex { get; }

    public static string GetDefaultDataDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SyncBridge");

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(data, hash);
        return Convert.ToHexStringLower(hash);
    }

    private static X509Certificate2 LoadOrCreateCertificate(string certPath)
    {
        if (File.Exists(certPath))
        {
            try
            {
                var protectedBytes = File.ReadAllBytes(certPath);
                var pfxBytes = OperatingSystem.IsWindows()
                    ? ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser)
                    : protectedBytes;
                var loaded = X509CertificateLoader.LoadPkcs12(
                    pfxBytes,
                    password: null,
                    X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);

                if (loaded.NotAfter > DateTime.UtcNow.AddDays(30) && loaded.HasPrivateKey)
                {
                    return loaded;
                }

                loaded.Dispose();
            }
            catch
            {
                // Corrupt or unreadable under another user; regenerate below.
            }
        }

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var subject = $"CN=SyncBridge-{Environment.MachineName}";
        var request = new CertificateRequest(
            subject,
            ecdsa,
            HashAlgorithmName.SHA256);

        request.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                [new Oid("1.3.6.1.5.5.7.3.1")], // Server Authentication
                false));

        var now = DateTimeOffset.UtcNow;
        using var created = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
        var exportedPfx = created.Export(X509ContentType.Pkcs12);
        var encrypted = OperatingSystem.IsWindows()
            ? ProtectedData.Protect(exportedPfx, null, DataProtectionScope.CurrentUser)
            : exportedPfx;
        File.WriteAllBytes(certPath, encrypted);

        return X509CertificateLoader.LoadPkcs12(
            exportedPfx,
            password: null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public void Dispose()
    {
        _certificate.Dispose();
    }
}
