using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Text;
using DRIVR.Models;

namespace DRIVR.Services;

/// <summary>
/// 100% local PC Health & Driver Crash (BSOD / TDR) diagnostics:
/// - NVMe / SSD SMART health, wear %, temperature & errors via Windows Storage WMI
/// - Laptop battery health (hidden cleanly on desktops)
/// - Recent Windows driver crashes (Display TDR nvlddmkm/amdkmdag, BugCheck BSOD, Minidumps)
/// - 1-click clean hardware config summary for sharing
/// </summary>
public sealed class SystemHealthService
{
    private readonly AuditLogService _audit;

    public SystemHealthService(AuditLogService audit)
    {
        _audit = audit;
    }

    public async Task<SystemHealthReport> ScanHealthAsync(SystemScanResult? lastScan)
    {
        return await Task.Run(() =>
        {
            var report = new SystemHealthReport
            {
                ScannedAt = DateTime.Now.ToString("HH:mm:ss"),
                Disks = ReadDiskHealth(),
                Battery = ReadBatteryHealth(),
                Crashes = ReadDriverCrashes(out int dumpCount),
                MinidumpCount = dumpCount,
                ShareableSummary = BuildShareableConfig(lastScan)
            };

            _audit.Add("HEALTH", $"Santé matérielle vérifiée : {report.Disks.Count} disque(s), {report.Crashes.Count} alerte(s) pilote(s) sur 30 jours.", "ROOT\\Microsoft\\Windows\\Storage + Windows EventLog (System)");
            return report;
        });
    }

    private static List<DiskHealthInfo> ReadDiskHealth()
    {
        var disks = new List<DiskHealthInfo>();

        // 1. Primary: Modern Windows Storage WMI (works great for NVMe & SATA SSDs)
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");
            scope.Connect();

            var relByDeviceId = new Dictionary<string, (int? Wear, int? Temp, long? Hours, long ReadErr, long WriteErr)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using var relSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, Wear, Temperature, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal FROM MSFT_StorageReliabilityCounter"));
                foreach (ManagementObject r in relSearcher.Get())
                {
                    var id = r["DeviceId"]?.ToString() ?? "";
                    if (string.IsNullOrEmpty(id)) continue;
                    int? wear = r["Wear"] != null && int.TryParse(r["Wear"].ToString(), out var w) ? w : null;
                    int? temp = r["Temperature"] != null && int.TryParse(r["Temperature"].ToString(), out var t) && t > 0 && t < 120 ? t : null;
                    long? hrs = r["PowerOnHours"] != null && long.TryParse(r["PowerOnHours"].ToString(), out var h) && h > 0 ? h : null;
                    long rErr = r["ReadErrorsTotal"] != null && long.TryParse(r["ReadErrorsTotal"].ToString(), out var re) ? re : 0;
                    long wErr = r["WriteErrorsTotal"] != null && long.TryParse(r["WriteErrorsTotal"].ToString(), out var we) ? we : 0;
                    relByDeviceId[id] = (wear, temp, hrs, rErr, wErr);
                }
            }
            catch { }

