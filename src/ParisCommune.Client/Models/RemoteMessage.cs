using System.Windows;

namespace ParisCommune.Client.Models;

public sealed class RemoteMessage
{
    public string DeviceIp { get; set; } = "";
    public string Sender { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime SentAt { get; set; } = DateTime.Now;
    public bool IsOutgoing { get; set; }
    public string TimeLabel => SentAt.ToString("dd.MM.yyyy HH:mm:ss");
    public HorizontalAlignment Alignment => IsOutgoing ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public string BubbleColor => IsOutgoing ? "#244B78" : "#293747";
}
