using System.Security.Cryptography;
using System.Text;

namespace Lab3;

// Task 4: private messages are encrypted with AES-256-GCM.
// key   = PBKDF2-HMAC-SHA256(passphrase, fixed salt, 200 000 iterations, 32 bytes)
// nonce = 12 random bytes, new for every message
// data  = ciphertext || 16-byte tag, AAD = "lanchat-mz pm"
public sealed class Crypto
{
    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("lanchat-mz salt v1");
    private static readonly byte[] Aad = Encoding.UTF8.GetBytes("lanchat-mz pm");
    private const int Iterations = 200_000;
    private const int TagSize = 16;

    private readonly byte[] _key;

    public Crypto(string passphrase)
    {
        _key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), Salt, Iterations,
                                         HashAlgorithmName.SHA256, 32);
    }

    public (string nonce, string data) Encrypt(string plain)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);   // 12 bytes
        byte[] pt = Encoding.UTF8.GetBytes(plain);
        byte[] ct = new byte[pt.Length];
        byte[] tag = new byte[TagSize];
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, pt, ct, tag, Aad);
        return (Convert.ToBase64String(nonce), Convert.ToBase64String(ct.Concat(tag).ToArray()));
    }

    // null = wrong key or the message was changed on the way (the tag does not match)
    public string? Decrypt(string nonceB64, string dataB64)
    {
        try
        {
            byte[] nonce = Convert.FromBase64String(nonceB64);
            byte[] data = Convert.FromBase64String(dataB64);
            if (nonce.Length != 12 || data.Length < TagSize) return null;
            byte[] ct = data[..^TagSize];
            byte[] tag = data[^TagSize..];
            byte[] pt = new byte[ct.Length];
            using var aes = new AesGcm(_key, TagSize);
            aes.Decrypt(nonce, ct, tag, pt, Aad);
            return Encoding.UTF8.GetString(pt);
        }
        catch (Exception e) when (e is FormatException or CryptographicException)
        {
            return null;
        }
    }
}
