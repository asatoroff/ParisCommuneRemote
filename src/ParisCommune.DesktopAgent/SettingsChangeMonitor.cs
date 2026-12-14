using System.IO;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;

namespace ParisCommune.DesktopAgent;

/// <summary>
/// Visible, read-only monitor for selected Windows configuration locations.
/// It detects persisted changes, not every denied/failed attempt to change a setting.
/// </summary>
public sealed class SettingsChangeMonitor : IDisposable
{
    private static readonly (RegistryHive Hive, string Path, string Label)[] WatchedKeys =
    [
        (RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender", "Политики Microsoft Defender"),
        (RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\WindowsFirewall", "Политики Windows Firewall"),
        (RegistryHive.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate", "Политики Windows Update"),
        (RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy", "Параметры Windows Firewall"),
        (RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "Автозагрузка компьютера"),
        (RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "Автозагрузка пользователя")
    ];

    private readonly string _logPath;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _worker;
    private Dictionary<string, string> _last = new(StringComparer.Ordinal);

    public event EventHandler<SettingsChangeDetectedEventArgs>? ChangeDetected;

    public SettingsChangeMonitor(string logPath)
    {
        _logPath = logPath;
        _last = Capture(); // Establish baseline; startup itself is not reported as a change.
        _worker = Task.Run(MonitorAsync);
    }

    private async Task MonitorAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(3), _cts.Token); }
            catch (OperationCanceledException) { break; }

            var current = Capture();
            foreach (var item in current)
            {
                if (_last.TryGetValue(item.Key, out var previous) && previous != item.Value)
                    Report(item.Key, "Изменены данные", item.Value);
                else if (!_last.ContainsKey(item.Key) && item.Value != "<missing>")
                    Report(item.Key, "Добавлена настройка или раздел", item.Value);
            }
            foreach (var item in _last)
                if (!current.ContainsKey(item.Key)) Report(item.Key, "Удалена настройка или раздел", "<missing>");
            _last = current;
        }
    }

    private static Dictionary<string, string> Capture()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var watched in WatchedKeys)
        {
            var prefix = $"{watched.Hive}\\{watched.Path}";
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(watched.Hive, RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(watched.Path, writable: false);
                if (key is null) { result[prefix] = "<missing>"; continue; }
                var values = key.GetValueNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                    .Select(name => $"{name}={Convert.ToString(key.GetValue(name), System.Globalization.CultureInfo.InvariantCulture)}:{key.GetValueKind(name)}");
                var subKeys = key.GetSubKeyNames().OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
                var content = string.Join("|", values.Concat(subKeys.Select(x => "SUB:" + x)));
                result[prefix] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            }
            catch (UnauthorizedAccessException) { result[prefix] = "<access-denied>"; }
            catch (System.Security.SecurityException) { result[prefix] = "<access-denied>"; }
            catch (IOException) { result[prefix] = "<unavailable>"; }
        }
        return result;
    }

    private void Report(string key, string change, string fingerprint)
    {
        var watched = WatchedKeys.FirstOrDefault(x => key.Equals($"{x.Hive}\\{x.Path}", StringComparison.Ordinal));
        var label = string.IsNullOrEmpty(watched.Label) ? key : watched.Label;
        var item = new SettingsChangeDetectedEventArgs(label, change, DateTimeOffset.Now,
            fingerprint == "<missing>" ? "" : fingerprint);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_logPath)!);
            File.AppendAllText(_logPath, $"{item.DetectedAt:O}\t{item.Area}\t{item.Change}\t{item.Fingerprint}{Environment.NewLine}");
        }
        catch { /* Monitoring must not stop if the local audit file is unavailable. */ }
        ChangeDetected?.Invoke(this, item);
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _worker.Wait(TimeSpan.FromSeconds(2)); } catch { }
        _cts.Dispose();
    }
}

public sealed class SettingsChangeDetectedEventArgs(string area, string change, DateTimeOffset detectedAt, string fingerprint) : EventArgs
{
    public string Area { get; } = area;
    public string Change { get; } = change;
    public DateTimeOffset DetectedAt { get; } = detectedAt;
    public string Fingerprint { get; } = fingerprint;
}
