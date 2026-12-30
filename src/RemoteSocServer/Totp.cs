using System.Buffers.Binary;
using System.Security.Cryptography;

namespace RemoteSocServer;

/// <summary>Códigos de un solo uso por tiempo (RFC 6238: SHA-1, 6 cifras, 30 s), los de cualquier aplicación de códigos.</summary>
internal static class Totp
{
    public const int SecretSize = 20;
    private const string Base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static long Step(DateTimeOffset now) => now.ToUnixTimeSeconds() / 30;

    public static string Code(byte[] secret, long step)
    {
        Span<byte> counter = stackalloc byte[8], hash = stackalloc byte[20];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        HMACSHA1.HashData(secret, counter, hash);
        int value = BinaryPrimitives.ReadInt32BigEndian(hash[(hash[19] & 15)..]) & int.MaxValue;
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>El intervalo al que corresponde el código (se admite uno de margen a cada lado), o null si no vale.
    /// Los anteriores o iguales a <paramref name="lastUsed"/> no valen: cada código sirve una vez.</summary>
    public static long? Match(byte[] secret, string? code, DateTimeOffset now, long lastUsed)
    {
        var typed = System.Text.Encoding.UTF8.GetBytes((code ?? "").Replace(" ", ""));
        long? found = null;
        for (long step = Step(now) - 1; step <= Step(now) + 1; step++)
            if (CryptographicOperations.FixedTimeEquals(typed, System.Text.Encoding.UTF8.GetBytes(Code(secret, step))) && step > lastUsed) found = step;
        return found;
    }

    public static string ToBase32(byte[] data)
    {
        var text = new System.Text.StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = buffer << 8 | b;
            for (bits += 8; bits >= 5; bits -= 5) text.Append(Base32[buffer >> bits - 5 & 31]);
            buffer &= (1 << bits) - 1;
        }
        if (bits > 0) text.Append(Base32[buffer << 5 - bits & 31]);
        return text.ToString();
    }
}
