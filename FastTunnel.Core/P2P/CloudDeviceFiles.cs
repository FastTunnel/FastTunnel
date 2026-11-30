using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FastTunnel.Core.P2P;

/// <summary>Stores the local private key used to prove an Agent's identity.</summary>
public static class CloudDeviceFiles
{
    public static X509Certificate2 OpenCertificate(string directory)
    {
        var path = Path.Combine(directory, "mesh-device.pfx");
        if (!File.Exists(path))
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=FastTunnel", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(10));
            var bytes = certificate.Export(X509ContentType.Pkcs12);
            try { WritePrivate(path, bytes, overwrite: false); }
            catch (IOException) when (File.Exists(path)) { }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, null,
            OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet);
    }

    public static void WritePrivate(string path, byte[] contents, bool overwrite = true)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var temporary = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        try
        {
            using (var writer = new FileStream(temporary, options))
                writer.Write(contents);
            File.Move(temporary, path, overwrite);
        }
        finally { File.Delete(temporary); }
    }
}
