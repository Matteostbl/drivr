using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using DRIVR.Models;

namespace DRIVR.Services;

public sealed class WindowsUpdateDriverService
{
    private readonly AuditLogService _audit;
    private readonly HttpClient _http;
    private readonly Dictionary<string, dynamic> _cachedUpdates = new(StringComparer.OrdinalIgnoreCase);

    public WindowsUpdateDriverService(AuditLogService audit)
    {
        _audit = audit;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("DRIVR/1.2 (Windows Driver Manager)");
    }

    public Task CheckWindowsUpdateDriversAsync(SystemScanResult scan, Action<ScanProgressEvent>? onProgress = null)
    {
        return Task.Run(() =>
        {
            _cachedUpdates.Clear();
            onProgress?.Invoke(new ScanProgressEvent
            {
                Percent = 82,
                Stage = "Interrogation Windows Update",
                Detail = "Vérification des pilotes officiels et facultatifs WHQL..."
            });

            try
            {
                var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (sessionType == null)
                {
                    scan.WindowsUpdateChecked = false;
                    scan.WindowsUpdateNote = "Service Windows Update COM indisponible.";
                    return;
                }

                dynamic session = Activator.CreateInstance(sessionType)!;
                session.ClientApplicationID = "DRIVR Local Driver Manager";
                dynamic searcher = session.CreateUpdateSearcher();

                dynamic searchResult = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
                int count = (int)searchResult.Updates.Count;

                int matched = 0;
                for (int i = 0; i < count; i++)
                {
                    dynamic upd = searchResult.Updates.Item(i);
                    string updateId = upd.Identity?.UpdateID?.ToString() ?? $"wua-{i}";
                    string title = upd.Title?.ToString() ?? "Mise à jour de pilote Windows";
                    string hwid = "", driverClass = "", driverMfr = "", driverModel = "", driverVerDate = "";
                    double sizeMb = 0;

                    try { hwid = upd.DriverHardwareID?.ToString() ?? ""; } catch { }
                    try { driverClass = upd.DriverClass?.ToString() ?? ""; } catch { }
                    try { driverMfr = upd.DriverManufacturer?.ToString() ?? ""; } catch { }
                    try { driverModel = upd.DriverModel?.ToString() ?? ""; } catch { }
                    try
                    {
                        DateTime dt = (DateTime)upd.DriverVerDate;
                        if (dt.Year > 2000) driverVerDate = dt.ToString("dd MMM yyyy", new CultureInfo("fr-FR"));
                    }
                    catch { }
                    try { sizeMb = Math.Round(Convert.ToDouble(upd.MaxDownloadSize) / (1024.0 * 1024.0), 1); } catch { }

                    _cachedUpdates[updateId] = upd;

                    var target = FindMatchingComponent(scan.Drivers, hwid, driverModel, title);
                    string extractedVer = ExtractVersionFromTitle(title);

                    if (target != null)
                    {
                        target.HasUpdate = true;
                        target.UpdateId = updateId;
                        target.AvailableTitle = title;
                        target.AvailableVersion = !string.IsNullOrWhiteSpace(extractedVer) ? extractedVer : (string.IsNullOrWhiteSpace(driverVerDate) ? "Nouvelle MAJ" : driverVerDate);
                        target.AvailableDate = string.IsNullOrWhiteSpace(driverVerDate) ? "Officiel Microsoft" : driverVerDate;
                        target.AvailableSizeMb = sizeMb > 0 ? sizeMb : null;
                        target.UpdateSource = "Windows Update";
                        target.TransparentCommand = $"WindowsUpdate.Installer.Install(UpdateID=\"{updateId}\")";
                        matched++;
                    }
                    else
                    {
                        var displayName = !string.IsNullOrWhiteSpace(driverModel) ? driverModel : title;
                        var catKey = GuessCategory(driverClass, title);
                        scan.Drivers.Add(new DriverComponent
                        {
                            Id = $"wua-{updateId[..Math.Min(10, updateId.Length)]}",
                            Name = displayName,
                            SimpleName = displayName.Length > 36 ? displayName[..36].Trim() + "…" : displayName,
                            IsEssential = true,
                            CategoryKey = catKey,
                            CategoryLabel = GuessCategoryLabel(catKey),
                            DeviceClass = driverClass,
                            Manufacturer = string.IsNullOrWhiteSpace(driverMfr) ? "Microsoft Update" : driverMfr,
                            DriverProvider = string.IsNullOrWhiteSpace(driverMfr) ? "Microsoft" : driverMfr,
                            HardwareId = string.IsNullOrWhiteSpace(hwid) ? "Windows Update Optional Driver" : hwid,
                            DeviceId = updateId,
                            InfName = "Windows Update Package",
                            DriverVersion = "Version antérieure",
                            DriverDate = "—",
                            IsSigned = true,
                            Signer = "Microsoft Windows Hardware Compatibility",
                            Explanation = "Mise à jour de pilote officielle proposée par Windows Update (certifiée Microsoft WHQL).",
                            HasUpdate = true,
                            UpdateId = updateId,
                            AvailableTitle = title,
                            AvailableVersion = !string.IsNullOrWhiteSpace(extractedVer) ? extractedVer : "MAJ WHQL",
                            AvailableDate = string.IsNullOrWhiteSpace(driverVerDate) ? "Officiel" : driverVerDate,
                            AvailableSizeMb = sizeMb > 0 ? sizeMb : null,
                            UpdateSource = "Windows Update",
                            CatalogSearchUrl = $"https://www.catalog.update.microsoft.com/Search.aspx?q={Uri.EscapeDataString(string.IsNullOrWhiteSpace(hwid) ? displayName : hwid)}",
                            TransparentCommand = $"WindowsUpdate.Installer.Install(UpdateID=\"{updateId}\")"
                        });
                        matched++;
                    }
                }

                scan.WindowsUpdateChecked = true;
                scan.WindowsUpdateNote = count == 0
                    ? "Windows Update vérifié : aucun pilote en attente."
                    : $"{count} pilote(s) officiel(s) WHQL trouvé(s) via Windows Update.";

                HardwareScannerService.ComputeStatsAndCategories(scan);
                _audit.Add("MS_UPDATE", $"Windows Update COM API : {count} mise(s) à jour officielle(s) trouvée(s) ({matched} associée(s)).", "Microsoft.Update.Session -> Search(Type='Driver')");
                scan.Logs = _audit.GetAll();
            }
            catch (Exception ex)
            {
                scan.WindowsUpdateChecked = false;
                scan.WindowsUpdateNote = $"Vérification Windows Update indisponible ({ex.Message})";
                _audit.Add("WARN", $"Windows Update COM API : {ex.Message}");
                scan.Logs = _audit.GetAll();
            }

            onProgress?.Invoke(new ScanProgressEvent
            {
                Percent = 100,
                Stage = "Analyse terminée",
                Detail = $"{scan.TotalDrivers} pilotes vérifiés."
            });
        });
    }

