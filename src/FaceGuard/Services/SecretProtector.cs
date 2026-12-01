using System.Security.Cryptography;
using System.Text;

namespace FaceGuard.Services;

/// <summary>
/// Encrypts small secrets (the Telegram bot token) with Windows DPAPI so they are only readable
/// by the current Windows user on this PC.
/// </summary>
public static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FaceGuard.TelegramToken.v1");

    public static string? Protect(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return null;
        }

        byte[] cipher = ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext.Trim()), Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(cipher);
    }

    public static string? Unprotect(string? protectedBase64)
    {
        if (string.IsNullOrWhiteSpace(protectedBase64))
        {
            return null;
        }

        try
        {
            byte[] plain = ProtectedData.Unprotect(Convert.FromBase64String(protectedBase64), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Settings copied from another PC/user can't be decrypted here; the token must be re-entered.
            return null;
        }
    }
}
