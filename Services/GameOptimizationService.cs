using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DRIVR.Models;
using Microsoft.Win32;

namespace DRIVR.Services;

public sealed class GameOptimizationService
{
    private readonly AuditLogService _audit;

    private const string GuidBalanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string GuidHighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";
    private const string GuidUltimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    private const uint SPI_SETMOUSE = 0x0004;
    private const uint SPIF_UPDATEINIFILE = 0x01;
    private const uint SPIF_SENDCHANGE = 0x02;

    public GameOptimizationService(AuditLogService audit)
    {
        _audit = audit;
    }

    public async Task<OptimizationScanResult> ScanAsync()
    {
        return await Task.Run(() =>
        {
            bool isAdmin = HardwareScannerService.IsRunningAsAdministrator();
            var (planGuid, planName, isHighPerf) = GetActivePowerPlan();
            var (ramUsed, ramTotal, ramPct) = GetMemoryUsage();

            var tweaks = new List<OptimizationTweak>
            {
                new()
                {
                    Id = "game_mode",
                    Name = "Mode Jeu Windows",
                    Category = "cpu",
                    CategoryLabel = "Système & CPU",
                    Impact = "Élevé",
                    DescriptionSimple = "Priorise ton jeu actif et bloque les mises à jour ou tâches de fond Windows pendant tes sessions pour stabiliser les 1 % lows.",
                    TechnicalDetail = @"HKCU\Software\Microsoft\GameBar → AutoGameModeEnabled = 1",
                    IsEnabled = ReadGameMode(),
                    RequiresAdmin = false,
                    RequiresReboot = false
                },
                new()
                {
                    Id = "power_plan",
                    Name = "Plan d'alimentation Performances élevées",
                    Category = "cpu",
                    CategoryLabel = "Système & CPU",
                    Impact = "Élevé",
                    DescriptionSimple = "Empêche le processeur de baisser brusquement sa fréquence en jeu et réduit les micro-saccades (stuttering).",
                    TechnicalDetail = $"powercfg /setactive {GuidHighPerf} (actif : {planName})",
                    IsEnabled = isHighPerf,
                    RequiresAdmin = false,
                    RequiresReboot = false
                },
                new()
                {
                    Id = "disable_gamedvr",
                    Name = "Désactiver la capture vidéo Xbox en arrière-plan (DVR)",
                    Category = "gpu",
                    CategoryLabel = "GPU & Affichage",
                    Impact = "Élevé",
                    DescriptionSimple = "Coupe l'enregistrement tampon permanent de l'écran qui consomme de la VRAM et sollicite l'encodeur vidéo de ta carte graphique.",
                    TechnicalDetail = @"HKCU\System\GameConfigStore\GameDVR_Enabled = 0 & GameDVR\AppCaptureEnabled = 0",
                    IsEnabled = ReadGameDvrDisabled(),
                    RequiresAdmin = false,
                    RequiresReboot = false
                },
                new()
                {
                    Id = "hags",
                    Name = "Planification GPU à accélération matérielle (HAGS)",
                    Category = "gpu",
                    CategoryLabel = "GPU & Affichage",
                    Impact = "Élevé",
                    DescriptionSimple = "Laisse la carte graphique gérer directement sa mémoire vidéo (indispensable pour DLSS 3 Frame Generation et réduit la latence GPU).",
                    TechnicalDetail = @"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers → HwSchMode = 2",
                    IsEnabled = ReadHagsEnabled(),
                    RequiresAdmin = true,
                    RequiresReboot = true
                },
                new()
                {
                    Id = "mmcss_games",
                    Name = "Priorité CPU & GPU multimédia pour les jeux (MMCSS)",
                    Category = "cpu",
                    CategoryLabel = "Système & CPU",
                    Impact = "Moyen",
                    DescriptionSimple = "Demande à l'ordonnanceur Windows d'accorder une priorité GPU/CPU élevée aux processus de jeu actifs.",
                    TechnicalDetail = @"HKLM\...\Multimedia\SystemProfile\Tasks\Games → GPU Priority=8, Priority=6, Scheduling=High",
                    IsEnabled = ReadMmcssGaming(),
                    RequiresAdmin = true,
                    RequiresReboot = false
                },
                new()
                {
                    Id = "network_throttling",
                    Name = "Désactiver la limitation réseau en jeu",
                    Category = "latency",
                    CategoryLabel = "Latence & Entrées",
                    Impact = "Latence",
                    DescriptionSimple = "Supprime le bridage réseau artificiel appliqué par Windows pendant les flux multimédia pour un ping plus régulier.",
                    TechnicalDetail = @"HKLM\...\Multimedia\SystemProfile → NetworkThrottlingIndex = 0xFFFFFFFF",
                    IsEnabled = ReadNetworkThrottlingDisabled(),
                    RequiresAdmin = true,
                    RequiresReboot = false
                },
                new()
                {
                    Id = "raw_mouse",
                    Name = "Désactiver l'accélération souris Windows",
                    Category = "latency",
                    CategoryLabel = "Latence & Entrées",
                    Impact = "Latence",
                    DescriptionSimple = "Désactive « Améliorer la précision du pointeur » pour obtenir une visée 1:1 constante et prévisible dans les FPS.",
                    TechnicalDetail = @"HKCU\Control Panel\Mouse → MouseSpeed=0, Threshold1=0, Threshold2=0 (+ SPI_SETMOUSE)",
                    IsEnabled = ReadMouseAccelDisabled(),
                    RequiresAdmin = false,
                    RequiresReboot = false
                },
                new()
                {
                    Id = "disable_transparency",
                    Name = "Désactiver la transparence Windows (Mica / Acrylic)",
                    Category = "gpu",
                    CategoryLabel = "GPU & Affichage",
                    Impact = "Moyen",
                    DescriptionSimple = "Allège le compositeur graphique Windows (DWM) pour libérer un peu de GPU en mode fenêtré sans bordure.",
                    TechnicalDetail = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize → EnableTransparency = 0",
                    IsEnabled = ReadTransparencyDisabled(),
                    RequiresAdmin = false,
                    RequiresReboot = false
                }
            };

            int applied = tweaks.Count(t => t.IsEnabled);
            int score = tweaks.Count > 0 ? (int)Math.Round(applied * 100.0 / tweaks.Count) : 0;

            return new OptimizationScanResult
            {
                IsAdmin = isAdmin,
                ActivePowerPlanGuid = planGuid,
                ActivePowerPlanName = planName,
                AppliedCount = applied,
                TotalCount = tweaks.Count,
                ScorePercent = score,
                RamUsedGb = ramUsed,
                RamTotalGb = ramTotal,
                RamUsagePercent = ramPct,
                Tweaks = tweaks,
                StartupApps = ReadStartupApps()
            };
        });
    }

