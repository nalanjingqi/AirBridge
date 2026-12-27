using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AirBridge.Services;

/// <summary>
/// Pure C# local Root CA + SAN server certificate generator for optional encrypted LAN HTTPS.
/// Zero external tools or OpenSSL dependencies.
/// </summary>
public sealed class CertificateService
{
    private readonly string _certDir;
    private readonly string _caPfxPath;
    private readonly string _caCerPath;
    private readonly string _serverPfxPath;
    private const string InternalPfxPassword = "airbridge-local-tls-v1";

    public string RootCaCerPath => _caCerPath;

    public CertificateService(string? customCertDir = null)
    {
        if (!string.IsNullOrWhiteSpace(customCertDir))
        {
            _certDir = customCertDir;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _certDir = Path.Combine(appData, "AirBridge", "certs");
        }

        _caPfxPath = Path.Combine(_certDir, "airbridge_root_ca.pfx");
        _caCerPath = Path.Combine(_certDir, "AirBridge_Root_CA.cer");
        _serverPfxPath = Path.Combine(_certDir, "airbridge_server.pfx");
    }

    public (X509Certificate2 ServerCertificate, byte[] RootCaDerBytes) EnsureServerCertificate(
        string mdnsHostName,
        IEnumerable<string> lanIpAddresses)
    {
        Directory.CreateDirectory(_certDir);
        string fullMdnsHost = $"{MdnsResponderService.SanitizeHostLabel(mdnsHostName)}.local";

        var desiredIps = lanIpAddresses
            .Select(s => IPAddress.TryParse(s, out var ip) ? ip : null)
            .Where(ip => ip != null)
            .Cast<IPAddress>()
            .Append(IPAddress.Loopback)
            .Distinct()
            .ToList();

        // 1. Load or create persistent 10-year Local Root CA (so iPhone only needs to trust it once!)
        X509Certificate2 caCert = LoadOrCreateRootCa();
        byte[] caDer = caCert.Export(X509ContentType.Cert);
        File.WriteAllBytes(_caCerPath, caDer);

        // 2. Always issue a clean 1-year SAN server certificate covering current LAN IPs + airbridge.local
        using RSA serverKey = RSA.Create(2048);
        var req = new CertificateRequest(
            $"CN={fullMdnsHost}, O=AirBridge LAN",
            serverKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, // Server Authentication
            critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName(fullMdnsHost);
        sanBuilder.AddDnsName("localhost");
        foreach (IPAddress ip in desiredIps)
        {
            sanBuilder.AddIpAddress(ip);
        }
        req.CertificateExtensions.Add(sanBuilder.Build());

        byte[] serial = new byte[12];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7F;

        DateTimeOffset notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        DateTimeOffset notAfter = DateTimeOffset.UtcNow.AddDays(365);

        using X509Certificate2 signedPublic = req.Create(caCert, notBefore, notAfter, serial);
        using X509Certificate2 serverWithKey = signedPublic.CopyWithPrivateKey(serverKey);
        byte[] serverPfxBytes = serverWithKey.Export(X509ContentType.Pfx, InternalPfxPassword);
        File.WriteAllBytes(_serverPfxPath, serverPfxBytes);

        // Reload via X509CertificateLoader so Windows SChannel / Kestrel can access the private key cleanly
        X509Certificate2 loadedForKestrel = X509CertificateLoader.LoadPkcs12(
            serverPfxBytes,
            InternalPfxPassword,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

        caCert.Dispose();
        return (loadedForKestrel, caDer);
    }

    public byte[]? GetRootCaDerBytes()
    {
        try
        {
            return File.Exists(_caCerPath) ? File.ReadAllBytes(_caCerPath) : null;
        }
        catch
        {
            return null;
        }
    }

    private X509Certificate2 LoadOrCreateRootCa()
    {
        if (File.Exists(_caPfxPath))
        {
            try
            {
                var existing = X509CertificateLoader.LoadPkcs12FromFile(
                    _caPfxPath,
                    InternalPfxPassword,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

                if (existing.NotAfter > DateTimeOffset.UtcNow.AddDays(30))
                {
                    return existing;
                }
                existing.Dispose();
            }
            catch
            {
                // Regenerate cleanly if corrupted
            }
        }

        using RSA caKey = RSA.Create(2048);
        var caReq = new CertificateRequest(
            "CN=AirBridge Local Root CA, O=AirBridge",
            caKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        caReq.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caReq.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature,
            critical: true));
        caReq.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caReq.PublicKey, false));

        using X509Certificate2 created = caReq.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(10));

        byte[] pfxBytes = created.Export(X509ContentType.Pfx, InternalPfxPassword);
        File.WriteAllBytes(_caPfxPath, pfxBytes);

        return X509CertificateLoader.LoadPkcs12(
            pfxBytes,
            InternalPfxPassword,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
    }
}