            using var diskSearcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, FriendlyName, MediaType, BusType, Size, HealthStatus FROM MSFT_PhysicalDisk"));
            foreach (ManagementObject o in diskSearcher.Get())
            {
                var devId = o["DeviceId"]?.ToString() ?? "";
                var model = o["FriendlyName"]?.ToString()?.Trim() ?? "Disque";
                long sizeBytes = o["Size"] != null && long.TryParse(o["Size"].ToString(), out var sz) ? sz : 0;
                int mediaCode = o["MediaType"] != null && int.TryParse(o["MediaType"].ToString(), out var mc) ? mc : 0;
                int busCode = o["BusType"] != null && int.TryParse(o["BusType"].ToString(), out var bc) ? bc : 0;
                int healthCode = o["HealthStatus"] != null && int.TryParse(o["HealthStatus"].ToString(), out var hc) ? hc : 0;

                string mediaType = busCode == 17 ? "SSD NVMe" : mediaCode switch
                {
                    4 => "SSD",
                    3 => "Disque dur (HDD)",
                    5 => "SCM",
                    _ => model.Contains("NVMe", StringComparison.OrdinalIgnoreCase) || model.Contains("SSD", StringComparison.OrdinalIgnoreCase) ? "SSD" : "Disque"
                };

                string healthFr = healthCode switch
                {
                    0 => "Sain",
                    1 => "Attention",
                    2 => "Critique",
                    _ => "Sain"
                };

                int? remainingLife = null;
                int? tempC = null;
                long? hours = null;
                long readErr = 0, writeErr = 0;

                if (relByDeviceId.TryGetValue(devId, out var rel))
                {
                    if (rel.Wear.HasValue && rel.Wear.Value >= 0 && rel.Wear.Value <= 100)
                        remainingLife = Math.Clamp(100 - rel.Wear.Value, 0, 100);
                    tempC = rel.Temp;
                    hours = rel.Hours;
                    readErr = rel.ReadErr;
                    writeErr = rel.WriteErr;
                }

                disks.Add(new DiskHealthInfo
                {
                    Model = model,
                    SimpleName = SimplifyDiskName(model, mediaType),
                    MediaType = mediaType,
                    SizeFormatted = FormatDiskSize(sizeBytes),
                    HealthStatus = healthFr,
                    IsHealthy = healthCode == 0,
                    RemainingLifePercent = remainingLife,
                    TemperatureC = tempC,
                    PowerOnHours = hours,
                    ReadErrors = readErr,
                    WriteErrors = writeErr
                });
            }
        }
        catch { }

        // 2. Fallback: Win32_DiskDrive if Storage WMI returned empty
        if (disks.Count == 0)
        {
            try
            {
                using var s = new ManagementObjectSearcher("SELECT Model, Size, Status FROM Win32_DiskDrive");
                foreach (ManagementObject o in s.Get())
                {
                    var model = o["Model"]?.ToString()?.Trim() ?? "Disque";
                    long sz = o["Size"] != null && long.TryParse(o["Size"].ToString(), out var b) ? b : 0;
                    var st = o["Status"]?.ToString()?.Trim() ?? "OK";
                    disks.Add(new DiskHealthInfo
                    {
                        Model = model,
                        SimpleName = SimplifyDiskName(model, "SSD"),
                        MediaType = "Disque interne",
                        SizeFormatted = FormatDiskSize(sz),
                        HealthStatus = st.Equals("OK", StringComparison.OrdinalIgnoreCase) ? "Sain" : st,
                        IsHealthy = st.Equals("OK", StringComparison.OrdinalIgnoreCase)
                    });
                }
            }
            catch { }
        }

        return disks;
    }

    private static BatteryHealthInfo? ReadBatteryHealth()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT EstimatedChargeRemaining, BatteryStatus FROM Win32_Battery");
            foreach (ManagementObject o in s.Get())
            {
                int charge = o["EstimatedChargeRemaining"] != null && int.TryParse(o["EstimatedChargeRemaining"].ToString(), out var c) ? c : 100;
                int st = o["BatteryStatus"] != null && int.TryParse(o["BatteryStatus"].ToString(), out var bs) ? bs : 2;
                int? healthPct = null;

                try
                {
                    var wmiScope = new ManagementScope(@"\\.\root\WMI");
                    wmiScope.Connect();
                    long design = 0, full = 0;
                    using (var sd = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT DesignedCapacity FROM BatteryStaticData")))
                        foreach (ManagementObject b in sd.Get()) { if (b["DesignedCapacity"] != null) long.TryParse(b["DesignedCapacity"].ToString(), out design); break; }
                    using (var fc = new ManagementObjectSearcher(wmiScope, new ObjectQuery("SELECT FullChargedCapacity FROM BatteryFullChargedCapacity")))
                        foreach (ManagementObject b in fc.Get()) { if (b["FullChargedCapacity"] != null) long.TryParse(b["FullChargedCapacity"].ToString(), out full); break; }
                    if (design > 0 && full > 0)
                        healthPct = Math.Clamp((int)Math.Round(100.0 * full / design), 1, 100);
                }
                catch { }

                return new BatteryHealthInfo
                {
                    HasBattery = true,
                    ChargePercent = charge,
                    HealthPercent = healthPct,
                    Status = st == 2 ? "Branché sur secteur" : "Sur batterie"
                };
            }
        }
        catch { }
        return null;
    }

    private static List<DriverCrashEvent> ReadDriverCrashes(out int dumpCount)
    {
        dumpCount = 0;
        var events = new List<DriverCrashEvent>();

        // Count real Windows BSOD Minidumps
        try
        {
            var dumpDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            if (Directory.Exists(dumpDir))
                dumpCount = Directory.GetFiles(dumpDir, "*.dmp").Length;
        }
        catch { }

        // Read last 30 days of System Event Log for driver-related incidents (Display TDR, BugCheck, WHEA, Kernel-Power)
        try
        {
            const string queryStr =
                "*[System[TimeCreated[timediff(@SystemTime) <= 2592000000] and (" +
                "(Provider[@Name='Display'] and EventID=4101) or " +
                "(Provider[@Name='Microsoft-Windows-WER-SystemErrorReporting'] and EventID=1001) or " +
                "(Provider[@Name='BugCheck'] and EventID=1001) or " +
                "(Provider[@Name='Microsoft-Windows-WHEA-Logger'] and (EventID=18 or EventID=19)) or " +
                "(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=41)" +
                ")]]";

            var query = new EventLogQuery("System", PathType.LogName, queryStr) { ReverseDirection = true };
            using var reader = new EventLogReader(query);

            int safetyLimit = 0;
            while (safetyLimit++ < 12)
            {
                using var rec = reader.ReadEvent();
                if (rec == null) break;

                var provider = rec.ProviderName ?? "";
                var id = rec.Id;
                var when = rec.TimeCreated?.ToString("dd MMM yyyy · HH:mm", new System.Globalization.CultureInfo("fr-FR")) ?? "Récent";
                string rawMsg = "";
                try { rawMsg = rec.FormatDescription() ?? ""; } catch { }
                if (string.IsNullOrWhiteSpace(rawMsg) && rec.Properties.Count > 0)
                    rawMsg = string.Join(" · ", rec.Properties.Take(3).Select(p => p.Value?.ToString() ?? ""));

                if (provider.Equals("Display", StringComparison.OrdinalIgnoreCase) && id == 4101)
                {
                    string drvName = rawMsg.Contains("nvlddmkm", StringComparison.OrdinalIgnoreCase) ? "Pilote NVIDIA (nvlddmkm)" :
                                     rawMsg.Contains("amdkmdag", StringComparison.OrdinalIgnoreCase) || rawMsg.Contains("amduw23g", StringComparison.OrdinalIgnoreCase) ? "Pilote AMD Radeon (amdkmdag)" :
                                     rawMsg.Contains("igfx", StringComparison.OrdinalIgnoreCase) ? "Pilote Intel Graphics" : "Pilote graphique";
                    events.Add(new DriverCrashEvent
                    {
                        Timestamp = when,
                        Title = "Redémarrage du pilote graphique (TDR)",
                        SuspectedDriver = drvName,
                        SuspectedCategory = "gpu",
                        Severity = "warn",
                        SummaryFr = $"Le pilote de ta carte graphique ({drvName}) a cessé de répondre un instant et Windows l'a redémarré automatiquement. Si ça arrive souvent, essaie une version plus récente ou reviens à une version antérieure stable.",
                        RawDetail = rawMsg.Length > 180 ? rawMsg[..180] + "…" : rawMsg
                    });
                }
                else if (id == 1001)
                {
                    events.Add(new DriverCrashEvent
                    {
                        Timestamp = when,
                        Title = "Écran bleu Windows (BSOD)",
                        SuspectedDriver = "Pilote noyau / matériel",
                        SuspectedCategory = "gpu",
                        Severity = "error",
                        SummaryFr = "Windows a enregistré un redémarrage suite à une erreur critique (écran bleu). Vérifie en priorité tes pilotes Carte graphique et Carte mère / Chipset.",
                        RawDetail = rawMsg.Length > 180 ? rawMsg[..180] + "…" : rawMsg
                    });
                }
                else if (provider.Contains("WHEA", StringComparison.OrdinalIgnoreCase))
                {
                    events.Add(new DriverCrashEvent
                    {
                        Timestamp = when,
                        Title = "Alerte matérielle processeur / bus (WHEA)",
                        SuspectedDriver = "Processeur / Chipset",
                        SuspectedCategory = "cpu",
                        Severity = "warn",
                        SummaryFr = "Windows a détecté une erreur matérielle corrigée ou critique (souvent liée à un profil XMP/EXPO instable, un overclocking ou un chipset ancien).",
                        RawDetail = rawMsg.Length > 180 ? rawMsg[..180] + "…" : rawMsg
                    });
                }
                else if (provider.Contains("Kernel-Power", StringComparison.OrdinalIgnoreCase) && id == 41)
                {
                    events.Add(new DriverCrashEvent
                    {
                        Timestamp = when,
                        Title = "Arrêt inattendu du PC (Kernel-Power 41)",
                        SuspectedDriver = "Alimentation ou crash système",
                        SuspectedCategory = "mb",
                        Severity = "warn",
                        SummaryFr = "Le PC s'est éteint ou a redémarré brutalement sans arrêt propre (coupure de courant, bouton reset, ou plantage pilote).",
                        RawDetail = "Event ID 41 · Microsoft-Windows-Kernel-Power"
                    });
                }
            }
        }
        catch { }

        return events;
    }

    private static string BuildShareableConfig(SystemScanResult? scan)
    {
        if (scan == null) return "Lance un scan DRIVR pour générer ta fiche PC.";
        var sp = scan.Specs;
        var sb = new StringBuilder();
        sb.AppendLine("=== Ma Config PC (générée localement par DRIVR v1.3) ===");
        sb.AppendLine($"• Système       : {scan.OsName} ({scan.OsVersion})");
        sb.AppendLine($"• Processeur    : {sp.CpuName} ({sp.CpuMeta})");
        sb.AppendLine($"• Carte graph.  : {sp.GpuName}");
        sb.AppendLine($"• Mémoire RAM   : {sp.RamHeadline} ({sp.RamMeta})");
        sb.AppendLine($"• Carte mère    : {sp.Motherboard} (BIOS {sp.BiosVersion})");
        sb.AppendLine($"• Stockage      : {sp.StorageHeadline} ({sp.StorageMeta})");
        sb.AppendLine($"• Réseau        : {sp.NetworkName}");
        var gpuDrv = scan.Drivers.FirstOrDefault(d => d.CategoryKey == "gpu");
        if (gpuDrv != null)
            sb.AppendLine($"• Pilote GPU    : {gpuDrv.InstalledFriendlyVersion ?? gpuDrv.DriverVersion} ({gpuDrv.DriverDate})");
        return sb.ToString().TrimEnd();
    }

    private static string SimplifyDiskName(string model, string mediaType)
    {
        var n = model.ToLowerInvariant();
        if (n.Contains("crucial") || n.Contains("ct1000") || n.Contains("ct2000") || n.Contains("ct500")) return $"SSD Crucial ({mediaType})";
        if (n.Contains("samsung")) return $"SSD Samsung ({mediaType})";
        if (n.Contains("wd") || n.Contains("western")) return $"SSD Western Digital ({mediaType})";
        if (n.Contains("kingston")) return $"SSD Kingston ({mediaType})";
        return $"Disque {mediaType}";
    }

    private static string FormatDiskSize(long bytes)
    {
        if (bytes <= 0) return "—";
        double gb = bytes / (1000.0 * 1000 * 1000);
        return gb >= 950 ? $"{Math.Round(gb / 1000.0, 1)} To" : $"{Math.Round(gb)} Go";
    }
}
