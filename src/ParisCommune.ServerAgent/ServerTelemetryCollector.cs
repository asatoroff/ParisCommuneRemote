using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;

namespace ParisCommune.ServerAgent
{
    internal static class ServerTelemetryCollector
    {
        public static Dictionary<string, object> Collect()
        {
            var result = new Dictionary<string, object>();
            result["collectedUtc"] = DateTime.UtcNow.ToString("o");
            result["computerName"] = Environment.MachineName;
            result["operatingSystem"] = Environment.OSVersion.VersionString;
            result["logicalProcessors"] = Environment.ProcessorCount;
            result["cpuLoadPercent"] = ReadCpuLoad();
            result["memory"] = ReadMemory();
            result["volumes"] = ReadVolumes();
            result["physicalDisks"] = ReadPhysicalDisks();
            result["raidArrays"] = ReadRaidArrays();
            return result;
        }

        private static object ReadCpuLoad()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT LoadPercentage FROM Win32_Processor"))
                {
                    var values = searcher.Get().Cast<ManagementObject>()
                        .Select(x => Convert.ToDouble(x["LoadPercentage"] ?? 0)).ToArray();
                    return values.Length == 0 ? (object)null : Math.Round(values.Average(), 1);
                }
            }
            catch { return null; }
        }

        private static Dictionary<string, object> ReadMemory()
        {
            var data = new Dictionary<string, object>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT TotalVisibleMemorySize,FreePhysicalMemory FROM Win32_OperatingSystem"))
                using (var items = searcher.Get())
                {
                    var os = items.Cast<ManagementObject>().FirstOrDefault();
                    if (os != null)
                    {
                        var total = Convert.ToInt64(os["TotalVisibleMemorySize"]);
                        var free = Convert.ToInt64(os["FreePhysicalMemory"]);
                        data["totalBytes"] = total * 1024L;
                        data["freeBytes"] = free * 1024L;
                        data["usedPercent"] = total > 0 ? Math.Round((total - free) * 100.0 / total, 1) : 0;
                    }
                }
            }
            catch (Exception ex) { data["error"] = ex.Message; }
            return data;
        }

        private static List<Dictionary<string, object>> ReadVolumes()
        {
            var rows = new List<Dictionary<string, object>>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (!drive.IsReady || drive.DriveType != DriveType.Fixed) continue;
                    rows.Add(new Dictionary<string, object> {
                        ["name"] = drive.Name, ["label"] = drive.VolumeLabel,
                        ["fileSystem"] = drive.DriveFormat, ["totalBytes"] = drive.TotalSize,
                        ["freeBytes"] = drive.AvailableFreeSpace,
                        ["freePercent"] = drive.TotalSize > 0 ? Math.Round(drive.AvailableFreeSpace * 100.0 / drive.TotalSize, 1) : 0
                    });
                }
                catch { }
            }
            return rows;
        }

        private static List<Dictionary<string, object>> ReadPhysicalDisks()
        {
            var rows = new List<Dictionary<string, object>>();
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT DeviceID,Model,Size,InterfaceType,Status,MediaType FROM Win32_DiskDrive"))
                using (var items = searcher.Get())
                foreach (ManagementObject disk in items)
                {
                    rows.Add(new Dictionary<string, object> {
                        ["deviceId"] = Convert.ToString(disk["DeviceID"]),
                        ["model"] = Convert.ToString(disk["Model"]),
                        ["sizeBytes"] = disk["Size"] == null ? (object)null : Convert.ToInt64(disk["Size"]),
                        ["interfaceType"] = Convert.ToString(disk["InterfaceType"]),
                        ["status"] = Convert.ToString(disk["Status"]),
                        ["mediaType"] = Convert.ToString(disk["MediaType"])
                    });
                }
            }
            catch { }
            return rows;
        }

        private static List<Dictionary<string, object>> ReadRaidArrays()
        {
            var rows = new List<Dictionary<string, object>>();
            // Windows Server 2012+ Storage Management WMI provider, when available.
            try
            {
                var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
                scope.Connect();
                using (var searcher = new ManagementObjectSearcher(scope,
                    new ObjectQuery("SELECT FriendlyName,ResiliencySettingName,OperationalStatus,HealthStatus,NumberOfPhysicalDisks FROM MSFT_VirtualDisk")))
                using (var items = searcher.Get())
                foreach (ManagementObject array in items)
                {
                    rows.Add(new Dictionary<string, object> {
                        ["name"] = Convert.ToString(array["FriendlyName"]),
                        ["raidLevel"] = Convert.ToString(array["ResiliencySettingName"]),
                        ["status"] = Convert.ToString(array["HealthStatus"]),
                        ["operationalStatus"] = Convert.ToString(array["OperationalStatus"]),
                        ["diskCount"] = array["NumberOfPhysicalDisks"] == null ? (object)null : Convert.ToInt32(array["NumberOfPhysicalDisks"]),
                        ["source"] = "Windows Storage Management"
                    });
                }
            }
            catch { }
            if (rows.Count == 0)
                rows.Add(new Dictionary<string, object> {
                    ["name"] = "Аппаратный RAID",
                    ["raidLevel"] = "Не определён",
                    ["status"] = "Нет данных от WMI",
                    ["operationalStatus"] = "Для аппаратного RAID нужен поставщик/CLI производителя контроллера",
                    ["diskCount"] = null,
                    ["source"] = "WMI"
                });
            return rows;
        }
    }
}