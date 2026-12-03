using System.Globalization;
using System.Management;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using DRIVR.Models;

namespace DRIVR.Services;

public sealed class HardwareScannerService
{
    private readonly AuditLogService _audit;

    public HardwareScannerService(AuditLogService audit)
    {
        _audit = audit;
    }

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    public SystemScanResult ScanLocalHardware(Action<ScanProgressEvent>? onProgress = null)
    {
        void Report(int pct, string stage, string detail) =>
            onProgress?.Invoke(new ScanProgressEvent { Percent = pct, Stage = stage, Detail = detail });

        Report(8, "Initialisation du scan", "Lecture des informations système Windows...");

        var result = new SystemScanResult
        {
            IsAdmin = IsRunningAsAdministrator(),
            MachineName = Environment.MachineName,
            LastScanAt = DateTime.Now.ToString("HH:mm:ss"),
            DefaultBackupPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                $"DRIVR_Backup_{DateTime.Now:yyyy-MM-dd}"
            )
        };

        // 1. OS Info
        try
        {
            using var osSearcher = new ManagementObjectSearcher("SELECT Caption, BuildNumber FROM Win32_OperatingSystem");
            foreach (ManagementObject obj in osSearcher.Get())
            {
                var caption = (obj["Caption"]?.ToString() ?? "Windows").Replace("Microsoft ", "").Trim();
                var build = obj["BuildNumber"]?.ToString() ?? "";
                result.OsName = caption;
                result.OsVersion = string.IsNullOrWhiteSpace(build) ? "" : $"Build {build}";
                break;
            }
        }
        catch { }

        // 2. Real Human-Readable Hardware Specs (CPU, RAM, Motherboard, GPU, Storage, Network)
        Report(20, "Détection des composants principaux", "Lecture Processeur, Carte graphique, RAM et Carte mère...");
        ReadRealSystemSpecs(result.Specs);

