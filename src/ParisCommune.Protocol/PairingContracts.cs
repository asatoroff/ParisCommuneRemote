namespace ParisCommune.Protocol;

/// <summary>One-time pairing offer. The host creates this ticket locally and displays it as QR.
/// The secret is short-lived and must be consumed exactly once by the host.</summary>
public sealed record PairingTicket(
    int Version, string DeviceId, string DisplayName, string HostName,
    string LanEndpoint, string? RelayEndpoint, string CertificateSha256,
    string Nonce, DateTimeOffset ExpiresAt);

public sealed record PairingApprovalRequest(
    int Version, string DeviceId, string Nonce, string OperatorDeviceId,
    string OperatorPublicKey, DateTimeOffset RequestedAt);

public sealed record PairingApprovalResult(
    bool Approved, string? ErrorCode, string DeviceId, string? SessionToken,
    DateTimeOffset? TokenExpiresAt, string? ServerPublicKey);

public static class PairingRules
{
    public static bool IsValid(PairingTicket ticket, DateTimeOffset now) =>
        ticket.Version == 1 &&
        !string.IsNullOrWhiteSpace(ticket.DeviceId) && ticket.DeviceId.Length <= 128 &&
        !string.IsNullOrWhiteSpace(ticket.DisplayName) &&
        IsSha256(ticket.CertificateSha256) &&
        !string.IsNullOrWhiteSpace(ticket.Nonce) && ticket.Nonce.Length >= 32 &&
        ticket.ExpiresAt > now && ticket.ExpiresAt <= now.AddMinutes(10) &&
        (Uri.TryCreate(ticket.LanEndpoint, UriKind.Absolute, out var lan) && lan.Scheme == "tls" ||
         Uri.TryCreate(ticket.LanEndpoint, UriKind.Absolute, out lan) && lan.Scheme == "https");

    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);
}
