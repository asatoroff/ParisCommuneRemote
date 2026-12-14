using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using ParisCommune.Client.Models;

namespace ParisCommune.Client.Services;

/// <summary>
/// Сбор базового паспорта локального компьютера. Не выполняет удалённых команд
/// и не требует повышенных привилегий. Удалённый сбор будет подключён отдельным
/// адаптером WinRM после настройки доверия и учётных данных.
/// </summary>
public sealed class ServerPassportCollector
{
    public ServerPassport CollectLocal()
    {
        var osName = "Windows";
        var osVersion = Environment.OSVersion.VersionString;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var product = key?.GetValue("ProductName")?.ToString();
            var display = key?.GetValue("DisplayVersion")?.ToString();
            if (!string.IsNullOrWhiteSpace(product)) osName = product;
            if (!string.IsNullOrWhiteSpace(display)) osVersion += " (" + display + ")";
        }
        catch { /* Registry metadata is optional. */ }

        var drives = new List<ServerDriveInfo>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady) continue;
                drives.Add(new ServerDriveInfo
                {
                    Name = drive.Name,
                    VolumeLabel = drive.VolumeLabel,
                    FileSystem = drive.DriveFormat,
                    TotalSize = FormatBytes(drive.TotalSize),
                    FreeSpace = FormatBytes(drive.AvailableFreeSpace),
                    Status = "Доступен"
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return new ServerPassport
        {
            ComputerName = Environment.MachineName,
            DomainOrWorkgroup = Environment.UserDomainName,
            OperatingSystem = osName,
            OsVersion = osVersion,
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            Processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "Не определён",
            LogicalProcessors = Environment.ProcessorCount,
            TotalMemory = "Не получено без WMI/агента",
            CollectedAt = DateTime.Now,
            Drives = drives,
            CollectionMode = "Локальный сбор; без удалённого подключения"
        };
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString("N1", CultureInfo.GetCultureInfo("ru-RU")) + " " + units[unit];
    }
}