    public async Task<OperationResult> ToggleTweakAsync(string tweakId, bool enable)
    {
        return await Task.Run(() =>
        {
            bool isAdmin = HardwareScannerService.IsRunningAsAdministrator();
            try
            {
                bool reboot = false;
                string cmd;
                string label;

                switch (tweakId)
                {
                    case "game_mode":
                        SetDword(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", enable ? 1 : 0);
                        label = "Mode Jeu Windows";
                        cmd = $"reg: AutoGameModeEnabled={(enable ? 1 : 0)}";
                        break;

                    case "power_plan":
                        var targetGuid = SetPowerPlan(enable);
                        label = enable ? "Plan Performances élevées" : "Plan Usage normal";
                        cmd = $"powercfg /setactive {targetGuid}";
                        break;

                    case "disable_gamedvr":
                        SetDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", enable ? 0 : 1);
                        SetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", enable ? 0 : 1);
                        label = "Capture Xbox Game Bar (DVR)";
                        cmd = $"reg: GameDVR_Enabled={(enable ? 0 : 1)}";
                        break;

                    case "hags":
                        if (!isAdmin) return AdminRequiredResult("la planification GPU matérielle (HAGS)");
                        SetDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", enable ? 2 : 1);
                        label = "Planification GPU matérielle (HAGS)";
                        cmd = $"reg: HwSchMode={(enable ? 2 : 1)}";
                        reboot = true;
                        break;

                    case "mmcss_games":
                        if (!isAdmin) return AdminRequiredResult("la priorité MMCSS Jeux");
                        const string gamesPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
                        SetDword(Registry.LocalMachine, gamesPath, "GPU Priority", 8);
                        SetDword(Registry.LocalMachine, gamesPath, "Priority", enable ? 6 : 2);
                        SetString(Registry.LocalMachine, gamesPath, "Scheduling Category", enable ? "High" : "Medium");
                        label = "Priorité CPU & GPU Jeux (MMCSS)";
                        cmd = $"reg: MMCSS Games Priority={(enable ? 6 : 2)}, Scheduling={(enable ? "High" : "Medium")}";
                        break;

                    case "network_throttling":
                        if (!isAdmin) return AdminRequiredResult("la désactivation du bridage réseau");
                        const string mmPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
                        SetDword(Registry.LocalMachine, mmPath, "NetworkThrottlingIndex", enable ? unchecked((int)0xFFFFFFFF) : 10);
                        label = "Limitation réseau Windows";
                        cmd = $"reg: NetworkThrottlingIndex={(enable ? "0xFFFFFFFF" : "10")}";
                        break;

                    case "raw_mouse":
                        SetString(Registry.CurrentUser, @"Control Panel\Mouse", "MouseSpeed", enable ? "0" : "1");
                        SetString(Registry.CurrentUser, @"Control Panel\Mouse", "MouseThreshold1", enable ? "0" : "6");
                        SetString(Registry.CurrentUser, @"Control Panel\Mouse", "MouseThreshold2", enable ? "0" : "10");
                        int[] mouseParams = enable ? new[] { 0, 0, 0 } : new[] { 6, 10, 1 };
                        SystemParametersInfo(SPI_SETMOUSE, 0, mouseParams, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
                        label = "Accélération souris (Raw Input)";
                        cmd = $"SPI_SETMOUSE({string.Join(",", mouseParams)})";
                        break;

                    case "disable_transparency":
                        SetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", enable ? 0 : 1);
                        label = "Effets de transparence Windows";
                        cmd = $"reg: EnableTransparency={(enable ? 0 : 1)}";
                        break;

                    default:
                        return new OperationResult { Success = false, Message = "Optimisation inconnue.", Logs = _audit.GetAll() };
                }

                var actionTxt = enable ? "activée" : "remise par défaut";
                var msg = $"{label} {actionTxt}." + (reboot ? " Un redémarrage de Windows sera nécessaire pour appliquer ce réglage." : "");
                _audit.Add("OPTIMIZE", msg, cmd);
                return new OperationResult { Success = true, Message = msg, Command = cmd, RebootRequired = reboot, Logs = _audit.GetAll() };
            }
            catch (UnauthorizedAccessException)
            {
                return AdminRequiredResult("ce réglage système");
            }
            catch (Exception ex)
            {
                var err = $"Impossible de modifier ce réglage : {ex.Message}";
                _audit.Add("ERROR", err);
                return new OperationResult { Success = false, Message = err, Logs = _audit.GetAll() };
            }
        });
    }

    public async Task<OperationResult> ApplyGamingProfileAsync()
    {
        var scan = await ScanAsync();
        bool isAdmin = scan.IsAdmin;
        int applied = 0;
        int skippedAdmin = 0;
        bool rebootNeeded = false;

        foreach (var t in scan.Tweaks)
        {
            if (t.IsEnabled) continue;
            if (t.RequiresAdmin && !isAdmin)
            {
                skippedAdmin++;
                continue;
            }
            var r = await ToggleTweakAsync(t.Id, true);
            if (r.Success)
            {
                applied++;
                if (r.RebootRequired) rebootNeeded = true;
            }
        }

        string msg;
        if (applied > 0)
        {
            msg = $"{applied} optimisation(s) Gaming appliquée(s).";
            if (skippedAdmin > 0) msg += $" ({skippedAdmin} réglage(s) système nécessitent le mode Administrateur)";
            if (rebootNeeded) msg += " Redémarrage conseillé pour HAGS.";
        }
        else if (skippedAdmin > 0)
        {
            msg = $"Relance DRIVR en Administrateur pour appliquer les {skippedAdmin} dernier(s) réglage(s) système.";
        }
        else
        {
            msg = "Ton PC utilise déjà toutes les optimisations Gaming !";
        }

        _audit.Add("OPTIMIZE", msg, "Profil Gaming DRIVR");
        return new OperationResult { Success = applied > 0 || skippedAdmin == 0, Message = msg, RebootRequired = rebootNeeded, Logs = _audit.GetAll() };
    }

    public async Task<OperationResult> RestoreDefaultsAsync()
    {
        var scan = await ScanAsync();
        bool isAdmin = scan.IsAdmin;
        int reverted = 0;
        int skippedAdmin = 0;

        foreach (var t in scan.Tweaks)
        {
            if (!t.IsEnabled) continue;
            if (t.RequiresAdmin && !isAdmin)
            {
                skippedAdmin++;
                continue;
            }
            var r = await ToggleTweakAsync(t.Id, false);
            if (r.Success) reverted++;
        }

        var msg = reverted > 0
            ? $"{reverted} réglage(s) restauré(s) aux valeurs Windows par défaut." + (skippedAdmin > 0 ? $" ({skippedAdmin} en attente de droits Administrateur)" : "")
            : (skippedAdmin > 0 ? "Droits administrateur requis pour restaurer les réglages système." : "Tous les réglages sont déjà par défaut.");

        _audit.Add("OPTIMIZE", msg, "Restauration défaut Windows");
        return new OperationResult { Success = reverted > 0 || skippedAdmin == 0, Message = msg, Logs = _audit.GetAll() };
    }

    public async Task<OperationResult> ToggleStartupAppAsync(string id, bool enable)
    {
        return await Task.Run(() =>
        {
            var parts = id.Split('|', 2);
            if (parts.Length != 2)
                return new OperationResult { Success = false, Message = "Entrée de démarrage invalide.", Logs = _audit.GetAll() };

            bool isMachine = parts[0].Equals("HKLM", StringComparison.OrdinalIgnoreCase);
            string name = parts[1];

            if (isMachine && !HardwareScannerService.IsRunningAsAdministrator())
                return AdminRequiredResult($"le programme système « {name} »");

            try
            {
                var root = isMachine ? Registry.LocalMachine : Registry.CurrentUser;
                const string approvedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
                using var key = root.CreateSubKey(approvedPath, true);
                if (key == null)
                    return new OperationResult { Success = false, Message = "Impossible d'ouvrir la clé StartupApproved.", Logs = _audit.GetAll() };

                byte[] data = new byte[12];
                if (enable)
                {
                    data[0] = 0x02; // Standard Windows enabled flag
                }
                else
                {
                    data[0] = 0x03; // Standard Windows disabled flag
                    long ft = DateTime.UtcNow.ToFileTimeUtc();
                    Buffer.BlockCopy(BitConverter.GetBytes(ft), 0, data, 4, 8);
                }

                key.SetValue(name, data, RegistryValueKind.Binary);
                var msg = enable
                    ? $"« {name} » réactivé au démarrage de Windows."
                    : $"« {name} » désactivé au démarrage de Windows (libère CPU & RAM dès le lancement).";
                _audit.Add("OPTIMIZE", msg, $"StartupApproved\\Run\\{name}={(enable ? "ON" : "OFF")}");
                return new OperationResult { Success = true, Message = msg, Logs = _audit.GetAll() };
            }
            catch (Exception ex)
            {
                var err = $"Impossible de modifier « {name} » : {ex.Message}";
                _audit.Add("ERROR", err);
                return new OperationResult { Success = false, Message = err, Logs = _audit.GetAll() };
            }
        });
    }

    // ==================== READ HELPERS ====================

    private static bool ReadGameMode()
    {
        var val = GetDword(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled");
        // Windows 10/11 enables Game Mode by default when key is absent
        return val is null or 1;
    }

    private static bool ReadGameDvrDisabled()
    {
        var g1 = GetDword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled");
        var g2 = GetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled");
        return g1 == 0 && (g2 == null || g2 == 0);
    }

    private static bool ReadHagsEnabled()
    {
        return GetDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") == 2;
    }

    private static bool ReadMmcssGaming()
    {
        const string p = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
        var prio = GetDword(Registry.LocalMachine, p, "Priority");
        var sched = GetString(Registry.LocalMachine, p, "Scheduling Category");
        return prio >= 6 && string.Equals(sched, "High", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ReadNetworkThrottlingDisabled()
    {
        var val = GetDword(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex");
        return val == unchecked((int)0xFFFFFFFF);
    }

    private static bool ReadMouseAccelDisabled()
    {
        var speed = GetString(Registry.CurrentUser, @"Control Panel\Mouse", "MouseSpeed");
        return speed == "0";
    }

    private static bool ReadTransparencyDisabled()
    {
        var val = GetDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency");
        return val == 0;
    }

    private static (string Guid, string Name, bool IsHighPerf) GetActivePowerPlan()
    {
        try
        {
            var output = RunPowerCfg("/getactivescheme");
            var m = Regex.Match(output, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\(([^)]+)\)");
            if (m.Success)
            {
                var guid = m.Groups[1].Value.ToLowerInvariant();
                var name = m.Groups[2].Value.Trim();
                bool high = guid == GuidHighPerf || guid == GuidUltimate ||
                            name.Contains("élev", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("optim", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("high", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("ultimate", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("ryzen", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("performance", StringComparison.OrdinalIgnoreCase);
                return (guid, name, high);
            }
        }
        catch { }
        return ("", "Usage normal", false);
    }

    private static string SetPowerPlan(bool enableHighPerf)
    {
        if (!enableHighPerf)
        {
            RunPowerCfg($"/setactive {GuidBalanced}");
            return GuidBalanced;
        }

        var listOut = RunPowerCfg("/list");
        if (listOut.Contains(GuidUltimate, StringComparison.OrdinalIgnoreCase))
        {
            RunPowerCfg($"/setactive {GuidUltimate}");
            return GuidUltimate;
        }
        if (listOut.Contains(GuidHighPerf, StringComparison.OrdinalIgnoreCase))
        {
            RunPowerCfg($"/setactive {GuidHighPerf}");
            return GuidHighPerf;
        }

        // Duplicate hidden High Performance plan if not exposed yet
        var dup = RunPowerCfg($"/duplicatescheme {GuidHighPerf}");
        var m = Regex.Match(dup, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
        var target = m.Success ? m.Groups[1].Value : GuidHighPerf;
        RunPowerCfg($"/setactive {target}");
        return target;
    }

    private static string RunPowerCfg(string args)
    {
        using var p = Process.Start(new ProcessStartInfo
        {
            FileName = "powercfg.exe",
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        });
        if (p == null) return "";
        var outStr = p.StandardOutput.ReadToEnd();
        p.WaitForExit(5000);
        return outStr;
    }

    private static (double UsedGb, double TotalGb, int Pct) GetMemoryUsage()
    {
        try
        {
            var ms = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref ms) && ms.ullTotalPhys > 0)
            {
                double total = ms.ullTotalPhys / (1024.0 * 1024 * 1024);
                double avail = ms.ullAvailPhys / (1024.0 * 1024 * 1024);
                double used = Math.Max(0, total - avail);
                return (Math.Round(used, 1), Math.Round(total, 1), (int)ms.dwMemoryLoad);
            }
        }
        catch { }
        return (0, 0, 0);
    }

    private static List<StartupAppItem> ReadStartupApps()
    {
        var items = new List<StartupAppItem>();
        ReadRunHive(Registry.CurrentUser, "HKCU", "Utilisateur", false, items);
        ReadRunHive(Registry.LocalMachine, "HKLM", "Système", true, items);
        return items.OrderByDescending(i => i.IsEnabled).ThenBy(i => i.Name).ToList();
    }

    private static void ReadRunHive(RegistryKey root, string prefix, string scopeLabel, bool requiresAdmin, List<StartupAppItem> items)
    {
        try
        {
            using var runKey = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            if (runKey == null) return;

            using var approvedKey = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", false);

            foreach (var name in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = runKey.GetValue(name)?.ToString() ?? "";
                if (string.IsNullOrWhiteSpace(cmd)) continue;

                // Never list Windows Defender / SecurityHealth so user can't accidentally disable security
                if (name.Contains("SecurityHealth", StringComparison.OrdinalIgnoreCase) ||
                    cmd.Contains("SecurityHealthSystray", StringComparison.OrdinalIgnoreCase))
                    continue;

                bool enabled = true;
                if (approvedKey?.GetValue(name) is byte[] bytes && bytes.Length > 0)
                {
                    // Even first byte (0x02, 0x06) = enabled; odd (0x03, 0x07) = disabled
                    enabled = (bytes[0] & 1) == 0;
                }

                items.Add(new StartupAppItem
                {
                    Id = $"{prefix}|{name}",
                    Name = name,
                    Command = cmd,
                    Scope = scopeLabel,
                    IsEnabled = enabled,
                    RequiresAdmin = requiresAdmin
                });
            }
        }
        catch { }
    }

    private OperationResult AdminRequiredResult(string feature) => new()
    {
        Success = false,
        Message = $"Droits administrateur requis pour modifier {feature}. Clique sur « Relancer en Administrateur ».",
        Logs = _audit.GetAll()
    };

    private static int? GetDword(RegistryKey root, string subKey, string name)
    {
        try
        {
            using var k = root.OpenSubKey(subKey, false);
            var v = k?.GetValue(name);
            return v is int i ? i : (v != null ? Convert.ToInt32(v) : null);
        }
        catch { return null; }
    }

    private static string? GetString(RegistryKey root, string subKey, string name)
    {
        try
        {
            using var k = root.OpenSubKey(subKey, false);
            return k?.GetValue(name)?.ToString();
        }
        catch { return null; }
    }

    private static void SetDword(RegistryKey root, string subKey, string name, int value)
    {
        using var k = root.CreateSubKey(subKey, true) ?? throw new UnauthorizedAccessException();
        k.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static void SetString(RegistryKey root, string subKey, string name, string value)
    {
        using var k = root.CreateSubKey(subKey, true) ?? throw new UnauthorizedAccessException();
        k.SetValue(name, value, RegistryValueKind.String);
    }
}
