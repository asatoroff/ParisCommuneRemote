namespace ParisCommune.Client.Models;

// Shared read-models for the planned infrastructure modules.
// These DTOs do not perform remote actions by themselves.
public enum HealthState { Unknown, Healthy, Warning, Critical, Offline }
public enum ServerAuthMode { LocalWorkgroup, ActiveDirectory }
public enum BackupRunState { Planned, Running, Succeeded, Failed, Skipped }

public sealed record ServerPassport(
    string Id, string Name, string Address, string OperatingSystem,
    string? Manufacturer, string? Model, string? SerialNumber,
    int? CpuCores, long? MemoryBytes, DateTimeOffset LastInventoryUtc,
    ServerAuthMode AuthMode = ServerAuthMode.LocalWorkgroup);

public sealed record MetricSample(
    string ServerId, DateTimeOffset TimestampUtc,
    double? CpuPercent, double? MemoryPercent, double? NetworkInBytesPerSec,
    double? NetworkOutBytesPerSec, double? SystemVolumeFreePercent);

public sealed record PhysicalDiskHealth(
    string ServerId, string DeviceId, string? Model, string? SerialNumber,
    long? SizeBytes, string? BusType, HealthState Health,
    double? TemperatureCelsius, long? ReadErrors, long? WriteErrors,
    string? FailureReason, DateTimeOffset CollectedUtc);

public sealed record RaidArrayHealth(
    string ServerId, string Controller, string ArrayName,
    string RaidLevel, string Status, int? DiskCount,
    int? FailedDiskCount, int? RebuildingPercent, DateTimeOffset CollectedUtc);

public sealed record BackupJobDefinition(
    string Id, string Name, string SourceServerId, string SourcePath,
    string DestinationUnc, string Schedule, int RetentionCount,
    bool VerifySha256, bool Enabled);

public sealed record BackupRun(
    string JobId, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc,
    BackupRunState State, long BytesCopied, int FilesCopied,
    string? ManifestSha256, string? Error);

public sealed record InfrastructureAlert(
    string Id, string ServerId, DateTimeOffset TimestampUtc,
    HealthState Severity, string Category, string Summary,
    bool Acknowledged, string? RecommendedAction);

public sealed record AutomationStep(
    string Id, string Name, string Action, string TargetSelector,
    bool RequiresApproval, bool Enabled);

public sealed record AutomationScenario(
    string Id, string Name, string Description, string Trigger,
    IReadOnlyList<AutomationStep> Steps, bool Enabled);
