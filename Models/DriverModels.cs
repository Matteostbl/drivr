namespace DRIVR.Models;

public sealed class ScanProgressEvent
{
    public int Percent { get; set; }
    public string Stage { get; set; } = "";
    public string Detail { get; set; } = "";
}

public sealed class DownloadProgressEvent
{
    public string DriverId { get; set; } = "";
    public int Percent { get; set; }
    public double DownloadedMb { get; set; }
    public double TotalMb { get; set; }
    public double SpeedMbSec { get; set; }
    public string Stage { get; set; } = "";
    public bool Done { get; set; }
}

public sealed class SystemSpecs
{
    public string CpuName { get; set; } = "";
    public string CpuMeta { get; set; } = "";
    public string GpuName { get; set; } = "";
    public string RamHeadline { get; set; } = "";
    public string RamMeta { get; set; } = "";
    public List<RamStickInfo> RamSticks { get; set; } = new();
    public string Motherboard { get; set; } = "";
    public string BiosVersion { get; set; } = "";
    public string NetworkName { get; set; } = "";
    public string StorageHeadline { get; set; } = "";
    public string StorageMeta { get; set; } = "";
    public string AudioName { get; set; } = "";
}

public sealed class RamStickInfo
{
    public string Slot { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Capacity { get; set; } = "";
    public string Speed { get; set; } = "";
    public string PartNumber { get; set; } = "";
}

public sealed class SystemScanResult
{
    public string OsName { get; set; } = "Windows";
    public string OsVersion { get; set; } = "";
    public string MachineName { get; set; } = Environment.MachineName;
    public SystemSpecs Specs { get; set; } = new();
    public bool IsAdmin { get; set; }
    public string LastScanAt { get; set; } = "";
    public int TotalDrivers { get; set; }
    public int UpToDateCount { get; set; }
    public int UpdatesAvailableCount { get; set; }
    public int ErrorCount { get; set; }
    public int SignedPercent { get; set; } = 100;
    public int ObsoleteDriversCount { get; set; }
    public string DefaultBackupPath { get; set; } = "";
    public bool WindowsUpdateChecked { get; set; }
    public string? WindowsUpdateNote { get; set; }
    public List<CategorySummary> Categories { get; set; } = new();
    public List<DriverComponent> Drivers { get; set; } = new();
    public List<DriverStorePackage> DriverStorePackages { get; set; } = new();
    public List<AuditLogEntry> Logs { get; set; } = new();
}

public sealed class CategorySummary
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string PrimaryDeviceName { get; set; } = "";
    public string SimpleDeviceName { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string SimpleSubtitle { get; set; } = "";
    public string? AvailableVersion { get; set; }
    public int TotalCount { get; set; }
    public int UpdateCount { get; set; }
    public int ErrorCount { get; set; }
    public bool IsHardwareInfoOnly { get; set; }
}

public sealed class DriverComponent
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string SimpleName { get; set; } = "";
    public bool IsEssential { get; set; } = true;
    public string CategoryKey { get; set; } = "sys";
    public string CategoryLabel { get; set; } = "Système";
    public string DeviceClass { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string DriverProvider { get; set; } = "";
    public string HardwareId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string InfName { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public bool IsSigned { get; set; }
    public string Signer { get; set; } = "";
    public int ConfigErrorCode { get; set; }
    public string StatusText { get; set; } = "";
    public bool HasError => ConfigErrorCode != 0;

    // Plain-French explanation of what this driver does
    public string Explanation { get; set; } = "";

    // Update metadata
    public bool HasUpdate { get; set; }
    public string? UpdateId { get; set; }
    public string? AvailableVersion { get; set; }
    public string? AvailableTitle { get; set; }
    public string? AvailableDate { get; set; }
    public double? AvailableSizeMb { get; set; }
    public string UpdateSource { get; set; } = "Signé WHQL";

    // Transparent links & previous-driver archive
    public string CatalogSearchUrl { get; set; } = "";
    public string? OfficialVendorUrl { get; set; }
    public string? OfficialVendorLabel { get; set; }
    public string? PreviousVersionsUrl { get; set; }
    public string? PreviousVersionsLabel { get; set; }
    public string TransparentCommand { get; set; } = "";
    public List<DriverStorePackage> LocalOlderVersions { get; set; } = new();

    // Live Official GPU Vendor Check (NVIDIA Game Ready / AMD Adrenalin)
    public string? InstalledFriendlyVersion { get; set; }
    public bool HasVendorUpdate { get; set; }
    public string? LatestVendorVersion { get; set; }
    public string? LatestVendorDate { get; set; }
    public string? LatestVendorDownloadUrl { get; set; }
    public string? LatestVendorChannel { get; set; }
}

public sealed class SystemHealthReport
{
    public List<DiskHealthInfo> Disks { get; set; } = new();
    public BatteryHealthInfo? Battery { get; set; }
    public List<DriverCrashEvent> Crashes { get; set; } = new();
    public int MinidumpCount { get; set; }
    public string ShareableSummary { get; set; } = "";
    public string ScannedAt { get; set; } = DateTime.Now.ToString("HH:mm:ss");
}

public sealed class DiskHealthInfo
{
    public string Model { get; set; } = "";
    public string SimpleName { get; set; } = "";
    public string MediaType { get; set; } = "SSD";
    public string SizeFormatted { get; set; } = "";
    public string HealthStatus { get; set; } = "Sain";
    public bool IsHealthy { get; set; } = true;
    public int? RemainingLifePercent { get; set; }
    public int? TemperatureC { get; set; }
    public long? PowerOnHours { get; set; }
    public long ReadErrors { get; set; }
    public long WriteErrors { get; set; }
}

public sealed class BatteryHealthInfo
{
    public bool HasBattery { get; set; }
    public int ChargePercent { get; set; }
    public int? HealthPercent { get; set; }
    public string Status { get; set; } = "";
}

public sealed class DriverCrashEvent
{
    public string Timestamp { get; set; } = "";
    public string Title { get; set; } = "";
    public string SuspectedDriver { get; set; } = "";
    public string? SuspectedCategory { get; set; }
    public string SummaryFr { get; set; } = "";
    public string Severity { get; set; } = "warn"; // "error" | "warn"
    public string RawDetail { get; set; } = "";
}

public sealed class WingetScanResult
{
    public bool WingetAvailable { get; set; } = true;
    public string StatusNote { get; set; } = "";
    public List<WingetAppUpdate> Updates { get; set; } = new();
}

public sealed class WingetAppUpdate
{
    public string Name { get; set; } = "";
    public string PackageId { get; set; } = "";
    public string InstalledVersion { get; set; } = "";
    public string AvailableVersion { get; set; } = "";
    public string Source { get; set; } = "winget";
}

public sealed class DriverStorePackage
{
    public string PublishedName { get; set; } = "";   // e.g. oem42.inf
    public string OriginalName { get; set; } = "";    // e.g. u0409812.inf
    public string Provider { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string Version { get; set; } = "";
    public string Date { get; set; } = "";
    public bool IsActive { get; set; }
    public bool IsSuperseded { get; set; }
    public long SizeBytes { get; set; }
    public string SizeFormatted { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class CatalogEntry
{
    public string UpdateId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Products { get; set; } = "";
    public string Classification { get; set; } = "";
    public string LastUpdated { get; set; } = "";
    public string Version { get; set; } = "";
    public string Size { get; set; } = "";
    public string DetailsUrl { get; set; } = "";
    public bool IsOlderThanCurrent { get; set; }
}

public sealed class CleanerScanResult
{
    public List<CleanerCategory> Categories { get; set; } = new();
    public List<DriverStorePackage> ObsoleteDrivers { get; set; } = new();
    public long TotalReclaimableBytes { get; set; }
    public string TotalReclaimableFormatted { get; set; } = "0 Mo";
    public string ObsoleteDriversSizeFormatted { get; set; } = "0 Mo";
}

public sealed class CleanerCategory
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string PathDisplay { get; set; } = "";
    public long SizeBytes { get; set; }
    public string SizeFormatted { get; set; } = "0 Mo";
    public int FileCount { get; set; }
    public long LockedBytes { get; set; }
    public string LockedSizeFormatted { get; set; } = "0 Mo";
    public int LockedFileCount { get; set; }
    public bool RequiresAdmin { get; set; }
    public bool SafeByDefault { get; set; } = true;
}

public sealed class AuditLogEntry
{
    public string Timestamp { get; set; } = DateTime.Now.ToString("HH:mm:ss");
    public string Tag { get; set; } = "INFO";
    public string Message { get; set; } = "";
    public string? Command { get; set; }
}

public sealed class OperationResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = "";
    public string? Details { get; set; }
    public string? Command { get; set; }
    public bool RebootRequired { get; set; }
    public List<AuditLogEntry> Logs { get; set; } = new();
}

public sealed class OptimizationScanResult
{
    public bool IsAdmin { get; set; }
    public string ActivePowerPlanName { get; set; } = "Usage normal";
    public string ActivePowerPlanGuid { get; set; } = "";
    public int ScorePercent { get; set; }
    public int AppliedCount { get; set; }
    public int TotalCount { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
    public int RamUsagePercent { get; set; }
    public List<OptimizationTweak> Tweaks { get; set; } = new();
    public List<StartupAppItem> StartupApps { get; set; } = new();
}

public sealed class OptimizationTweak
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "cpu";        // "gpu" | "cpu" | "latency"
    public string CategoryLabel { get; set; } = "";
    public string Impact { get; set; } = "Élevé";        // "Élevé" | "Moyen" | "Latence"
    public string DescriptionSimple { get; set; } = "";
    public string TechnicalDetail { get; set; } = "";
    public bool IsEnabled { get; set; }
    public bool RequiresAdmin { get; set; }
    public bool RequiresReboot { get; set; }
}

public sealed class StartupAppItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Command { get; set; } = "";
    public string Scope { get; set; } = "Utilisateur";
    public bool IsEnabled { get; set; } = true;
    public bool RequiresAdmin { get; set; }
}
