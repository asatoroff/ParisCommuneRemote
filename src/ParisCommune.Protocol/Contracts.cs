namespace ParisCommune.Protocol;

public enum Capability
{
    ViewScreen, ControlInput, TransferFiles, SystemMetrics, Inventory,
    SoftwareInstall, WindowsUserManagement, VoiceChat, SessionRecording, Backup
}

public enum RemoteCommandKind
{
    GetInventory, GetMetrics, ListFiles, DownloadFile, UploadFile,
    InstallApprovedPackage, ListLocalUsers, StartVoiceSession,
    StartSupportRecording, CreateBackup
}

public sealed record RemoteCommand(Guid RequestId, string DeviceId, RemoteCommandKind Kind,
    string PayloadJson, IReadOnlyList<Capability> RequiredCapabilities);

public sealed record RemoteCommandResult(Guid RequestId, bool Accepted, string? ErrorCode,
    string? PayloadJson);

public sealed record SessionConsent(Guid SessionId, string DeviceId, string OperatorId,
    IReadOnlyList<Capability> GrantedCapabilities, DateTimeOffset ExpiresAt);

public sealed record DeviceInventory(string DeviceId, string HostName, string OperatingSystem,
    string Architecture, int LogicalProcessors, long TotalMemoryBytes,
    IReadOnlyList<DriveInventory> Drives, DateTimeOffset CollectedAt);

public sealed record DriveInventory(string Name, long TotalBytes, long FreeBytes);
public enum PeerState { Offline, Discovering, Available, Pairing, Connected }
public sealed record HostAnnouncement(string DeviceId, string DisplayName, string HostName,
    string ProtocolVersion, IReadOnlyList<Capability> Capabilities);
public sealed record SessionRequest(string DeviceId, string Password,
    IReadOnlyList<Capability> RequestedCapabilities);
public sealed record SessionResult(bool Accepted, string? ErrorCode, Guid? SessionId,
    IReadOnlyList<Capability> GrantedCapabilities);
