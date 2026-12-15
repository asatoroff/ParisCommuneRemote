namespace ParisCommune.Client.Models;

public sealed class IpScanResult
{
    public string IpAddress { get; init; } = "";
    public string Status { get; init; } = "";
    public string HostName { get; set; } = "—";
    public string MacAddress { get; set; } = "—";
    public string Note { get; init; } = "";
    public bool IsReachable { get; init; }
    public bool HasAgent { get; init; }
    public string AgentLabel => HasAgent ? "🖥 Агент" : "—";
}
