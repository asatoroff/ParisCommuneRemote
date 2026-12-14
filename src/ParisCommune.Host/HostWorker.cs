
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace ParisCommune.Host;

public sealed class HostWorker(ILogger<HostWorker> logger) : BackgroundService
{
    private const int DefaultPort = 47831;
    private readonly object _inboxLock = new();
    private readonly List<InboxMessage> _inbox = new();
    private readonly string _inboxPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "ParisCommuneRemote", "inbox.json");
    private X509Certificate2? _certificate;
    private string _token = "";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _token = Environment.GetEnvironmentVariable("PARIS_REMOTE_TOKEN") ?? "";
        LoadInbox();
        if (_token.Length < 24)
        {
            logger.LogError("Host stopped: set PARIS_REMOTE_TOKEN to a random secret of at least 24 characters.");
            return;
        }

        try
        {
            _certificate = LoadCertificate();
            logger.LogInformation("TLS certificate SHA-256 fingerprint: {Fingerprint}", Convert.ToHexString(SHA256.HashData(_certificate.RawData)));
            var port = int.TryParse(Environment.GetEnvironmentVariable("PARIS_REMOTE_PORT"), out var configured) ? configured : DefaultPort;
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            logger.LogInformation("Paris Commune messaging Host listening on TCP {Port}. Configure firewall to allow this port only from trusted networks.", port);

            using var registration = stoppingToken.Register(() => listener.Stop());
            while (!stoppingToken.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(stoppingToken); }
                catch (OperationCanceledException) { break; }
                catch (SocketException) when (stoppingToken.IsCancellationRequested) { break; }

                _ = HandleClientAsync(client, stoppingToken);
            }
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Messaging Host failed.");
        }
        finally
        {
            _certificate?.Dispose();
        }
    }

    private X509Certificate2 LoadCertificate()
    {
        var path = Environment.GetEnvironmentVariable("PARIS_REMOTE_CERT_PFX");
        var password = Environment.GetEnvironmentVariable("PARIS_REMOTE_CERT_PASSWORD");
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path) && !string.IsNullOrEmpty(password))
            return new X509Certificate2(path, password, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.EphemeralKeySet);

        // Development fallback. Fingerprint changes on every restart; pin the displayed value in the client.
        using var rsa = RSA.Create(3072);
        var request = new CertificateRequest("CN=ParisCommuneRemoteHost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var tls = new SslStream(client.GetStream(), false))
        {
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificateRequired = false
                }, ct);

                using var reader = new StreamReader(tls, new UTF8Encoding(false), false, 4096, true);
                using var writer = new StreamWriter(tls, new UTF8Encoding(false), 4096, true) { AutoFlush = true };
                var line = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(line) || line.Length > 64 * 1024) return;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                var supplied = root.TryGetProperty("token", out var tokenEl) ? tokenEl.GetString() ?? "" : "";
                if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(supplied), Encoding.UTF8.GetBytes(_token)))
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = "AUTH_FAILED" }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                    return;
                }

                var action = root.TryGetProperty("action", out var actionEl) ? actionEl.GetString() : "";
                if (action == "send")
                {
                    var text = root.TryGetProperty("text", out var textEl) ? textEl.GetString() ?? "" : "";
                    var sender = root.TryGetProperty("sender", out var senderEl) ? senderEl.GetString() ?? "Управляющий ПК" : "Управляющий ПК";
                    if (string.IsNullOrWhiteSpace(text) || text.Length > 8000)
                    {
                        await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = "INVALID_MESSAGE" }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                        return;
                    }
                    lock (_inboxLock)
                    {
                        _inbox.Add(new InboxMessage(Guid.NewGuid().ToString("N"), sender, text, DateTimeOffset.UtcNow));
                        PersistInbox();
                    }
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = true, status = "accepted" }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                }
                else if (action == "poll")
                {
                    List<InboxMessage> messages;
                    lock (_inboxLock)
                    {
                        messages = _inbox.Take(100).ToList();
                        if (messages.Count > 0)
                        {
                            var ids = messages.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
                            _inbox.RemoveAll(m => ids.Contains(m.Id));
                            PersistInbox();
                        }
                    }
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = true, messages }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                }
                else
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { ok = false, error = "UNKNOWN_ACTION" }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
                }
            }
            catch (AuthenticationException ex) { logger.LogWarning(ex, "TLS authentication failed."); }
            catch (IOException ex) { logger.LogDebug(ex, "Messaging client disconnected."); }
            catch (Exception ex) { logger.LogWarning(ex, "Messaging request failed."); }
        }
    }

    public void EnqueueRelayMessage(string sender, string text, DateTimeOffset sentAt)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8000) return;
        lock (_inboxLock)
        {
            _inbox.Add(new InboxMessage(Guid.NewGuid().ToString("N"), sender, text, sentAt));
            if (_inbox.Count > 5000) _inbox.RemoveRange(0, _inbox.Count - 5000);
            PersistInbox();
        }
    }

    private void LoadInbox()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_inboxPath)!);
            if (!File.Exists(_inboxPath)) return;
            var saved = JsonSerializer.Deserialize<List<InboxMessage>>(File.ReadAllText(_inboxPath), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (saved != null) _inbox.AddRange(saved.TakeLast(5000));
            logger.LogInformation("Loaded {Count} pending messages from durable inbox.", _inbox.Count);
        }
        catch (Exception ex) { logger.LogError(ex, "Could not load durable inbox."); }
    }

    private void PersistInbox()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_inboxPath)!);
        var temp = _inboxPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_inbox, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        File.Move(temp, _inboxPath, true);
    }

    private sealed record InboxMessage(string Id, string Sender, string Text, DateTimeOffset SentAt);
}
