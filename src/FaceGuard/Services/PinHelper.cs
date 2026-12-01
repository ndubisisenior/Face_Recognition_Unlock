using System.Security.Cryptography;
using System.Text;

namespace FaceGuard.Services;

/// <summary>
/// PBKDF2-SHA256 hashing and constant-time verification for the optional fallback PIN.
/// </summary>
public static class PinHelper
{
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int Iterations = 100_000;

    public static (string HashBase64, string SaltBase64) CreatePinHash(string pin)
    {
        if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4)
        {
            throw new ArgumentException("PIN must be at least 4 characters.", nameof(pin));
        }

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(pin),
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashSize);

        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    public static bool VerifyPin(string pin, string? hashBase64, string? saltBase64)
    {
        if (string.IsNullOrEmpty(pin) ||
            string.IsNullOrWhiteSpace(hashBase64) ||
            string.IsNullOrWhiteSpace(saltBase64))
        {
            return false;
        }

        try
        {
            byte[] expectedHash = Convert.FromBase64String(hashBase64);
            byte[] salt = Convert.FromBase64String(saltBase64);
            byte[] actualHash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(pin),
                salt,
                Iterations,
                HashAlgorithmName.SHA256,
                expectedHash.Length);

            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
