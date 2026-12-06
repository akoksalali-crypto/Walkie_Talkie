using System.Security.Cryptography;
using System.Text;

namespace IPTalker.Services;

/// <summary>
/// Provides optional AES-GCM encryption and room-tag derivation from a shared RoomSecret.
/// </summary>
public sealed class AudioCrypto
{
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly object _sync = new();
    private byte[]? _key;
    private string _roomTag = "OPEN";

    public bool IsEnabled
    {
        get
        {
            lock (_sync)
            {
                return _key is not null;
            }
        }
    }

    public string RoomTag
    {
        get
        {
            lock (_sync)
            {
                return _roomTag;
            }
        }
    }

    public AudioCrypto(string? secret)
    {
        UpdateSecret(secret);
    }

    public void UpdateSecret(string? secret)
    {
        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(secret))
            {
                _key = null;
                _roomTag = "OPEN";
                return;
            }

            var material = Encoding.UTF8.GetBytes("IPTalker::" + secret.Trim());
            var hash = SHA256.HashData(material);
            _key = hash;

            var tagHash = SHA256.HashData(Encoding.UTF8.GetBytes("IPTalkerTag::" + secret.Trim()));
            _roomTag = Convert.ToHexString(tagHash, 0, 4);
        }
    }

    public byte[] Encrypt(ReadOnlySpan<byte> plaintext)
    {
        byte[]? key;
        lock (_sync)
        {
            key = _key;
        }

        if (key is null)
            return plaintext.ToArray();

        var output = new byte[NonceSize + TagSize + plaintext.Length];
        var nonce = output.AsSpan(0, NonceSize);
        var tag = output.AsSpan(NonceSize, TagSize);
        var ciphertext = output.AsSpan(NonceSize + TagSize, plaintext.Length);

        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag);
        return output;
    }

    public byte[]? Decrypt(ReadOnlySpan<byte> payload)
    {
        byte[]? key;
        lock (_sync)
        {
            key = _key;
        }

        if (key is null)
            return payload.ToArray();

        if (payload.Length < NonceSize + TagSize)
            return null;

        var nonce = payload.Slice(0, NonceSize);
        var tag = payload.Slice(NonceSize, TagSize);
        var ciphertext = payload.Slice(NonceSize + TagSize);
        var plaintext = new byte[ciphertext.Length];

        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, ciphertext, tag, plaintext);
            return plaintext;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