        // 3. PnP Entity Error Codes
        Report(35, "Vérification de l'état matériel", "Contrôle des périphériques Windows (Win32_PnPEntity)...");
        var errorByDeviceId = new Dictionary<string, (int Code, string Name, string HardwareId, string Manufacturer, string Class)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var pnpSearcher = new ManagementObjectSearcher(
                "SELECT DeviceID, Name, ConfigManagerErrorCode, HardwareID, Manufacturer, PNPClass FROM Win32_PnPEntity"
            );
            foreach (ManagementObject obj in pnpSearcher.Get())
            {
                var devId = obj["DeviceID"]?.ToString();
                if (string.IsNullOrWhiteSpace(devId)) continue;

                int errCode = 0;
                if (obj["ConfigManagerErrorCode"] != null)
                    int.TryParse(obj["ConfigManagerErrorCode"].ToString(), out errCode);

                string hwid = "";
                if (obj["HardwareID"] is string[] hwids && hwids.Length > 0)
                    hwid = PickBestHardwareId(hwids);

                errorByDeviceId[devId] = (
                    errCode,
                    obj["Name"]?.ToString()?.Trim() ?? "",
                    hwid,
                    obj["Manufacturer"]?.ToString()?.Trim() ?? "",
                    obj["PNPClass"]?.ToString()?.Trim() ?? ""
                );
            }
        }
        catch (Exception ex)
        {
            _audit.Add("WARN", $"Lecture partielle Win32_PnPEntity : {ex.Message}");
        }

        // 4. Signed Drivers via Win32_PnPSignedDriver
        Report(52, "Analyse des pilotes installés", "Inventaire des versions, dates et signatures WHQL...");
        var drivers = new List<DriverComponent>();
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var activeInfNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var drvSearcher = new ManagementObjectSearcher(
                "SELECT DeviceID, DeviceName, FriendlyName, DeviceClass, Manufacturer, DriverProviderName, DriverVersion, DriverDate, HardWareID, InfName, IsSigned, Signer FROM Win32_PnPSignedDriver"
            );

            foreach (ManagementObject obj in drvSearcher.Get())
            {
                var devId = obj["DeviceID"]?.ToString()?.Trim() ?? "";
                var rawName = obj["FriendlyName"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(rawName))
                    rawName = obj["DeviceName"]?.ToString()?.Trim() ?? "";

                var infName = obj["InfName"]?.ToString()?.Trim() ?? "";
                if (!string.IsNullOrWhiteSpace(infName))
                    activeInfNames.Add(infName);

                if (string.IsNullOrWhiteSpace(rawName) || string.IsNullOrWhiteSpace(devId))
                    continue;

                var deviceClass = obj["DeviceClass"]?.ToString()?.Trim() ?? "";
                var provider = obj["DriverProviderName"]?.ToString()?.Trim() ?? "";
                var manufacturer = obj["Manufacturer"]?.ToString()?.Trim() ?? provider;
                var version = obj["DriverVersion"]?.ToString()?.Trim() ?? "";
                var hwid = obj["HardWareID"]?.ToString()?.Trim() ?? "";

                if (string.IsNullOrWhiteSpace(hwid) && errorByDeviceId.TryGetValue(devId, out var pnpMatch))
                    hwid = pnpMatch.HardwareId;

                int errCode = errorByDeviceId.TryGetValue(devId, out var errTuple) ? errTuple.Code : 0;
                if (errCode == 0 && IsNoisyInternalDevice(rawName, deviceClass, devId))
                    continue;

                var dedupeKey = $"{rawName}|{version}|{deviceClass}";
                if (!seenDevices.Add(dedupeKey))
                    continue;

                var (catKey, catLabel) = ClassifyComponent(rawName, deviceClass, hwid, manufacturer);
                bool isSigned = obj["IsSigned"] is bool b && b;
                var signer = obj["Signer"]?.ToString()?.Trim() ?? (isSigned ? "Microsoft Windows Hardware Compatibility" : "Non signé");
                var dateFormatted = FormatWmiDate(obj["DriverDate"]?.ToString());

                var (vendorUrl, vendorLabel, prevUrl, prevLabel) = ResolveOfficialVendor(rawName, manufacturer, provider, catKey, result.Specs.Motherboard);
                var cleanSearchId = SimplifyHardwareIdForCatalog(hwid, rawName);

                drivers.Add(new DriverComponent
                {
                    Id = MakeStableId(devId + "|" + rawName),
                    Name = PrettifyDeviceName(rawName, catKey),
                    SimpleName = BuildSimpleName(rawName, catKey),
                    IsEssential = IsEssentialForCasual(rawName, catKey, errCode),
                    CategoryKey = catKey,
                    CategoryLabel = catLabel,
                    DeviceClass = deviceClass,
                    Manufacturer = string.IsNullOrWhiteSpace(manufacturer) ? "Standard" : manufacturer,
                    DriverProvider = string.IsNullOrWhiteSpace(provider) ? manufacturer : provider,
                    HardwareId = string.IsNullOrWhiteSpace(hwid) ? devId : hwid,
                    DeviceId = devId,
                    InfName = string.IsNullOrWhiteSpace(infName) ? "N/A" : infName,
                    DriverVersion = string.IsNullOrWhiteSpace(version) ? "—" : version,
                    DriverDate = dateFormatted,
                    IsSigned = isSigned,
                    Signer = signer,
                    ConfigErrorCode = errCode,
                    StatusText = FormatWindowsErrorCode(errCode),
                    Explanation = BuildFrenchExplanation(rawName, catKey, manufacturer),
                    UpdateSource = isSigned ? "Signé WHQL" : "Non signé",
                    CatalogSearchUrl = $"https://www.catalog.update.microsoft.com/Search.aspx?q={Uri.EscapeDataString(cleanSearchId)}",
                    OfficialVendorUrl = vendorUrl,
                    OfficialVendorLabel = vendorLabel,
                    PreviousVersionsUrl = prevUrl,
                    PreviousVersionsLabel = prevLabel,
                    TransparentCommand = string.IsNullOrWhiteSpace(infName)
                        ? "pnputil /enum-drivers"
                        : $"pnputil /export-driver {infName} \"{result.DefaultBackupPath}\""
                });
            }
        }
        catch (Exception ex)
        {
            _audit.Add("ERROR", $"Erreur scan WMI : {ex.Message}");
        }

        // 5. Missing drivers (Error Code != 0 with no signed driver entry)
        foreach (var kvp in errorByDeviceId)
        {
            if (kvp.Value.Code == 0) continue;
            if (drivers.Any(d => d.DeviceId.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase))) continue;

            var name = string.IsNullOrWhiteSpace(kvp.Value.Name) ? "Périphérique inconnu (pilote manquant)" : kvp.Value.Name;
            var (catKey, catLabel) = ClassifyComponent(name, kvp.Value.Class, kvp.Value.HardwareId, kvp.Value.Manufacturer);
            var cleanSearchId = SimplifyHardwareIdForCatalog(kvp.Value.HardwareId, name);

            drivers.Add(new DriverComponent
            {
                Id = MakeStableId(kvp.Key),
                Name = name,
                SimpleName = BuildSimpleName(name, catKey),
                IsEssential = true,
                CategoryKey = catKey,
                CategoryLabel = catLabel,
                DeviceClass = kvp.Value.Class,
                Manufacturer = string.IsNullOrWhiteSpace(kvp.Value.Manufacturer) ? "Inconnu" : kvp.Value.Manufacturer,
                DriverProvider = "Aucun pilote installé",
                HardwareId = string.IsNullOrWhiteSpace(kvp.Value.HardwareId) ? kvp.Key : kvp.Value.HardwareId,
                DeviceId = kvp.Key,
                InfName = "Manquant",
                DriverVersion = "Non installé",
                DriverDate = "—",
                IsSigned = false,
                Signer = "Aucun",
                ConfigErrorCode = kvp.Value.Code,
                StatusText = FormatWindowsErrorCode(kvp.Value.Code),
                Explanation = "Ce périphérique n'a actuellement aucun pilote fonctionnel installé dans Windows. Utilise la recherche Microsoft Catalog avec son Hardware ID pour trouver le pilote officiel.",
                UpdateSource = "Pilote manquant",
                CatalogSearchUrl = $"https://www.catalog.update.microsoft.com/Search.aspx?q={Uri.EscapeDataString(cleanSearchId)}",
                TransparentCommand = "pnputil /scan-devices"
            });
        }

        // 6. Inspect DriverStore for older/previous versions (for Rollback & Obsolete Cleaner!)
        Report(68, "Inspection du Driver Store", "Recherche d'anciennes versions locales et pilotes inutilisés...");
        var storePackages = SystemCleanerService.EnumerateDriverStorePackages(activeInfNames);
        result.DriverStorePackages = storePackages;
        result.ObsoleteDriversCount = storePackages.Count(p => !p.IsActive && p.IsSuperseded);

        // Attach matching local older DriverStore packages to each driver for 1-click Rollback
        foreach (var d in drivers)
        {
            d.LocalOlderVersions = storePackages
                .Where(p => !p.IsActive &&
                            (p.ClassName.Equals(d.DeviceClass, StringComparison.OrdinalIgnoreCase) ||
                             (!string.IsNullOrWhiteSpace(d.DriverProvider) && p.Provider.Equals(d.DriverProvider, StringComparison.OrdinalIgnoreCase) && p.ClassName.Equals(d.DeviceClass, StringComparison.OrdinalIgnoreCase))))
                .Take(5)
                .ToList();
        }

        result.Drivers = SortDrivers(drivers);
        ComputeStatsAndCategories(result);

        _audit.Add(
            "WMI_SCAN",
            $"{result.TotalDrivers} pilotes pertinents analysés ({result.ObsoleteDriversCount} ancien(s) paquet(s) inutilisé(s) dans Driver Store)",
            "SELECT * FROM Win32_PnPSignedDriver + pnputil /enum-drivers"
        );

        result.Logs = _audit.GetAll();
        return result;
    }

    private static void ReadRealSystemSpecs(SystemSpecs specs)
    {
        // CPU
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");
            foreach (ManagementObject o in s.Get())
            {
                specs.CpuName = o["Name"]?.ToString()?.Trim() ?? "Processeur";
                var cores = o["NumberOfCores"]?.ToString() ?? "";
                var threads = o["NumberOfLogicalProcessors"]?.ToString() ?? "";
                specs.CpuMeta = (!string.IsNullOrEmpty(cores) && !string.IsNullOrEmpty(threads))
                    ? $"{cores} cœurs · {threads} threads"
                    : "Processeur système";
                break;
            }
        }
        catch { }

        // GPU (strictly prefer dedicated GPU like NVIDIA GeForce RTX/GTX or AMD Radeon RX over integrated iGPU)
        try
        {
            var gpus = new List<(string Name, int Score)>();
            using var s = new ManagementObjectSearcher("SELECT Name, AdapterRAM, PNPDeviceID FROM Win32_VideoController");
            foreach (ManagementObject o in s.Get())
            {
                var n = o["Name"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(n)) continue;
                var pnp = o["PNPDeviceID"]?.ToString() ?? "";
                int score = ScoreGpuName(n, pnp);
                if (score <= -50) continue;
                if (o["AdapterRAM"] != null && ulong.TryParse(o["AdapterRAM"].ToString(), out var ram) && ram >= 2UL * 1024 * 1024 * 1024)
                    score += 15;
                gpus.Add((n, score));
            }
            specs.GpuName = gpus
                .OrderByDescending(g => g.Score)
                .Select(g => g.Name)
                .FirstOrDefault()
                ?? "Carte graphique";
        }
        catch { }

        // RAM
        try
        {
            long totalBytes = 0;
            uint maxSpeed = 0;
            int count = 0;
            using var s = new ManagementObjectSearcher("SELECT Capacity, Speed, Manufacturer, PartNumber, DeviceLocator FROM Win32_PhysicalMemory");
            foreach (ManagementObject o in s.Get())
            {
                long cap = 0;
                if (o["Capacity"] != null) long.TryParse(o["Capacity"].ToString(), out cap);
                uint spd = 0;
                if (o["Speed"] != null) uint.TryParse(o["Speed"].ToString(), out spd);

                totalBytes += cap;
                if (spd > maxSpeed) maxSpeed = spd;
                count++;

                specs.RamSticks.Add(new RamStickInfo
                {
                    Slot = o["DeviceLocator"]?.ToString()?.Trim() ?? $"Slot {count}",
                    Manufacturer = o["Manufacturer"]?.ToString()?.Trim() ?? "Mémoire",
                    Capacity = cap > 0 ? $"{Math.Round(cap / (1024.0 * 1024 * 1024))} Go" : "—",
                    Speed = spd > 0 ? $"{spd} MHz" : "—",
                    PartNumber = o["PartNumber"]?.ToString()?.Trim() ?? ""
                });
            }

            if (totalBytes > 0)
            {
                var gb = Math.Round(totalBytes / (1024.0 * 1024 * 1024));
                specs.RamHeadline = $"{gb} Go RAM";
                specs.RamMeta = maxSpeed > 0
                    ? $"{count} barrette{(count > 1 ? "s" : "")} · {maxSpeed} MHz"
                    : $"{count} barrette{(count > 1 ? "s" : "")} installée{(count > 1 ? "s" : "")}";
            }
            else
            {
                specs.RamHeadline = "Mémoire vive";
                specs.RamMeta = "Gérée par le Chipset";
            }
        }
        catch { }

        // Motherboard & BIOS
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            foreach (ManagementObject o in s.Get())
            {
                var mfr = o["Manufacturer"]?.ToString()?.Trim() ?? "";
                var prod = o["Product"]?.ToString()?.Trim() ?? "";
                specs.Motherboard = $"{mfr} {prod}".Trim();
                break;
            }
            using var bs = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
            foreach (ManagementObject o in bs.Get())
            {
                specs.BiosVersion = o["SMBIOSBIOSVersion"]?.ToString()?.Trim() ?? "";
                break;
            }
        }
        catch { }

        // Physical Network Adapter (rank real Wi-Fi & GbE Ethernet above Bluetooth/VPN/Virtual)
        try
        {
            var nics = new List<(string Name, int Score)>();
            using var s = new ManagementObjectSearcher("SELECT Name, PhysicalAdapter FROM Win32_NetworkAdapter WHERE PhysicalAdapter = True");
            foreach (ManagementObject o in s.Get())
            {
                var n = o["Name"]?.ToString()?.Trim();
                if (string.IsNullOrWhiteSpace(n)) continue;
                int score = ScoreNetworkName(n);
                if (score < 0) continue;
                nics.Add((n, score));
            }
            specs.NetworkName = nics
                .OrderByDescending(n => n.Score)
                .Select(n => n.Name)
                .FirstOrDefault()
                ?? "Adaptateur réseau";
        }
        catch { }

        // Storage SSD / NVMe (rank NVMe & SSD above USB/Virtual/HDD)
        try
        {
            var drives = new List<(string Model, double Gb, int Score)>();
            using var s = new ManagementObjectSearcher("SELECT Model, Size, InterfaceType FROM Win32_DiskDrive");
            foreach (ManagementObject o in s.Get())
            {
                var model = o["Model"]?.ToString()?.Trim() ?? "";
                var iface = o["InterfaceType"]?.ToString()?.Trim() ?? "";
                long sz = 0;
                if (o["Size"] != null) long.TryParse(o["Size"].ToString(), out sz);
                if (!string.IsNullOrWhiteSpace(model))
                    drives.Add((PrettifyStorageModel(model), sz / (1000.0 * 1000 * 1000), ScoreStorageName(model, iface)));
            }
            if (drives.Count > 0)
            {
                var main = drives.OrderByDescending(d => d.Score).ThenByDescending(d => d.Gb).First();
                specs.StorageHeadline = main.Model;
                var capStr = main.Gb >= 950 ? $"{Math.Round(main.Gb / 1000.0, 1)} To" : $"{Math.Round(main.Gb)} Go";
                specs.StorageMeta = drives.Count > 1 ? $"{capStr} · {drives.Count} disques" : capStr;
            }
        }
        catch { }
    }

    public static void ComputeStatsAndCategories(SystemScanResult result)
    {
        result.Drivers = SortDrivers(result.Drivers);
        result.TotalDrivers = result.Drivers.Count;
        result.UpdatesAvailableCount = result.Drivers.Count(d => d.HasUpdate);
        result.ErrorCount = result.Drivers.Count(d => d.HasError);
        result.UpToDateCount = result.Drivers.Count(d => !d.HasUpdate && !d.HasError);

        int signedCount = result.Drivers.Count(d => d.IsSigned);
        result.SignedPercent = result.TotalDrivers == 0 ? 100 : (int)Math.Round(100.0 * signedCount / result.TotalDrivers);

        var sp = result.Specs;

        var gpuDrvs = result.Drivers.Where(d => d.CategoryKey == "gpu").ToList();
        var cpuDrvs = result.Drivers.Where(d => d.CategoryKey == "cpu").ToList();
        var mbDrvs  = result.Drivers.Where(d => d.CategoryKey == "mb").ToList();
        var netDrvs = result.Drivers.Where(d => d.CategoryKey == "net").ToList();
        var stoDrvs = result.Drivers.Where(d => d.CategoryKey == "sto").ToList();
        var audDrvs = result.Drivers.Where(d => d.CategoryKey == "aud").ToList();

        // Each category list is already sorted by relevance (dedicated GPU > iGPU, physical Wi-Fi/Ethernet > Bluetooth/VPN, etc.)
        var primaryGpu = gpuDrvs.FirstOrDefault();
        var primaryNet = netDrvs.FirstOrDefault();
        var primaryAud = audDrvs.FirstOrDefault();

        result.Categories = new List<CategorySummary>
        {
            new()
            {
                Key = "gpu",
                Label = "Carte graphique",
                PrimaryDeviceName = !string.IsNullOrWhiteSpace(sp.GpuName) ? sp.GpuName : (primaryGpu?.Name ?? "Carte graphique"),
                SimpleDeviceName = BuildSimpleName(!string.IsNullOrWhiteSpace(sp.GpuName) ? sp.GpuName : (primaryGpu?.Name ?? "Carte graphique"), "gpu"),
                Subtitle = primaryGpu != null ? $"Version {primaryGpu.DriverVersion}" : "Affichage & 3D",
                SimpleSubtitle = gpuDrvs.Any(d => d.HasUpdate) ? "Mise à jour disponible" : "Affichage & jeux · À jour",
                AvailableVersion = primaryGpu?.HasUpdate == true ? primaryGpu.AvailableVersion : null,
                TotalCount = gpuDrvs.Count,
                UpdateCount = gpuDrvs.Count(d => d.HasUpdate),
                ErrorCount = gpuDrvs.Count(d => d.HasError),
            },
            new()
            {
                Key = "cpu",
                Label = "Processeur",
                PrimaryDeviceName = !string.IsNullOrWhiteSpace(sp.CpuName) ? sp.CpuName : "Processeur",
                SimpleDeviceName = SimplifyCpuName(sp.CpuName),
                Subtitle = !string.IsNullOrWhiteSpace(sp.CpuMeta) ? sp.CpuMeta : $"{cpuDrvs.Count} pilote(s)",
                SimpleSubtitle = !string.IsNullOrWhiteSpace(sp.CpuMeta) ? sp.CpuMeta : "Puissance & calcul",
                AvailableVersion = cpuDrvs.FirstOrDefault(d => d.HasUpdate)?.AvailableVersion,
                TotalCount = cpuDrvs.Count,
                UpdateCount = cpuDrvs.Count(d => d.HasUpdate),
                ErrorCount = cpuDrvs.Count(d => d.HasError),
            },
            new()
            {
                Key = "ram",
                Label = "Mémoire RAM",
                PrimaryDeviceName = !string.IsNullOrWhiteSpace(sp.RamHeadline) ? sp.RamHeadline : "Mémoire RAM",
                SimpleDeviceName = !string.IsNullOrWhiteSpace(sp.RamHeadline) ? sp.RamHeadline : "Mémoire RAM",
                Subtitle = !string.IsNullOrWhiteSpace(sp.RamMeta) ? sp.RamMeta : "Gérée par le Chipset",
                SimpleSubtitle = "Aucun pilote requis",
                TotalCount = sp.RamSticks.Count,
                UpdateCount = 0,
                ErrorCount = 0,
                IsHardwareInfoOnly = true,
            },
            new()
            {
                Key = "mb",
                Label = "Carte mère & Chipset",
                PrimaryDeviceName = !string.IsNullOrWhiteSpace(sp.Motherboard) ? sp.Motherboard : "Carte mère",
                SimpleDeviceName = SimplifyMotherboardName(sp.Motherboard),
                Subtitle = !string.IsNullOrWhiteSpace(sp.BiosVersion) ? $"BIOS {sp.BiosVersion} · {mbDrvs.Count} pilotes" : $"{mbDrvs.Count} pilotes chipset",
                SimpleSubtitle = mbDrvs.Any(d => d.HasUpdate) ? "Mise à jour disponible" : "Système & stabilité",
                AvailableVersion = mbDrvs.FirstOrDefault(d => d.HasUpdate)?.AvailableVersion,
                TotalCount = mbDrvs.Count,
                UpdateCount = mbDrvs.Count(d => d.HasUpdate),
                ErrorCount = mbDrvs.Count(d => d.HasError),
            },
            new()
            {
                Key = "net",
                Label = "Réseau & Wi-Fi",
                PrimaryDeviceName = !string.IsNullOrWhiteSpace(sp.NetworkName) ? sp.NetworkName : (primaryNet?.Name ?? "Réseau"),
                SimpleDeviceName = BuildSimpleName(!string.IsNullOrWhiteSpace(sp.NetworkName) ? sp.NetworkName : (primaryNet?.Name ?? "Réseau"), "net"),
                Subtitle = primaryNet != null ? $"Version {primaryNet.DriverVersion}" : "Wi-Fi & Ethernet",
                SimpleSubtitle = netDrvs.Any(d => d.HasUpdate) ? "Mise à jour disponible" : "Internet & connexion",
                AvailableVersion = primaryNet?.HasUpdate == true ? primaryNet.AvailableVersion : null,
                TotalCount = netDrvs.Count,
                UpdateCount = netDrvs.Count(d => d.HasUpdate),
                ErrorCount = netDrvs.Count(d => d.HasError),
            },
            new()
            {
                Key = "sto",
                Label = "Stockage SSD",
                PrimaryDeviceName = !string.IsNullOrWhiteSpace(sp.StorageHeadline) ? sp.StorageHeadline : "Stockage NVMe / SSD",
                SimpleDeviceName = BuildSimpleName(!string.IsNullOrWhiteSpace(sp.StorageHeadline) ? sp.StorageHeadline : "Disque SSD", "sto"),
                Subtitle = !string.IsNullOrWhiteSpace(sp.StorageMeta) ? sp.StorageMeta : $"{stoDrvs.Count} contrôleur(s)",
                SimpleSubtitle = !string.IsNullOrWhiteSpace(sp.StorageMeta) ? sp.StorageMeta : "Disque rapide",
                AvailableVersion = stoDrvs.FirstOrDefault(d => d.HasUpdate)?.AvailableVersion,
                TotalCount = stoDrvs.Count,
                UpdateCount = stoDrvs.Count(d => d.HasUpdate),
                ErrorCount = stoDrvs.Count(d => d.HasError),
            },
            new()
            {
                Key = "aud",
                Label = "Audio & Son",
                PrimaryDeviceName = primaryAud?.Name ?? "Audio Windows",
                SimpleDeviceName = BuildSimpleName(primaryAud?.Name ?? "Audio Windows", "aud"),
                Subtitle = primaryAud != null ? $"Version {primaryAud.DriverVersion}" : "Sorties audio & micro",
                SimpleSubtitle = audDrvs.Any(d => d.HasUpdate) ? "Mise à jour disponible" : "Casque, enceintes & micro",
                AvailableVersion = primaryAud?.HasUpdate == true ? primaryAud.AvailableVersion : null,
                TotalCount = audDrvs.Count,
                UpdateCount = audDrvs.Count(d => d.HasUpdate),
                ErrorCount = audDrvs.Count(d => d.HasError),
            },
        };
    }

    private static List<DriverComponent> SortDrivers(List<DriverComponent> drivers)
    {
        static int CatRank(string k) => k switch
        {
            "gpu" => 0,
            "cpu" => 1,
            "mb" => 2,
            "net" => 3,
            "sto" => 4,
            "aud" => 5,
            "usb" => 6,
            _ => 7
        };

        return drivers
            .OrderByDescending(d => d.HasError)
            .ThenByDescending(d => d.HasUpdate)
            .ThenBy(d => CatRank(d.CategoryKey))
            .ThenByDescending(d => GetDriverRelevanceScore(d))
            .ThenByDescending(d => d.IsEssential)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int GetDriverRelevanceScore(DriverComponent d)
    {
        var name = d.Name ?? "";
        var hwid = d.HardwareId ?? "";
        var mfr  = d.Manufacturer ?? "";
        var low  = name.ToLowerInvariant();
        var mLow = mfr.ToLowerInvariant();

        return d.CategoryKey switch
        {
            "gpu" => ScoreGpuName(name, hwid),
            "cpu" => ScoreCpuDriver(low, mLow),
            "mb"  => ScoreMotherboardDriver(low, mLow),
            "net" => ScoreNetworkName(name),
            "sto" => ScoreStorageName(name, hwid),
            "aud" => ScoreAudioDriver(low, mLow),
            _     => d.IsEssential ? 20 : 0
        };
    }

    private static int ScoreGpuName(string name, string hwid)
    {
        var low = name.ToLowerInvariant();
        var hw  = (hwid ?? "").ToLowerInvariant();

        // Virtual / remote / basic display adapters go at the very bottom
        if (low.Contains("microsoft basic") || low.Contains("virtual") || low.Contains("parsec") ||
            low.Contains("indirect display") || low.Contains("spacedesk") || low.Contains("citrix") ||
            low.Contains("vmware") || low.Contains("meta ") || low.Contains("oculus") || low.Contains("luminon"))
            return -100;

        // Dedicated NVIDIA GeForce RTX / GTX / Quadro / RTX Ada / TITAN -> highest priority
        if (low.Contains("nvidia") || hw.Contains("ven_10de"))
        {
            if (low.Contains("rtx") || low.Contains("gtx") || low.Contains("geforce") || low.Contains("quadro") || low.Contains("titan"))
                return 140;
            return 115;
        }

        // Dedicated AMD Radeon RX / Radeon Pro / FirePro -> right beside NVIDIA
        if (low.Contains("radeon rx") || low.Contains("radeon(tm) rx") || low.Contains("radeon pro") || low.Contains("firepro"))
            return 135;

        // Dedicated Intel Arc
        if (low.Contains("intel") && low.Contains("arc"))
            return 125;

        // Integrated AMD Radeon(TM) Graphics / Vega / iGPU
        if (low.Contains("amd") || low.Contains("radeon") || hw.Contains("ven_1002"))
        {
            // Plain "AMD Radeon(TM) Graphics" or "Radeon Vega" is the CPU integrated GPU
            if (low.Contains("radeon(tm) graphics") || low.Equals("amd radeon graphics") || low.Contains("vega"))
                return 30;
            return 60;
        }

        // Integrated Intel UHD / Iris / HD Graphics
        if (low.Contains("intel") || hw.Contains("ven_8086"))
            return 25;

        return 10;
    }

    private static int ScoreCpuDriver(string low, string mLow)
    {
        if (low.Contains("ryzen") || low.Contains("core(tm)") || low.Contains("core ultra") || low.Contains("xeon") || low.Contains("epyc"))
            return 120;
        if (low.Contains("amd") && low.Contains("processor") && !low.Contains("acpi"))
            return 90;
        if (low.Contains("intel") && low.Contains("processor") && !low.Contains("acpi"))
            return 90;
        if (low.Contains("acpi processor") || low.Contains("container"))
            return 10;
        return 40;
    }

    private static int ScoreMotherboardDriver(string low, string mLow)
    {
        if (low.Contains("chipset") || low.Contains("gpio") || low.Contains("psp") || low.Contains("smbus") || low.Contains("management engine"))
            return 100;
        if (low.Contains("pci express root complex") || low.Contains("pci standard host"))
            return 80;
        if (mLow.Contains("amd") || mLow.Contains("intel") || mLow.Contains("asus") || mLow.Contains("msi") || mLow.Contains("gigabyte"))
            return 60;
        if (low.Contains("timer") || low.Contains("interrupt") || low.Contains("speaker") || low.Contains("numeric data") || low.Contains("motherboard resources"))
            return 5;
        return 30;
    }

    private static int ScoreNetworkName(string name)
    {
        var low = name.ToLowerInvariant();
        if (low.Contains("virtual") || low.Contains("hyper-v") || low.Contains("tap-") || low.Contains("wintun") ||
            low.Contains("wireguard") || low.Contains("nordlynx") || low.Contains("zerotier") || low.Contains("hamachi") ||
            low.Contains("wan miniport") || low.Contains("vpn"))
            return -50;
        if (low.Contains("bluetooth") || low.Contains("personal area network"))
            return 10;
        if (low.Contains("wi-fi 7") || low.Contains("wi-fi 6e") || low.Contains("wi-fi 6") || low.Contains("wi-fi") || low.Contains("wireless") || low.Contains("ax2"))
            return 120;
        if (low.Contains("2.5gbe") || low.Contains("5gbe") || low.Contains("10gbe") || low.Contains("ethernet") || low.Contains("gbe") || low.Contains("pcie") || low.Contains("i225") || low.Contains("i226") || low.Contains("rtl8125"))
            return 110;
        return 40;
    }

    private static int ScoreStorageName(string name, string extra)
    {
        var low = (name + " " + extra).ToLowerInvariant();
        if (low.Contains("virtual") || low.Contains("storage spaces") || low.Contains("iscsi") || low.Contains("usb"))
            return -20;
        if (low.Contains("nvme") || low.Contains("samsung") || low.Contains("crucial") || low.Contains("wd_black") ||
            low.Contains("sn850") || low.Contains("sn770") || low.Contains("980") || low.Contains("990") ||
            low.Contains("kingston") || low.Contains("sabrent") || low.Contains("solidigm") || low.Contains("sk hynix") || low.Contains("p3"))
            return 120;
        if (low.Contains("ssd") || low.Contains("ahci") || low.Contains("raid"))
            return 80;
        return 30;
    }

    private static int ScoreAudioDriver(string low, string mLow)
    {
        if (low.Contains("virtual") || low.Contains("streaming") || low.Contains("voicemeeter") || low.Contains("vb-audio"))
            return 10;
        // Realtek motherboard audio / USB gaming headsets / external DACs rank first
        if (low.Contains("realtek") || low.Contains("focusrite") || low.Contains("steelseries") || low.Contains("logitech") ||
            low.Contains("razer") || low.Contains("hyperx") || low.Contains("corsair") || low.Contains("beyerdynamic") ||
            low.Contains("sound blaster") || low.Contains("creative") || low.Contains("astro") || low.Contains("elgato"))
            return 120;
        // Dedicated NVIDIA GPU HDMI audio ranks above AMD iGPU HDMI audio
        if (low.Contains("nvidia"))
            return 90;
        if (low.Contains("amd high definition audio") || low.Contains("intel(r) display audio"))
            return 40;
        return 50;
    }

    private static bool IsNoisyInternalDevice(string name, string deviceClass, string devId)
    {
        if (devId.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase) ||
            devId.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase) ||
            devId.StartsWith("ROOT\\VOLMGR", StringComparison.OrdinalIgnoreCase) ||
            devId.StartsWith("ROOT\\BASICDISPLAY", StringComparison.OrdinalIgnoreCase) ||
            devId.StartsWith("ROOT\\BASICRENDER", StringComparison.OrdinalIgnoreCase) ||
            devId.StartsWith("STORAGE\\VOLUME", StringComparison.OrdinalIgnoreCase))
            return true;

        var lower = name.ToLowerInvariant();
        if (lower.Contains("wan miniport") ||
            lower.Contains("microsoft kernel debug") ||
            lower.Contains("composite bus enumerator") ||
            lower.Contains("microsoft virtual drive") ||
            lower.Contains("ndis virtual network") ||
            lower.Contains("plug and play software device") ||
            lower.Contains("microsoft system management bios") ||
            lower.Contains("programmable interrupt controller") ||
            lower.Contains("system timer") ||
            lower.Contains("system cmos") ||
            lower.Contains("high precision event timer") ||
            lower.Contains("motherboard resources") ||
            lower.Contains("pci express root port") ||
            lower.Contains("acpi processor container") ||
            lower.Contains("microsoft acpi-compliant") ||
            lower.Contains("acpi thermal") ||
            lower.Contains("acpi fixed feature") ||
            lower.Contains("acpi sleep") ||
            lower.Contains("acpi power button") ||
            lower.Contains("acpi fan") ||
            lower.Contains("acpi wake") ||
            lower.Contains("personal area network") ||
            lower.Contains("rfcomm protocol") ||
            lower.Contains("avctp service") ||
            lower.Contains("volume shadow copy") ||
            lower.Contains("print queue") ||
            lower.Contains("root print") ||
            lower.Contains("generic pnp monitor"))
            return true;

        var cls = deviceClass.ToLowerInvariant();
        if (cls is "volume" or "volumeshadowcopy" or "printqueue" or "softwarecomponent" or "extension" or "firmware" or "securitydevices" or "audioendpoint")
            return true;

        return false;
    }

    private static (string Key, string Label) ClassifyComponent(string name, string deviceClass, string hwid, string manufacturer)
    {
        var cls = deviceClass.ToLowerInvariant();
        var n = name.ToLowerInvariant();

        if (cls == "display" || n.Contains("geforce") || n.Contains("radeon") || n.Contains("rtx ") || n.Contains("gtx ") || n.Contains("uhd graphics") || n.Contains("iris xe") || n.Contains("arc graphics"))
            return ("gpu", "Carte graphique");

        if (cls == "processor" || n.Contains("ryzen") || n.Contains("intel(r) core"))
            return ("cpu", "Processeur");

        if (cls == "net" || n.Contains("wi-fi") || n.Contains("wifi") || n.Contains("ethernet") || n.Contains("gigabit") || n.Contains("ax20") || n.Contains("ax21") || n.Contains("be20") || n.Contains("lan controller") || n.Contains("realtek pcie"))
            return ("net", "Réseau & Wi-Fi");

        if (cls is "media" || n.Contains("audio") || n.Contains("sound") || n.Contains("realtek high definition") || n.Contains("nahimic"))
            return ("aud", "Audio & Son");

        if (cls is "diskdrive" or "scsidadapter" or "hdc" or "nvme" || n.Contains("nvme") || n.Contains("ssd") || n.Contains("ahci") || n.Contains("raid") || n.Contains("storage controller") || n.Contains("sata"))
            return ("sto", "Stockage SSD");

        if (cls == "system" || n.Contains("chipset") || n.Contains("smbus") || n.Contains("management engine") || n.Contains("pci ") || n.Contains("amd psp") || n.Contains("amd gpio") || n.Contains("i2c") || n.Contains("lpc"))
            return ("mb", "Carte mère & Chipset");

        if (cls is "bluetooth" or "usb" or "hidclass" or "keyboard" or "mouse" or "camera" or "image" || n.Contains("bluetooth") || n.Contains("usb ") || n.Contains("xhci") || n.Contains("thunderbolt") || n.Contains("webcam"))
            return ("usb", "USB & Périphériques");

        return ("mb", "Carte mère & Chipset");
    }

    private static string BuildFrenchExplanation(string name, string catKey, string manufacturer)
    {
        var n = name.ToLowerInvariant();
        return catKey switch
        {
            "gpu" => "Pilote de ta carte graphique : il gère l'affichage sur tes écrans, les performances dans les jeux 3D, l'accélération vidéo (YouTube, montage) et la stabilité graphique de Windows.",
            "cpu" => "Pilote lié au processeur : il optimise la gestion d'énergie, les fréquences turbo et la communication rapide entre les cœurs du processeur et Windows.",
            "mb" when n.Contains("smbus") || n.Contains("chipset") || n.Contains("psp") || n.Contains("management engine") =>
                "Pilote de chipset de carte mère : c'est le chef d'orchestre qui relie ton processeur, ta mémoire RAM, tes ports PCIe et ton SSD. Indispensable pour la stabilité globale.",
            "mb" => "Pilote système de la carte mère : il assure la communication bas niveau entre les bus internes (PCIe, alimentation, capteurs) et Windows.",
            "net" when n.Contains("wi-fi") || n.Contains("wifi") || n.Contains("wireless") =>
                "Pilote de ta carte Wi-Fi : il gère la connexion sans fil, le débit Internet, la latence (ping) et la stabilité du signal.",
            "net" => "Pilote de ta carte réseau Ethernet / LAN : il gère ta connexion Internet par câble, le débit Gigabit et la stabilité réseau.",
            "sto" => "Pilote de stockage SSD / NVMe : il contrôle les vitesses de lecture/écriture, la gestion de l'énergie et la fiabilité de ton disque système.",
            "aud" => "Pilote audio : il gère la qualité du son sur ton casque, tes haut-parleurs, ton micro ainsi que le son via HDMI / DisplayPort.",
            "usb" when n.Contains("bluetooth") => "Pilote Bluetooth : permet de connecter sans fil tes écouteurs, manettes, claviers ou souris Bluetooth.",
            "usb" => "Pilote de contrôleur USB / périphérique : gère les débits de transfert de tes ports USB et la reconnaissance de tes accessoires externes.",
            _ => "Pilote matériel système utilisé par Windows pour dialoguer avec ce composant."
        };
    }

    private static string PrettifyDeviceName(string raw, string catKey)
    {
        if (catKey == "sto") return PrettifyStorageModel(raw);
        return raw;
    }

    private static string BuildSimpleName(string raw, string catKey)
    {
        var n = (raw ?? "").ToLowerInvariant();
        var clean = raw?.Replace("(TM)", "").Replace("(R)", "").Replace("™", "").Replace("®", "").Trim() ?? "";

        if (catKey == "gpu")
        {
            if (n.Contains("rtx ") || n.Contains("gtx ") || n.Contains("geforce"))
            {
                var idx = clean.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase);
                return idx >= 0 ? clean[idx..].Trim() : clean;
            }
            if (n.Contains("rx "))
            {
                var idx = clean.IndexOf("Radeon", StringComparison.OrdinalIgnoreCase);
                return idx >= 0 ? clean[idx..].Trim() : "Carte graphique AMD";
            }
            if (n.Contains("intel") && n.Contains("arc")) return "Intel Arc";
            if (n.Contains("radeon")) return "Graphique intégré (AMD)";
            if (n.Contains("intel")) return "Graphique intégré (Intel)";
            return "Carte graphique";
        }
        if (catKey == "cpu") return SimplifyCpuName(clean);
        if (catKey == "net")
        {
            if (n.Contains("wi-fi") || n.Contains("wifi") || n.Contains("wireless")) return "Carte Wi-Fi";
            if (n.Contains("ethernet") || n.Contains("gbe") || n.Contains("gigabit") || n.Contains("lan")) return "Réseau Ethernet (câble)";
            return "Carte réseau";
        }
        if (catKey == "aud")
        {
            if (n.Contains("amd") || n.Contains("nvidia") || n.Contains("hdmi") || n.Contains("display")) return "Son HDMI / Écran";
            if (n.Contains("realtek")) return "Audio principal (Casque & Micro)";
            if (n.Contains("usb")) return "Audio USB";
            return "Son & Audio";
        }
        if (catKey == "sto")
        {
            if (n.Contains("crucial") || n.Contains("ct1000") || n.Contains("ct2000") || n.Contains("ct500")) return "SSD Crucial NVMe";
            if (n.Contains("samsung")) return "SSD Samsung NVMe";
            if (n.Contains("wd") || n.Contains("western digital")) return "SSD Western Digital";
            if (n.Contains("kingston")) return "SSD Kingston";
            if (n.Contains("nvme")) return "Contrôleur SSD NVMe";
            if (n.Contains("sata") || n.Contains("ahci")) return "Contrôleur disque SATA";
            return "Stockage SSD";
        }
        if (catKey == "usb")
        {
            if (n.Contains("bluetooth")) return "Bluetooth";
            if (n.Contains("camera") || n.Contains("webcam")) return "Caméra / Webcam";
            if (n.Contains("xhci") || n.Contains("host controller") || n.Contains("root hub")) return "Ports USB";
            if (n.Contains("keyboard") || n.Contains("clavier")) return "Clavier";
            if (n.Contains("mouse") || n.Contains("souris")) return "Souris";
            return "Périphérique USB";
        }
        if (catKey == "mb")
        {
            if (n.Contains("smbus") || n.Contains("chipset")) return "Chipset carte mère";
            if (n.Contains("psp") || n.Contains("security")) return "Sécurité processeur (PSP/TPM)";
            if (n.Contains("gpio") || n.Contains("i2c")) return "Capteurs carte mère";
            if (n.Contains("management engine")) return "Gestion système Intel";
            if (n.Contains("pci")) return "Bus PCIe carte mère";
            return "Système carte mère";
        }
        return clean.Length > 34 ? clean[..34].Trim() + "…" : clean;
    }

    private static string SimplifyCpuName(string cpu)
    {
        if (string.IsNullOrWhiteSpace(cpu)) return "Processeur";
        var s = cpu.Replace("(TM)", "").Replace("(R)", "").Replace("™", "").Replace("®", "").Replace("with Radeon Graphics", "", StringComparison.OrdinalIgnoreCase);
        var idx = s.IndexOf(" @", StringComparison.OrdinalIgnoreCase);
        if (idx > 0) s = s[..idx];
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\b\d+-Core Processor\b", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 32 ? s[..32].Trim() : s;
    }

    private static string SimplifyMotherboardName(string mb)
    {
        if (string.IsNullOrWhiteSpace(mb)) return "Carte mère";
        var s = mb.Replace("ASUSTeK COMPUTER INC.", "ASUS", StringComparison.OrdinalIgnoreCase)
                  .Replace("Micro-Star International Co., Ltd.", "MSI", StringComparison.OrdinalIgnoreCase)
                  .Replace("Gigabyte Technology Co., Ltd.", "Gigabyte", StringComparison.OrdinalIgnoreCase)
                  .Replace("To be filled by O.E.M.", "", StringComparison.OrdinalIgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return string.IsNullOrWhiteSpace(s) ? "Carte mère" : (s.Length > 32 ? s[..32].Trim() : s);
    }

    private static bool IsEssentialForCasual(string rawName, string catKey, int errCode)
    {
        if (errCode != 0) return true;
        var n = rawName.ToLowerInvariant();
        if (catKey is "gpu" or "cpu" or "net" or "sto") return true;
        if (catKey == "aud" && (n.Contains("realtek") || n.Contains("high definition") || n.Contains("amd") || n.Contains("nvidia"))) return true;
        if (catKey == "usb" && (n.Contains("bluetooth") || n.Contains("xhci") || n.Contains("webcam") || n.Contains("camera"))) return true;
        if (catKey == "mb" && (n.Contains("chipset") || n.Contains("smbus") || n.Contains("management engine") || n.Contains("psp"))) return true;
        return false;
    }

    private static string PrettifyStorageModel(string model)
    {
        // Make cryptic Crucial/Samsung SSD model codes friendlier while keeping the exact reference
        if (model.StartsWith("CT", StringComparison.OrdinalIgnoreCase) && model.Contains("P3PSSD", StringComparison.OrdinalIgnoreCase))
            return $"Crucial P3 Plus NVMe ({model})";
        if (model.StartsWith("CT", StringComparison.OrdinalIgnoreCase) && model.Contains("P3SSD", StringComparison.OrdinalIgnoreCase))
            return $"Crucial P3 NVMe ({model})";
        if (model.StartsWith("CT", StringComparison.OrdinalIgnoreCase) && model.Contains("P5", StringComparison.OrdinalIgnoreCase))
            return $"Crucial P5 NVMe ({model})";
        return model;
    }

    private static (string? Url, string? Label, string? PrevUrl, string? PrevLabel) ResolveOfficialVendor(string name, string mfr, string provider, string catKey, string motherboard)
    {
        var all = $"{name} {mfr} {provider}".ToLowerInvariant();

        if (all.Contains("nvidia"))
            return (
                "https://www.nvidia.com/fr-fr/drivers/",
                "Télécharger chez NVIDIA",
                "https://www.nvidia.com/fr-fr/geforce/drivers/",
                "Archives anciennes versions NVIDIA"
            );
        if (all.Contains("amd") || all.Contains("radeon") || all.Contains("ryzen"))
            return (
                "https://www.amd.com/fr/support/download/drivers.html",
                "Télécharger chez AMD",
                "https://www.amd.com/fr/support/downloads/previous-drivers.html",
                "Archives anciennes versions AMD"
            );
        if (all.Contains("intel"))
            return (
                "https://www.intel.fr/content/www/fr/fr/download-center/home.html",
                "Centre de téléchargement Intel",
                "https://www.intel.fr/content/www/fr/fr/search.html#sort=relevancy&f:@tabfilter=[Downloads]",
                "Rechercher anciennes versions Intel"
            );
        if (all.Contains("realtek"))
            return ("https://www.realtek.com/Download/Index?cate_id=194", "Site officiel Realtek", null, null);
        if (all.Contains("crucial"))
            return ("https://www.crucial.fr/support/storage-executive", "Crucial Storage Executive", null, null);
        if (all.Contains("samsung") && catKey == "sto")
            return ("https://semiconductor.samsung.com/consumer-storage/support/tools/", "Samsung Magician / NVMe", null, null);

        var mb = motherboard.ToLowerInvariant();
        if (catKey is "mb" or "cpu")
        {
            if (mb.Contains("asus")) return ("https://www.asus.com/fr/support/download-center/", "Support officiel ASUS", null, null);
            if (mb.Contains("msi") || mb.Contains("micro-star")) return ("https://fr.msi.com/support/download", "Support officiel MSI", null, null);
            if (mb.Contains("gigabyte")) return ("https://www.gigabyte.com/fr/Support", "Support officiel Gigabyte", null, null);
            if (mb.Contains("asrock")) return ("https://www.asrock.com/support/index.fr.asp", "Support officiel ASRock", null, null);
            if (mb.Contains("dell")) return ("https://www.dell.com/support/home/fr-fr?app=drivers", "Support officiel Dell", null, null);
            if (mb.Contains("lenovo")) return ("https://pcsupport.lenovo.com/fr/fr/", "Support officiel Lenovo", null, null);
            if (mb.Contains("hp") || mb.Contains("hewlett")) return ("https://support.hp.com/fr-fr/drivers", "Support officiel HP", null, null);
        }

        return (null, null, null, null);
    }

    private static string PickBestHardwareId(string[] hwids) =>
        hwids.FirstOrDefault(h => h.Contains("VEN_", StringComparison.OrdinalIgnoreCase) && h.Contains("DEV_", StringComparison.OrdinalIgnoreCase))
        ?? hwids.FirstOrDefault(h => h.Contains("VID_", StringComparison.OrdinalIgnoreCase) && h.Contains("PID_", StringComparison.OrdinalIgnoreCase))
        ?? hwids[0];

    public static string SimplifyHardwareIdForCatalog(string hwid, string fallbackName)
    {
        if (string.IsNullOrWhiteSpace(hwid)) return fallbackName;
        var parts = hwid.Split('&');
        if (parts.Length >= 2 && (hwid.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase) || hwid.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)))
            return $"{parts[0]}&{parts[1]}";
        return hwid;
    }

    private static string FormatWmiDate(string? wmiDate)
    {
        if (string.IsNullOrWhiteSpace(wmiDate) || wmiDate.Length < 8) return "—";
        if (DateTime.TryParseExact(wmiDate[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("dd MMM yyyy", new CultureInfo("fr-FR"));
        return wmiDate[..8];
    }

    private static string FormatWindowsErrorCode(int code) => code switch
    {
        0 => "", // Clean: don't show useless "Code 0" jargon when everything works!
        1 => "Périphérique mal configuré (Code 1)",
        10 => "Impossible de démarrer le périphérique (Code 10)",
        18 => "Pilotes à réinstaller (Code 18)",
        22 => "Périphérique désactivé (Code 22)",
        28 => "Pilote manquant (Code 28)",
        31 => "Échec de chargement du pilote (Code 31)",
        39 => "Pilote endommagé ou absent (Code 39)",
        43 => "Erreur matérielle signalée (Code 43)",
        52 => "Signature numérique non vérifiée (Code 52)",
        _ => $"Erreur Windows (Code {code})"
    };

    private static string MakeStableId(string input)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}
