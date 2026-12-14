namespace ParisCommune.Client.Models;

public sealed class ServerPassport
{
    public string ComputerName { get; set; } = "";
    public string DomainOrWorkgroup { get; set; } = "";
    public string OperatingSystem { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string Architecture { get; set; } = "";
    public string Processor { get; set; } = "";
    public int LogicalProcessors { get; set; }
    public string TotalMemory { get; set; } = "";
    public DateTime CollectedAt { get; set; }
    public List<ServerDriveInfo> Drives { get; set; } = new();
    public string CollectionMode { get; set; } = "Локальная инвентаризация";
}

public sealed class ServerDriveInfo
{
    public string Name { get; set; } = "";
    public string VolumeLabel { get; set; } = "";
    public string FileSystem { get; set; } = "";
    public string TotalSize { get; set; } = "";
    public string FreeSpace { get; set; } = "";
    public string Status { get; set; } = "";
}
