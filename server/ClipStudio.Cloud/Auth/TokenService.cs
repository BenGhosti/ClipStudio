using System.Security.Cryptography;
using System.Text;

namespace ClipStudio.Cloud.Auth;

/// <summary>Random tokens, hashing and small at-rest encryption helper for share tokens.</summary>
public static class TokenService
{
    public static string RandomToken(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static byte[] Sha256(byte[] data) => SHA256.HashData(data);

    /// <summary>AES-GCM encrypt (nonce 12 bytes + tag 16 bytes + ciphertext), returned as base64.</summary>
    public static string EncryptSecret(string plaintext, byte[] key)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] plain = Encoding.UTF8.GetBytes(plaintext);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag);
        byte[] blob = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, blob, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, blob, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, blob, nonce.Length + tag.Length, cipher.Length);
        return Convert.ToBase64String(blob);
    }

    public static string? DecryptSecret(string? blob, byte[] key)
    {
        if (string.IsNullOrEmpty(blob)) return null;
        try
        {
            byte[] data = Convert.FromBase64String(blob);
            if (data.Length < 28) return null;
            byte[] nonce = data.AsSpan(0, 12).ToArray();
            byte[] tag = data.AsSpan(12, 16).ToArray();
            byte[] cipher = data.AsSpan(28).ToArray();
            byte[] plain = new byte[cipher.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
