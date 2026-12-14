namespace ParisCommune.Client.Models;

public sealed class AdminPolicyProfile
{
    public string Name { get; set; } = "";
    public string Group { get; set; } = "Офис";
    public string Description { get; set; } = "";
    public bool ApplyPowerPlan { get; set; }
    public bool EnableRemoteSupport { get; set; }
    public bool InstallApprovedUpdates { get; set; }
    public bool RestrictInternet { get; set; }
    public bool PreserveLan { get; set; } = true;
    public bool PreserveManagementChannel { get; set; } = true;
    public bool RequireLocalAdminApproval { get; set; } = true;
    public DateTime UpdatedAt { get; set; } = DateTime.Now;

    public override string ToString() => $"{Name} ({Group})";
}
