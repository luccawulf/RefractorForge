using System.Security.Cryptography;

namespace RefractorForge.Viewer.Updater;

/// <summary>
/// Release signatures: ECDSA P-256 over SHA-256, the signature as base64 of the 64-byte r||s form. The private key
/// lives only on the release author's PC (<c>%USERPROFILE%\.refractorforge\update-signing-key.pem</c>); the editor
/// trusts exactly the public key below. That is the whole trust model: the update server and the connection to it are
/// not trusted at all - a hacked server or a tampered download is refused because it cannot produce a signature.
/// </summary>
public static class UpdateSigning
{
    /// <summary>The release author's public key (generated 2026-12-02). Replacing it means every installed editor
    /// stops accepting updates until it is reinstalled by hand - keep the private key backed up.</summary>
    public const string PublicKeyPem =
        "-----BEGIN PUBLIC KEY-----\n" +
        "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEDJd4e6bs3PwXEjJDrNgTYwUn46d1\n" +
        "bl9Ztc5Hy5taqV2bbNoHgmu/lQbPUK214N5erx2opljFefpVNFMB2ZaNxA==\n" +
        "-----END PUBLIC KEY-----\n";

    public static (string PrivatePem, string PublicPem) NewKeyPair()
    {
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (k.ExportPkcs8PrivateKeyPem(), k.ExportSubjectPublicKeyInfoPem());
    }

    public static string Sign(byte[] data, string privatePem)
    {
        using var k = ECDsa.Create();
        k.ImportFromPem(privatePem);
        return Convert.ToBase64String(k.SignData(data, HashAlgorithmName.SHA256));
    }

    /// <summary>True only for a well-formed signature by <paramref name="publicPem"/>'s key over exactly these bytes.
    /// Never throws: anything malformed is simply not a valid signature.</summary>
    public static bool Verify(byte[] data, string signatureB64, string publicPem)
    {
        try
        {
            using var k = ECDsa.Create();
            k.ImportFromPem(publicPem);
            return k.VerifyData(data, Convert.FromBase64String(signatureB64.Trim()), HashAlgorithmName.SHA256);
        }
        catch { return false; }
    }
}
