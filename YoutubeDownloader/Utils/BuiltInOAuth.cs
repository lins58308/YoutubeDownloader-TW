using System;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace YoutubeDownloader.Utils;

// The Google OAuth client the developer built into the exe (see GoogleOAuth.props, which is
// never committed). The build stores it AES-encrypted rather than as plain text, so it can't
// be read out of the exe with a simple strings scan. A desktop app has to be able to decrypt
// it, so this keeps casual readers out; it is not protection against a determined reverse
// engineer (Google treats installed-app client secrets as non-confidential for that reason).
internal static class BuiltInOAuth
{
    private static readonly (string? Id, string? Secret) Client = Load();

    public static string? ClientId => Client.Id;

    public static string? ClientSecret => Client.Secret;

    public static bool IsAvailable => !string.IsNullOrWhiteSpace(ClientId);

    private static (string?, string?) Load()
    {
        var blob = typeof(BuiltInOAuth)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "GoogleOAuth")
            ?.Value;

        if (string.IsNullOrWhiteSpace(blob))
            return (null, null);

        try
        {
            var parts = Decrypt(Convert.FromBase64String(blob)).Split('\n', 2);
            return (
                parts[0] is { Length: > 0 } id ? id : null,
                parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null
            );
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return (null, null);
        }
    }

    // Layout written by the ProtectOAuthClient build task in YoutubeDownloader.csproj:
    // salt(16) + iv(16) + AES-256-CBC(PKCS7), key = SHA-256(salt + pepper)
    private static string Decrypt(byte[] data)
    {
        var salt = data[..16];
        var iv = data[16..32];
        var pepper = Encoding.UTF8.GetBytes("YoutubeDownloader-TW|OAuth|2026|林上恩");
        var key = SHA256.HashData([.. salt, .. pepper]);

        using var aes = Aes.Create();
        aes.Key = key;
        return Encoding.UTF8.GetString(aes.DecryptCbc(data[32..], iv, PaddingMode.PKCS7));
    }
}
