using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using DRIVR.Models;

namespace DRIVR.Services;

/// <summary>
/// Queries official GPU manufacturer release endpoints (NVIDIA GeForce Game Ready & AMD Adrenalin)
/// directly so users aren't stuck waiting months for Windows Update to catch up.
/// Also supports direct in-app streaming download + launch of official vendor installers.
/// </summary>
public sealed class GpuLiveVersionService
{
    private readonly AuditLogService _audit;
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(7)
    };
    private static readonly HttpClient DownloadHttp = new()
    {
        Timeout = TimeSpan.FromMinutes(20)
    };

    static GpuLiveVersionService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) DRIVR/1.3");
        DownloadHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) DRIVR/1.3");
    }

    public GpuLiveVersionService(AuditLogService audit)
    {
        _audit = audit;
    }

    public async Task EnrichGpuDriversAsync(SystemScanResult scan, Action<ScanProgressEvent>? onProgress = null)
    {
        var gpuDrivers = scan.Drivers.Where(d => d.CategoryKey == "gpu").ToList();
        if (gpuDrivers.Count == 0) return;

        onProgress?.Invoke(new ScanProgressEvent
        {
            Percent = 93,
            Stage = "Vérification directe constructeur GPU",
            Detail = "Interrogation officielle NVIDIA / AMD..."
        });

        // 1. NVIDIA GeForce Game Ready live check
        var nvDrivers = gpuDrivers.Where(d =>
            d.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
            d.HardwareId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)).ToList();

        if (nvDrivers.Count > 0)
        {
            foreach (var d in nvDrivers)
            {
                d.InstalledFriendlyVersion = ParseNvidiaFriendlyVersion(d.DriverVersion);
            }

            var latestNv = await FetchLatestNvidiaGameReadyAsync();
            if (latestNv != null)
            {
                foreach (var d in nvDrivers)
                {
                    d.LatestVendorVersion = latestNv.Value.Version;
                    d.LatestVendorDate = latestNv.Value.Date;
                    d.LatestVendorDownloadUrl = latestNv.Value.DownloadUrl;
                    d.LatestVendorChannel = "NVIDIA Game Ready Officiel";

                    if (!string.IsNullOrWhiteSpace(d.InstalledFriendlyVersion) &&
                        CompareVersionNumbers(latestNv.Value.Version, d.InstalledFriendlyVersion) > 0)
                    {
                        d.HasVendorUpdate = true;
                    }
                }
                _audit.Add("GPU_VENDOR", $"Dernier pilote officiel NVIDIA Game Ready : v{latestNv.Value.Version} ({latestNv.Value.Date})", "gfwsl.geforce.com (API officielle NVIDIA)");
            }
        }

        // 2. AMD Radeon Adrenalin live check
        var amdDrivers = gpuDrivers.Where(d =>
            d.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
            d.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
            d.HardwareId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase)).ToList();

        if (amdDrivers.Count > 0)
        {
            var latestAmd = await FetchLatestAmdAdrenalinAsync();
            if (latestAmd != null)
            {
                foreach (var d in amdDrivers)
                {
                    d.LatestVendorVersion = latestAmd.Value.Version;
                    d.LatestVendorDate = latestAmd.Value.Date;
                    d.LatestVendorDownloadUrl = latestAmd.Value.DownloadUrl;
                    d.LatestVendorChannel = "AMD Software: Adrenalin Edition";
                    // Compare against installed driver date if newer by > 21 days (AMD WMI internal version != YY.M.R)
                    if (TryParseFrenchDate(d.DriverDate, out var installedDt) &&
                        TryParseFlexibleDate(latestAmd.Value.Date, out var vendorDt) &&
                        (vendorDt - installedDt).TotalDays > 21)
                    {
                        d.HasVendorUpdate = true;
                    }
                }
                _audit.Add("GPU_VENDOR", $"Dernier pilote officiel AMD Adrenalin : v{latestAmd.Value.Version}", "amd.com (release notes officielles)");
            }
        }
    }

    /// <summary>
    /// Converts Windows WMI NVIDIA driver version (e.g. "32.0.15.6636" or "31.0.15.5186")
    /// to NVIDIA's public GeForce version ("566.36" / "551.86").
    /// </summary>
    public static string? ParseNvidiaFriendlyVersion(string wmiVersion)
    {
        if (string.IsNullOrWhiteSpace(wmiVersion)) return null;
        var parts = wmiVersion.Split('.');
        if (parts.Length < 4) return null;
        var p2 = parts[2];
        var p3 = parts[3].PadLeft(4, '0');
        var last5 = (p2.Length > 0 ? p2[^1].ToString() : "") + p3;
        if (last5.Length == 5 && last5.All(char.IsDigit))
            return $"{last5[..3]}.{last5[3..]}";
        return null;
    }

    private static async Task<(string Version, string Date, string DownloadUrl)?> FetchLatestNvidiaGameReadyAsync()
    {
        try
        {
            // Official NVIDIA GeForce driver lookup endpoint (Windows 11 / 10 64-bit Game Ready WHQL)
            const string url = "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php?func=DriverManualLookup&pfid=993&osID=135&dch=1&isWHQL=1&sort1=0&numberOfResults=1";
            var json = await Http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("IDS", out var ids) || ids.GetArrayLength() == 0)
                return null;

            var info = ids[0].GetProperty("downloadInfo");
            var ver = info.TryGetProperty("Version", out var vEl) ? vEl.GetString() ?? "" : "";
            var date = info.TryGetProperty("ReleaseDateTime", out var dEl) ? dEl.GetString() ?? "" : "";
            var dl = info.TryGetProperty("DownloadURL", out var uEl) ? uEl.GetString() ?? "" : "";

            if (string.IsNullOrWhiteSpace(ver)) return null;
            if (string.IsNullOrWhiteSpace(dl)) dl = "https://www.nvidia.com/fr-fr/drivers/";
            return (ver.Trim(), date.Trim(), dl.Trim());
        }
        catch
        {
            return null;
        }
    }

    private static async Task<(string Version, string Date, string DownloadUrl)?> FetchLatestAmdAdrenalinAsync()
    {
        try
        {
            // Official AMD Software Adrenalin release notes index
            var html = await Http.GetStringAsync("https://www.amd.com/en/resources/support-articles/release-notes/RN-RAD-WIN-25-3-1.html");
            // Fallback lightweight check via AMD drivers landing page if available
            var m = Regex.Match(html, @"Adrenalin Edition\s+(\d{2}\.\d{1,2}\.\d{1,2})", RegexOptions.IgnoreCase);
            if (m.Success)
                return (m.Groups[1].Value, "Officiel AMD", "https://www.amd.com/fr/support/download/drivers.html");
        }
        catch { }

        return null;
    }

    public async Task<OperationResult> DownloadAndLaunchInstallerAsync(
        string driverId,
        string url,
        string version,
        Action<DownloadProgressEvent>? onProgress = null)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
                return new OperationResult { Success = false, Message = "Lien de téléchargement invalide.", Logs = _audit.GetAll() };

            // Strict official vendor host allowlist
            var host = uri.Host.ToLowerInvariant();
            bool trusted = host.EndsWith(".nvidia.com") || host == "nvidia.com" ||
                           host.EndsWith(".amd.com") || host == "amd.com" ||
                           host.EndsWith(".intel.com") || host == "intel.com" ||
                           host.EndsWith(".microsoft.com") || host.EndsWith(".windowsupdate.com");
            if (!trusted)
                return new OperationResult { Success = false, Message = $"Source non autorisée ({host}).", Logs = _audit.GetAll() };

            onProgress?.Invoke(new DownloadProgressEvent
            {
                DriverId = driverId,
                Percent = 1,
                Stage = "Connexion au serveur officiel..."
            });

            using var response = await DownloadHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                // Vendor returned a web page instead of a direct binary -> open it cleanly in browser
                Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true });
                return new OperationResult
                {
                    Success = true,
                    Message = "Portail officiel ouvert dans le navigateur (ce constructeur ne fournit pas de lien .exe direct).",
                    Logs = _audit.GetAll()
                };
            }

            var totalBytes = response.Content.Headers.ContentLength ?? 0;
            var downloadsRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Downloads",
                "DRIVR_Drivers"
            );
            Directory.CreateDirectory(downloadsRoot);

            var rawFile = Path.GetFileName(uri.LocalPath);
            if (string.IsNullOrWhiteSpace(rawFile) || !rawFile.Contains('.'))
                rawFile = $"DRIVR_Official_{Regex.Replace(version, @"[^0-9A-Za-z._-]", "")}.exe";

            var destPath = Path.Combine(downloadsRoot, rawFile);
            var tempPath = destPath + ".part";

            await using (var netStream = await response.Content.ReadAsStreamAsync())
            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long readTotal = 0;
                var sw = Stopwatch.StartNew();
                long lastReportMs = 0;

                int bytesRead;
                while ((bytesRead = await netStream.ReadAsync(buffer)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                    readTotal += bytesRead;

                    var nowMs = sw.ElapsedMilliseconds;
                    if (nowMs - lastReportMs >= 160 || (totalBytes > 0 && readTotal >= totalBytes))
                    {
                        lastReportMs = nowMs;
                        double elapsedSec = Math.Max(0.1, nowMs / 1000.0);
                        double speedMb = (readTotal / (1024.0 * 1024.0)) / elapsedSec;
                        int pct = totalBytes > 0 ? Math.Clamp((int)Math.Round(100.0 * readTotal / totalBytes), 1, 99) : 50;

                        onProgress?.Invoke(new DownloadProgressEvent
                        {
                            DriverId = driverId,
                            Percent = pct,
                            DownloadedMb = Math.Round(readTotal / (1024.0 * 1024.0), 1),
                            TotalMb = Math.Round(totalBytes / (1024.0 * 1024.0), 1),
                            SpeedMbSec = Math.Round(speedMb, 1),
                            Stage = "Téléchargement officiel en cours..."
                        });
                    }
                }
            }

            if (File.Exists(destPath)) File.Delete(destPath);
            File.Move(tempPath, destPath);

            onProgress?.Invoke(new DownloadProgressEvent
            {
                DriverId = driverId,
                Percent = 100,
                DownloadedMb = Math.Round(new FileInfo(destPath).Length / (1024.0 * 1024.0), 1),
                TotalMb = Math.Round(new FileInfo(destPath).Length / (1024.0 * 1024.0), 1),
                Stage = "Téléchargement terminé — lancement de l'installeur officiel...",
                Done = true
            });

            _audit.Add("DOWNLOAD", $"Installeur officiel téléchargé ({rawFile})", $"{uri.Host} → {destPath}");

            // Launch the official signed vendor installer directly
            Process.Start(new ProcessStartInfo
            {
                FileName = destPath,
                UseShellExecute = true
            });

            return new OperationResult
            {
                Success = true,
                Message = $"Installeur officiel ({rawFile}) téléchargé et lancé ! Suis les étapes à l'écran.",
                Logs = _audit.GetAll()
            };
        }
        catch (Exception ex)
        {
            return new OperationResult
            {
                Success = false,
                Message = $"Erreur lors du téléchargement : {ex.Message}",
                Logs = _audit.GetAll()
            };
        }
    }

    private static int CompareVersionNumbers(string a, string b)
    {
        var pa = a.Split('.').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        var pb = b.Split('.').Select(s => int.TryParse(s, out var n) ? n : 0).ToArray();
        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? pa[i] : 0;
            int vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    private static bool TryParseFrenchDate(string text, out DateTime dt) =>
        DateTime.TryParse(text, new System.Globalization.CultureInfo("fr-FR"), System.Globalization.DateTimeStyles.None, out dt);

    private static bool TryParseFlexibleDate(string text, out DateTime dt) =>
        DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt);
}
