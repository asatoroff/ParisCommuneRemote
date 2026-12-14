using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ParisCommune.Protocol;

/// <summary>Authenticated TLS transport for the store-and-forward relay.</summary>
public static class RelayTransport
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    public static async Task<JsonDocument> RequestAsync(string host, int port, string fingerprint,
        string relaySecret, object request, CancellationToken cancellationToken = default)
    {
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, port, cancellationToken);
        using var tls = new SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
        {
            if (certificate is null) return false;
            using var cert = new X509Certificate2(certificate);
            var actual = Convert.ToHexString(SHA256.HashData(cert.RawData));
            var expected = new string(fingerprint.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            return expected.Length == 64 && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actual), Encoding.ASCII.GetBytes(expected));
        });
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cancellationToken);
        using var writer = new StreamWriter(tls, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
        using var reader = new StreamReader(tls, new UTF8Encoding(false), false, 4096, true);
        var payload = JsonSerializer.SerializeToElement(request, WebJson);
        var obj = new Dictionary<string, object?> { ["secret"] = relaySecret };
        foreach (var property in payload.EnumerateObject()) obj[property.Name] = property.Value;
        await writer.WriteLineAsync(JsonSerializer.Serialize(obj, WebJson));
        var line = await reader.ReadLineAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(line) || line.Length > 2 * 1024 * 1024)
            throw new IOException("Relay вернул пустой или слишком большой ответ.");
        return JsonDocument.Parse(line);
    }
}

/// <summary>End-to-end AES-GCM message envelope. Relay stores only ciphertext.</summary>
public static class RelayMessageCrypto
{
    public static string Encrypt(string plaintext, string sharedKey)
    {
        var key = DeriveKey(sharedKey);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        var envelope = new byte[nonce.Length + tag.Length + cipher.Length];
        Buffer.BlockCopy(nonce, 0, envelope, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, envelope, nonce.Length, tag.Length);
        Buffer.BlockCopy(cipher, 0, envelope, nonce.Length + tag.Length, cipher.Length);
        CryptographicOperations.ZeroMemory(key);
        return Convert.ToBase64String(envelope);
    }

    public static string Decrypt(string encoded, string sharedKey)
    {
        var envelope = Convert.FromBase64String(encoded);
        if (envelope.Length < 28 || envelope.Length > 64 * 1024) throw new CryptographicException("Некорректный зашифрованный конверт.");
        var key = DeriveKey(sharedKey);
        var plain = new byte[envelope.Length - 28];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(envelope.AsSpan(0, 12), envelope.AsSpan(28), envelope.AsSpan(12, 16), plain);
            return Encoding.UTF8.GetString(plain);
        }
        finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(plain); }
    }

    private static byte[] DeriveKey(string sharedKey)
    {
        if (string.IsNullOrWhiteSpace(sharedKey) || sharedKey.Length < 32)
            throw new CryptographicException("Ключ сквозного шифрования должен содержать не менее 32 символов.");
        return SHA256.HashData(Encoding.UTF8.GetBytes("ParisCommuneRemote/E2E/v1/" + sharedKey));
    }
}
