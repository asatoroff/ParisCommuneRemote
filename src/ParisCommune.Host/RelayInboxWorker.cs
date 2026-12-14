using System.Text.Json;
using ParisCommune.Protocol;

namespace ParisCommune.Host;

/// <summary>Outbound-only Relay connection. The Relay sees ciphertext, not message text.</summary>
public sealed class RelayInboxWorker(ILogger<RelayInboxWorker> logger, HostWorker inbox) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var host = Environment.GetEnvironmentVariable("PARIS_RELAY_HOST") ?? "";
        var portText = Environment.GetEnvironmentVariable("PARIS_RELAY_PORT") ?? "47832";
        var fingerprint = Environment.GetEnvironmentVariable("PARIS_RELAY_FINGERPRINT") ?? "";
        var secret = Environment.GetEnvironmentVariable("PARIS_RELAY_SECRET") ?? "";
        var deviceId = Environment.GetEnvironmentVariable("PARIS_RELAY_DEVICE_ID") ?? "";
        var e2eKey = Environment.GetEnvironmentVariable("PARIS_RELAY_E2E_KEY") ?? "";
        if (string.IsNullOrWhiteSpace(host) || !int.TryParse(portText, out var port) || port is < 1 or > 65535 ||
            fingerprint.Length < 64 || secret.Length < 32 || deviceId.Length is < 1 or > 128 || e2eKey.Length < 32)
        {
            logger.LogInformation("Relay inbox disabled. Configure PARIS_RELAY_HOST, PORT, FINGERPRINT, SECRET, DEVICE_ID and E2E_KEY.");
            return;
        }

        logger.LogInformation("Relay outbound connection enabled for device {DeviceId}.", deviceId);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var response = await RelayTransport.RequestAsync(host, port, fingerprint, secret,
                    new { action = "poll", deviceId }, stoppingToken);
                var root = response.RootElement;
                if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
                    throw new InvalidOperationException("Relay отклонил запрос: " + root.GetRawText());
                if (root.TryGetProperty("messages", out var messages))
                {
                    foreach (var item in messages.EnumerateArray())
                    {
                        try
                        {
                            var encrypted = item.TryGetProperty("text", out var textEl) ? textEl.GetString() ?? "" : "";
                            var sender = item.TryGetProperty("sender", out var senderEl) ? senderEl.GetString() ?? "Удалённый управляющий ПК" : "Удалённый управляющий ПК";
                            var sent = item.TryGetProperty("sentAt", out var dateEl) && dateEl.TryGetDateTimeOffset(out var dto) ? dto : DateTimeOffset.UtcNow;
                            var plain = RelayMessageCrypto.Decrypt(encrypted, e2eKey);
                            inbox.EnqueueRelayMessage(sender, plain, sent);
                        }
                        catch (Exception ex) { logger.LogWarning(ex, "Relay message rejected (invalid envelope or E2E key)."); }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogWarning(ex, "Relay polling failed; retrying."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
