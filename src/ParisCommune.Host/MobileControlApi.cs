using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Hosting;

namespace ParisCommune.Host;

/// <summary>Central mobile API. Phones talk only to this controller; managed agents report here and poll commands here.</summary>
public sealed class MobileControlApi(ILogger<MobileControlApi> logger) : BackgroundService
{
    private static readonly ConcurrentDictionary<string, ManagedDevice> Devices = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ConcurrentQueue<QueuedCommand>> Commands = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, CommandState> CommandStates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<DiagnosticEvent> Events = new();
    private static readonly object AuditLock = new();
    private static readonly string DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ParisCommune", "Controller");
    private WebApplication? _app;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var token = Environment.GetEnvironmentVariable("PARIS_MOBILE_API_TOKEN") ?? "";
        var pfx = Environment.GetEnvironmentVariable("PARIS_REMOTE_CERT_PFX");
        var pfxPassword = Environment.GetEnvironmentVariable("PARIS_REMOTE_CERT_PASSWORD");
        var port = int.TryParse(Environment.GetEnvironmentVariable("PARIS_MOBILE_API_PORT"), out var p) ? p : 47832;
        if (token.Length < 32 || string.IsNullOrWhiteSpace(pfx) || !File.Exists(pfx) || string.IsNullOrEmpty(pfxPassword))
        {
            logger.LogError("Mobile API is disabled. Configure PARIS_MOBILE_API_TOKEN (32+ chars), PARIS_REMOTE_CERT_PFX and PARIS_REMOTE_CERT_PASSWORD. HTTPS only; no insecure fallback.");
            return;
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.ListenAnyIP(port, listen => listen.UseHttps(pfx, pfxPassword)));
        _app = builder.Build();
        _app.MapGet("/api/v1/health", () => Results.Ok(new { service = "ParisCommune Mobile API", version = "1", transport = "https" }));
        _app.MapGet("/api/v1/mobile/overview", (HttpContext ctx) =>
        {
            if (!Authorized(ctx, token)) return (IResult)Results.Unauthorized();
            return Results.Ok(new { controller = Environment.MachineName, connectedDevices = Devices.Values.Count(d => DateTimeOffset.UtcNow - d.LastSeenUtc < TimeSpan.FromMinutes(2)), totalDevices = Devices.Count, devices = Devices.Values.OrderBy(d => d.DisplayName).ToArray() });
        });
        _app.MapGet("/api/v1/mobile/devices", (HttpContext ctx) =>
        {
            if (!Authorized(ctx, token)) return (IResult)Results.Unauthorized();
            return Results.Ok(Devices.Values.OrderBy(d => d.DisplayName).ToArray());
        });
        _app.MapPost("/api/v1/agent/heartbeat", (HttpContext ctx, AgentHeartbeat body) =>
        {
            if (!Authorized(ctx, token)) return Results.Unauthorized();
            if (string.IsNullOrWhiteSpace(body.DeviceId) || body.DeviceId.Length > 128 || string.IsNullOrWhiteSpace(body.DisplayName)) return Results.BadRequest(new { error = "INVALID_DEVICE" });
            var item = new ManagedDevice(body.DeviceId, body.DisplayName, body.HostName, body.OperatingSystem, body.IpAddress, body.CpuPercent, body.MemoryPercent, body.Drives ?? [], DateTimeOffset.UtcNow);
            Devices[body.DeviceId] = item;
            EvaluateDiagnostics(item);
            WriteAudit(new AuditEntry(DateTimeOffset.UtcNow, "agent.heartbeat", body.DeviceId, "accepted", "Agent heartbeat received"));
            return Results.Ok(new { accepted = true, serverTime = DateTimeOffset.UtcNow });
        });
        _app.MapPost("/api/v1/mobile/devices/{deviceId}/commands", async (HttpContext ctx, string deviceId, MobileCommandRequest body) =>
        {
            if (!Authorized(ctx, token)) return Results.Unauthorized();
            if (!Devices.ContainsKey(deviceId)) return Results.NotFound(new { error = "DEVICE_NOT_REGISTERED" });
            var allowed = new[] { "GetInventory", "GetMetrics", "CreateBackup", "RestartComputer", "ListServices" };
            if (!allowed.Contains(body.Kind, StringComparer.Ordinal) || body.PayloadJson?.Length > 8192) return Results.BadRequest(new { error = "COMMAND_NOT_ALLOWED" });
            var id = Guid.NewGuid().ToString("N");
            var command = new QueuedCommand(id, body.Kind, body.PayloadJson ?? "{}", DateTimeOffset.UtcNow);
            Commands.GetOrAdd(deviceId, _ => new()).Enqueue(command);
            CommandStates[id] = new CommandState(id, deviceId, body.Kind, "queued", null, command.QueuedAtUtc, null);
            WriteAudit(new AuditEntry(DateTimeOffset.UtcNow, "mobile.command.queued", deviceId, id, body.Kind));
            logger.LogInformation("Mobile command {CommandId} queued for {DeviceId}: {Kind}", id, deviceId, body.Kind);
            return Results.Accepted($"/api/v1/mobile/commands/{id}", new { commandId = id, status = "queued" });
        });
        _app.MapGet("/api/v1/agent/{deviceId}/commands", (HttpContext ctx, string deviceId) =>
        {
            if (!Authorized(ctx, token)) return Results.Unauthorized();
            if (!Commands.TryGetValue(deviceId, out var queue)) return Results.Ok(Array.Empty<QueuedCommand>());
            var batch = new List<QueuedCommand>();
            while (batch.Count < 10 && queue.TryDequeue(out var command))
            {
                batch.Add(command);
                if (CommandStates.TryGetValue(command.CommandId, out var state)) CommandStates[command.CommandId] = state with { Status = "delivered", UpdatedAtUtc = DateTimeOffset.UtcNow };
            }
            return Results.Ok(batch);
        });
        _app.MapPost("/api/v1/agent/{deviceId}/commands/{commandId}/result", (HttpContext ctx, string deviceId, string commandId, AgentCommandResult body) =>
        {
            if (!Authorized(ctx, token)) return Results.Unauthorized();
            if (!CommandStates.TryGetValue(commandId, out var state) || !string.Equals(state.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) return Results.NotFound();
            var status = body.Success ? "succeeded" : "failed";
            CommandStates[commandId] = state with { Status = status, Result = (body.Result ?? "").Length > 4000 ? body.Result![..4000] : body.Result, UpdatedAtUtc = DateTimeOffset.UtcNow };
            WriteAudit(new AuditEntry(DateTimeOffset.UtcNow, "agent.command.result", deviceId, commandId, status));
            return Results.Ok(new { accepted = true });
        });
        _app.MapGet("/api/v1/mobile/commands/{commandId}", (HttpContext ctx, string commandId) =>
        {
            if (!Authorized(ctx, token)) return Results.Unauthorized();
            return CommandStates.TryGetValue(commandId, out var state) ? Results.Ok(state) : Results.NotFound();
        });

        try { logger.LogInformation("Mobile Control API listening on HTTPS port {Port}", port); await _app.RunAsync(stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogError(ex, "Mobile Control API stopped unexpectedly."); }
    }

    private static void EvaluateDiagnostics(ManagedDevice device)
    {
        if (device.CpuPercent is >= 90) AddEvent(device.DeviceId, "cpu.high", "warning", $"CPU usage {device.CpuPercent:0}%");
        if (device.MemoryPercent is >= 90) AddEvent(device.DeviceId, "memory.high", "warning", $"Memory usage {device.MemoryPercent:0}%");
        foreach (var drive in device.Drives ?? [])
        {
            if (drive.TotalBytes <= 0) continue;
            var freePercent = drive.FreeBytes * 100d / drive.TotalBytes;
            if (freePercent < 10) AddEvent(device.DeviceId, "disk.low_space", "critical", $"{drive.Name}: only {freePercent:0.0}% free");
        }
    }
    private static void AddEvent(string deviceId, string code, string severity, string message)
    {
        Events.Enqueue(new DiagnosticEvent(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, deviceId, code, severity, message));
        while (Events.Count > 1000 && Events.TryDequeue(out _)) { }
    }
    private static void WriteAudit(AuditEntry entry)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            lock (AuditLock) File.AppendAllText(Path.Combine(DataDirectory, "audit.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine, Encoding.UTF8);
        }
        catch { /* Audit storage failure must not crash the controller; production health checks must surface it. */ }
    }

    private static bool Authorized(HttpContext context, string expected)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
        var supplied = Encoding.UTF8.GetBytes(header[7..]);
        var wanted = Encoding.UTF8.GetBytes(expected);
        return supplied.Length == wanted.Length && CryptographicOperations.FixedTimeEquals(supplied, wanted);
    }
    public override async Task StopAsync(CancellationToken ct) { if (_app != null) await _app.StopAsync(ct); await base.StopAsync(ct); }
    public sealed record AgentHeartbeat(string DeviceId, string DisplayName, string HostName, string OperatingSystem, string? IpAddress, double? CpuPercent, double? MemoryPercent, IReadOnlyList<DriveStatus>? Drives);
    public sealed record DriveStatus(string Name, long TotalBytes, long FreeBytes);
    public sealed record ManagedDevice(string DeviceId, string DisplayName, string HostName, string OperatingSystem, string? IpAddress, double? CpuPercent, double? MemoryPercent, IReadOnlyList<DriveStatus> Drives, DateTimeOffset LastSeenUtc);
    public sealed record MobileCommandRequest(string Kind, string? PayloadJson);
    public sealed record QueuedCommand(string CommandId, string Kind, string PayloadJson, DateTimeOffset QueuedAtUtc);
    public sealed record DiagnosticEvent(string EventId, DateTimeOffset CreatedAtUtc, string DeviceId, string Code, string Severity, string Message);
    public sealed record AuditEntry(DateTimeOffset CreatedAtUtc, string Action, string Target, string Reference, string Details);
    public sealed record CommandState(string CommandId, string DeviceId, string Kind, string Status, string? Result, DateTimeOffset CreatedAtUtc, DateTimeOffset? UpdatedAtUtc);
    public sealed record AgentCommandResult(bool Success, string? Result);
}
