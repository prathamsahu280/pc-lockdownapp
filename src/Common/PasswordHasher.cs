using System.Security.Cryptography;

namespace DesignerLockdown.Common;

/// <summary>
/// PBKDF2 (SHA-256) salted password hashing for the login allowlist. No plaintext is ever
/// persisted; the Owner Panel creates a credential, the Login Gate verifies against it.
/// </summary>
public static class PasswordHasher
{
    public const int DefaultIterations = 210_000; // OWASP-ish for PBKDF2-HMAC-SHA256
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static EmailCredential CreateCredential(string email, string password, string displayName = "")
    {
        var (hash, salt, iters) = HashPassword(password);
        return new EmailCredential
        {
            Email = email.Trim().ToLowerInvariant(),
            Salt = salt,
            PasswordHash = hash,
            Iterations = iters,
            DisplayName = displayName,
        };
    }

    /// <summary>Hash an arbitrary password; returns base64 hash + salt and the iteration count.</summary>
    public static (string Hash, string Salt, int Iterations) HashPassword(string password)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, DefaultIterations, HashAlgorithmName.SHA256, HashBytes);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt), DefaultIterations);
    }

    /// <summary>Verify a password against a stored base64 hash + salt.</summary>
    public static bool VerifyPassword(string hashB64, string saltB64, int iterations, string password)
    {
        if (string.IsNullOrEmpty(hashB64) || string.IsNullOrEmpty(saltB64)) return false;
        byte[] salt = Convert.FromBase64String(saltB64);
        byte[] expected = Convert.FromBase64String(hashB64);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public static bool Verify(EmailCredential cred, string password)
    {
        if (string.IsNullOrEmpty(cred.PasswordHash) || string.IsNullOrEmpty(cred.Salt))
            return false;
        byte[] salt = Convert.FromBase64String(cred.Salt);
        byte[] expected = Convert.FromBase64String(cred.PasswordHash);
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, cred.Iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>Find a matching credential in the allowlist for the given email+password.</summary>
    public static EmailCredential? Match(IEnumerable<EmailCredential> allowlist, string email, string password)
    {
        string normalized = email.Trim().ToLowerInvariant();
        foreach (var c in allowlist)
        {
            if (!string.Equals(c.Email, normalized, StringComparison.OrdinalIgnoreCase))
                continue;
            if (Verify(c, password))
                return c;
        }
        return null;
    }
}