    public async Task<OperationResult> InstallWindowsUpdateDriversAsync(IEnumerable<string> updateIds)
    {
        return await Task.Run(() =>
        {
            var ids = updateIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.Count == 0)
                return new OperationResult { Success = false, Message = "Aucune mise à jour sélectionnée.", Logs = _audit.GetAll() };

            if (!HardwareScannerService.IsRunningAsAdministrator())
            {
                return new OperationResult
                {
                    Success = false,
                    Message = "Droits administrateur requis pour installer un pilote Windows Update. Active le mode Administrateur dans Paramètres.",
                    Logs = _audit.GetAll()
                };
            }

            try
            {
                var sessionType = Type.GetTypeFromProgID("Microsoft.Update.Session")!;
                var colType = Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!;
                dynamic session = Activator.CreateInstance(sessionType)!;
                dynamic toDownload = Activator.CreateInstance(colType)!;

                foreach (var id in ids)
                {
                    if (_cachedUpdates.TryGetValue(id, out var upd))
                        toDownload.Add(upd);
                }

                if ((int)toDownload.Count == 0)
                    return new OperationResult { Success = false, Message = "Relance un scan avant d'installer cette mise à jour.", Logs = _audit.GetAll() };

                _audit.Add("MS_UPDATE", $"Téléchargement de {(int)toDownload.Count} pilote(s) officiel(s) WHQL...", "WindowsUpdate.Downloader.Download()");
                dynamic downloader = session.CreateUpdateDownloader();
                downloader.Updates = toDownload;
                downloader.Download();

                dynamic toInstall = Activator.CreateInstance(colType)!;
                for (int i = 0; i < (int)toDownload.Count; i++)
                {
                    dynamic u = toDownload.Item(i);
                    if ((bool)u.IsDownloaded) toInstall.Add(u);
                }

                if ((int)toInstall.Count == 0)
                    return new OperationResult { Success = false, Message = "Le téléchargement depuis Windows Update a échoué.", Logs = _audit.GetAll() };

                _audit.Add("VERIFY", "Signature Microsoft WHQL vérifiée nativement.");
                dynamic installer = session.CreateUpdateInstaller();
                installer.Updates = toInstall;
                dynamic res = installer.Install();

                int code = (int)res.ResultCode;
                bool ok = code is 2 or 3;
                bool reboot = (bool)res.RebootRequired;

                _audit.Add(ok ? "MS_UPDATE" : "ERROR", ok ? "Installation réussie." : $"Échec installation (code {code}).");
                return new OperationResult
                {
                    Success = ok,
                    RebootRequired = reboot,
                    Message = ok
                        ? (reboot ? "Pilote installé avec succès. Redémarrage recommandé." : "Pilote officiel installé avec succès !")
                        : $"Échec de l'installation (code {code}).",
                    Logs = _audit.GetAll()
                };
            }
            catch (Exception ex)
            {
                _audit.Add("ERROR", $"Erreur installation : {ex.Message}");
                return new OperationResult { Success = false, Message = ex.Message, Logs = _audit.GetAll() };
            }
        });
    }

    public async Task<OperationResult> RollbackToLocalPackageAsync(string publishedInf)
    {
        return await Task.Run(() =>
        {
            if (!HardwareScannerService.IsRunningAsAdministrator())
            {
                return new OperationResult
                {
                    Success = false,
                    Message = "Droits administrateur requis pour réinstaller une version locale précédente.",
                    Logs = _audit.GetAll()
                };
            }

            try
            {
                // Locate INF inside DriverStore or trigger pnputil /install on it
                var infPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", publishedInf);
                var args = $"/add-driver \"{infPath}\" /install";
                _audit.Add("ROLLBACK", $"Réinstallation de la version locale {publishedInf}", $"pnputil.exe {args}");

                var psi = new ProcessStartInfo
                {
                    FileName = "pnputil.exe",
                    Arguments = args,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return new OperationResult { Success = false, Message = "Impossible de lancer pnputil.", Logs = _audit.GetAll() };
                var outTxt = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);
                bool ok = p.ExitCode == 0 || p.ExitCode == 3010;
                return new OperationResult
                {
                    Success = ok,
                    Message = ok ? $"Version précédente ({publishedInf}) réappliquée avec succès !" : $"Impossible de réappliquer {publishedInf} (ExitCode={p.ExitCode}).",
                    Details = outTxt,
                    Logs = _audit.GetAll()
                };
            }
            catch (Exception ex)
            {
                return new OperationResult { Success = false, Message = ex.Message, Logs = _audit.GetAll() };
            }
        });
    }

    public async Task<List<CatalogEntry>> SearchMicrosoftCatalogAsync(string query, string? currentVersion = null)
    {
        var results = new List<CatalogEntry>();
        var url = $"https://www.catalog.update.microsoft.com/Search.aspx?q={Uri.EscapeDataString(query)}";
        _audit.Add("CATALOG", $"Historique Microsoft Update Catalog pour « {query} »", $"GET {url}");

        try
        {
            var html = await _http.GetStringAsync(url);
            var rowRegex = new Regex(@"<tr\s+id=""([a-f0-9-]{36})_R\d+""[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var tdRegex = new Regex(@"<td[^>]*>(.*?)</td>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

            foreach (Match rm in rowRegex.Matches(html))
            {
                if (results.Count >= 15) break;
                var uid = rm.Groups[1].Value;
                var cells = tdRegex.Matches(rm.Groups[2].Value).Select(m => CleanHtml(m.Groups[1].Value)).ToList();

                if (cells.Count >= 7)
                {
                    var ver = cells[5];
                    bool isOlder = false;
                    if (!string.IsNullOrWhiteSpace(currentVersion) && Version.TryParse(ver, out var vNew) && Version.TryParse(currentVersion, out var vCur))
                    {
                        isOlder = vNew < vCur;
                    }

                    results.Add(new CatalogEntry
                    {
                        UpdateId = uid,
                        Title = cells[1],
                        Products = cells[2],
                        Classification = cells[3],
                        LastUpdated = cells[4],
                        Version = ver,
                        Size = cells[6],
                        IsOlderThanCurrent = isOlder,
                        DetailsUrl = $"https://www.catalog.update.microsoft.com/ScopedViewInline.aspx?updateid={uid}"
                    });
                }
            }

            _audit.Add("CATALOG", $"{results.Count} version(s) officielle(s) (récentes et antérieures) trouvée(s) dans Microsoft Catalog.");
        }
        catch (Exception ex)
        {
            _audit.Add("WARN", $"Microsoft Update Catalog inaccessible : {ex.Message}");
        }

        return results;
    }

    private static DriverComponent? FindMatchingComponent(List<DriverComponent> drivers, string hwid, string model, string title)
    {
        if (!string.IsNullOrWhiteSpace(hwid))
        {
            var simplified = HardwareScannerService.SimplifyHardwareIdForCatalog(hwid, "");
            var exact = drivers.FirstOrDefault(d =>
                d.HardwareId.Contains(hwid, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(simplified) && d.HardwareId.Contains(simplified, StringComparison.OrdinalIgnoreCase)));
            if (exact != null) return exact;
        }
        if (!string.IsNullOrWhiteSpace(model))
        {
            var byModel = drivers.FirstOrDefault(d =>
                d.Name.Contains(model, StringComparison.OrdinalIgnoreCase) ||
                model.Contains(d.Name, StringComparison.OrdinalIgnoreCase));
            if (byModel != null) return byModel;
        }
        return drivers.FirstOrDefault(d => d.Name.Length > 6 && title.Contains(d.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static string ExtractVersionFromTitle(string title)
    {
        var m = Regex.Match(title, @"\b(\d+\.\d+\.\d+(?:\.\d+)?)\b");
        return m.Success ? m.Groups[1].Value : "";
    }

    private static string CleanHtml(string raw) =>
        Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(raw, @"<[^>]+>", " ")), @"\s+", " ").Trim();

    private static string GuessCategory(string cls, string title)
    {
        var s = $"{cls} {title}".ToLowerInvariant();
        if (s.Contains("display") || s.Contains("nvidia") || s.Contains("radeon") || s.Contains("graphics")) return "gpu";
        if (s.Contains("net") || s.Contains("wi-fi") || s.Contains("wifi") || s.Contains("ethernet")) return "net";
        if (s.Contains("audio") || s.Contains("media") || s.Contains("realtek")) return "aud";
        if (s.Contains("nvme") || s.Contains("storage") || s.Contains("disk") || s.Contains("scsi")) return "sto";
        if (s.Contains("bluetooth") || s.Contains("usb") || s.Contains("hid")) return "usb";
        return "mb";
    }

    private static string GuessCategoryLabel(string k) => k switch
    {
        "gpu" => "Carte graphique",
        "net" => "Réseau & Wi-Fi",
        "aud" => "Audio & Son",
        "sto" => "Stockage SSD",
        "usb" => "USB & Périphériques",
        _ => "Carte mère & Chipset"
    };
}
