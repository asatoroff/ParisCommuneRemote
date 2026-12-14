using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ParisCommune.Relay;

// Minimal authenticated store-and-forward relay. Each endpoint connects outbound,
// so clients/hosts can work behind NAT. Deploy behind a trusted TLS certificate.
public sealed class RelayWorker(ILogger<RelayWorker> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, ConcurrentQueue<RelayEnvelope>> _queues = new(StringComparer.OrdinalIgnoreCase);
    private X509Certificate2? _certificate;
    private string _secret = "";
    private string _store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ParisCommuneRemoteRelay", "queues.json");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _secret = Environment.GetEnvironmentVariable("PARIS_RELAY_SECRET") ?? "";
        var pfx = Environment.GetEnvironmentVariable("PARIS_RELAY_CERT_PFX");
        var pfxPassword = Environment.GetEnvironmentVariable("PARIS_RELAY_CERT_PASSWORD");
        if (_secret.Length < 32 || string.IsNullOrWhiteSpace(pfx) || !File.Exists(pfx) || string.IsNullOrEmpty(pfxPassword))
        {
            logger.LogError("Relay disabled. Configure PARIS_RELAY_SECRET (32+ chars), PARIS_RELAY_CERT_PFX and PARIS_RELAY_CERT_PASSWORD.");
            return;
        }
        _certificate = new X509Certificate2(pfx, pfxPassword, X509KeyStorageFlags.MachineKeySet);
        LoadQueues();
        var port = int.TryParse(Environment.GetEnvironmentVariable("PARIS_RELAY_PORT"), out var p) ? p : 47832;
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        logger.LogInformation("Relay listening on TCP {Port}. TLS fingerprint: {Fingerprint}", port, Convert.ToHexString(SHA256.HashData(_certificate.RawData)));
        using var reg = stoppingToken.Register(() => listener.Stop());
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(stoppingToken);
                _ = HandleAsync(client, stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var ssl = new SslStream(client.GetStream(), false))
        {
            try
            {
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _certificate, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, ct);
                using var reader = new StreamReader(ssl, Encoding.UTF8, false, 4096, true);
                using var writer = new StreamWriter(ssl, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(line) || line.Length > 65536) return;
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                var secret = r.TryGetProperty("secret", out var s) ? s.GetString() ?? "" : "";
                if (!Fixed(secret, _secret)) { await writer.WriteLineAsync("{\"ok\":false,\"error\":\"AUTH_FAILED\"}"); return; }
                var action = r.TryGetProperty("action", out var a) ? a.GetString() : "";
                if (action == "send")
                {
                    var target = r.GetProperty("target").GetString() ?? "";
                    var sender = r.GetProperty("sender").GetString() ?? "";
                    var text = r.GetProperty("text").GetString() ?? "";
                    if (!ValidId(target) || text.Length is 0 or > 8000) { await writer.WriteLineAsync("{\"ok\":false,\"error\":\"INVALID\"}"); return; }
                    _queues.GetOrAdd(target, _ => new()).Enqueue(new RelayEnvelope(Guid.NewGuid().ToString("N"), sender, text, DateTimeOffset.UtcNow));
                    SaveQueues();
                    await writer.WriteLineAsync("{\"ok\":true,\"status\":\"queued\"}");
                }
                else if (action == "poll")
                {
                    var id = r.GetProperty("deviceId").GetString() ?? "";
                    if (!ValidId(id)) { await writer.WriteLineAsync("{\"ok\":false,\"error\":\"INVALID_ID\"}"); return; }
                    var q = _queues.GetOrAdd(id, _ => new());
                    var items = new List<RelayEnvelope>();
                    while (items.Count < 100 && q.TryDequeue(out var item)) items.Add(item);
                    SaveQueues();
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = true, messages = items }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                }
                else await writer.WriteLineAsync("{\"ok\":false,\"error\":\"UNKNOWN_ACTION\"}");
            }
            catch (Exception ex) { logger.LogWarning(ex, "Relay request failed."); }
        }
    }

    private static bool Fixed(string a, string b)
    {
        var aa = Encoding.UTF8.GetBytes(a); var bb = Encoding.UTF8.GetBytes(b);
        return aa.Length == bb.Length && CryptographicOperations.FixedTimeEquals(aa, bb);
    }
    private static bool ValidId(string id) => id.Length is > 0 and <= 128 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private void LoadQueues()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_store)!);
            if (!File.Exists(_store)) return;
            var all = JsonSerializer.Deserialize<Dictionary<string, List<RelayEnvelope>>>(File.ReadAllText(_store), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (all != null) foreach (var pair in all) _queues[pair.Key] = new ConcurrentQueue<RelayEnvelope>(pair.Value.TakeLast(5000));
        }
        catch (Exception ex) { logger.LogError(ex, "Failed to load Relay queues."); }
    }
    private void SaveQueues()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_store)!);
            var snapshot = _queues.ToDictionary(x => x.Key, x => x.Value.ToArray(), StringComparer.OrdinalIgnoreCase);
            var tmp = _store + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            File.Move(tmp, _store, true);
        }
        catch (Exception ex) { logger.LogError(ex, "Failed to persist Relay queues."); }
    }
    private sealed record RelayEnvelope(string Id, string Sender, string Text, DateTimeOffset SentAt);
}
