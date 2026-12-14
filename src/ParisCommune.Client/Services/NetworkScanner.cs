using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using ParisCommune.Client.Models;

namespace ParisCommune.Client.Services;

public sealed class NetworkScanner
{
    public static IReadOnlyList<string> GetLocalCidrs()
    {
        var cidrs = new HashSet<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()
                     .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                                 n.NetworkInterfaceType != NetworkInterfaceType.Loopback))
        {
            try
            {
                var props = nic.GetIPProperties();
                foreach (var uni in props.UnicastAddresses.Where(u =>
                             u.Address.AddressFamily == AddressFamily.InterNetwork &&
                             u.IPv4Mask is not null))
                {
                    var ip = uni.Address;
                    var mask = uni.IPv4Mask!;
                    if (IPAddress.IsLoopback(ip) || ip.ToString().StartsWith("169.254."))
                        continue;
                    var prefix = CountPrefix(mask);
                    cidrs.Add($"{NetworkAddress(ip, mask)}/{prefix}");
                }
            }
            catch { /* Adapter may disappear while enumerating. */ }
        }
        return cidrs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<IpScanResult>> ScanAsync(
        string cidr, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var (network, prefix) = ParseCidr(cidr);
        if (prefix < 16 || prefix > 30)
            throw new ArgumentException("Для безопасного и практичного сканирования выберите подсеть от /16 до /30.");
        var baseValue = ToUInt32(network);
        var hostCount = (1L << (32 - prefix)) - 2;
        if (hostCount > 65534) throw new ArgumentException("Слишком большой диапазон.");

        var results = new IpScanResult[(int)hostCount];
        var next = -1;
        var completed = 0;
        var concurrency = Math.Clamp(Environment.ProcessorCount * 4, 16, 96);

        var workers = Enumerable.Range(0, concurrency).Select(async _ =>
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = Interlocked.Increment(ref next);
                if (index >= results.Length) break;

                var address = FromUInt32(baseValue + (uint)(index + 1));
                var reachable = await ProbeAsync(address, cancellationToken);
                string host = "—";
                if (reachable)
                {
                    try
                    {
                        var entry = await Dns.GetHostEntryAsync(address);
                        if (!string.IsNullOrWhiteSpace(entry.HostName)) host = entry.HostName;
                    }
                    catch { }
                }

                results[index] = new IpScanResult
                {
                    IpAddress = address.ToString(),
                    IsReachable = reachable,
                    Status = reachable ? "Доступен" : "Нет ответа",
                    HostName = host,
                    Note = reachable ? "Ответ ICMP получен" : "Устройство может блокировать ICMP"
                };
                var done = Interlocked.Increment(ref completed);
                progress?.Report((int)(done * 100.0 / results.Length));
            }
        });

        await Task.WhenAll(workers);
        return results.OrderBy(r => IPAddress.Parse(r.IpAddress).GetAddressBytes(), ByteArrayComparer.Instance).ToArray();
    }

    private static async Task<bool> ProbeAsync(IPAddress address, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(address, 650);
            ct.ThrowIfCancellationRequested();
            return reply.Status == IPStatus.Success;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    private static (IPAddress Network, int Prefix) ParseCidr(string cidr)
    {
        var parts = cidr.Trim().Split('/');
        if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var ip) ||
            ip.AddressFamily != AddressFamily.InterNetwork ||
            !int.TryParse(parts[1], out var prefix) || prefix is < 0 or > 32)
            throw new ArgumentException("Введите IPv4-подсеть в формате 192.168.1.0/24.");
        uint mask = prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
        var network = FromUInt32(ToUInt32(ip) & mask);
        return (network, prefix);
    }

    private static int CountPrefix(IPAddress mask)
    {
        var value = ToUInt32(mask);
        return System.Numerics.BitOperations.PopCount(value);
    }

    private static IPAddress NetworkAddress(IPAddress ip, IPAddress mask) =>
        FromUInt32(ToUInt32(ip) & ToUInt32(mask));

    private static uint ToUInt32(IPAddress ip) =>
        BitConverter.ToUInt32(ip.GetAddressBytes().Reverse().ToArray());

    private static IPAddress FromUInt32(uint value) =>
        new(BitConverter.GetBytes(value).Reverse().ToArray());

    private sealed class ByteArrayComparer : IComparer<byte[]>
    {
        public static readonly ByteArrayComparer Instance = new();
        public int Compare(byte[]? x, byte[]? y)
        {
            if (x is null || y is null) return 0;
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
                if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return x.Length.CompareTo(y.Length);
        }
    }
}
