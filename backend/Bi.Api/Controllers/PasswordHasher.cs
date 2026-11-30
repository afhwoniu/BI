namespace Bi.Api.Controllers;

/// <summary>
/// 密码哈希：PBKDF2 (SHA256, 100000 iterations)，带盐与版本前缀。
/// 旧格式（无盐 SHA256 Base64）在登录时自动升级。
/// </summary>
public static class PasswordHasher
{
    private const int Iterations = 100_000;
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const string Prefix = "P"; // PBKDF2 版本标记

    /// <summary>生成 PBKDF2 哈希（P|salt_b64|hash_b64）</summary>
    public static string Hash(string password)
    {
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(SaltSize);
        var hash = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, System.Security.Cryptography.HashAlgorithmName.SHA256, HashSize);
        return $"{Prefix}|{Convert.ToBase64String(salt)}|{Convert.ToBase64String(hash)}";
    }

    /// <summary>验证密码（自动兼容旧无盐 SHA256 格式）</summary>
    public static bool Verify(string password, string stored)
    {
        if (string.IsNullOrEmpty(stored)) return false;
        if (stored.StartsWith(Prefix + '|'))
            return VerifyPbkdf2(password, stored);
        // 旧格式（无盐 SHA256 Base64）兼容验证
        return VerifyLegacySha256(password, stored);
    }

    /// <summary>判断是否为旧格式（需要升级到 PBKDF2）</summary>
    public static bool NeedsRehash(string stored)
        => !string.IsNullOrEmpty(stored) && !stored.StartsWith(Prefix + '|');

    private static bool VerifyPbkdf2(string password, string stored)
    {
        var parts = stored.Split('|');
        if (parts.Length != 3) return false;
        var salt = Convert.FromBase64String(parts[1]);
        var expected = Convert.FromBase64String(parts[2]);
        var actual = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, System.Security.Cryptography.HashAlgorithmName.SHA256, expected.Length);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private static bool VerifyLegacySha256(string password, string stored)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(password));
        return Convert.ToBase64String(bytes) == stored;
    }
}
