using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using DRIVR.Models;

namespace DRIVR.Services;

public sealed class SystemCleanerService
{
    private readonly AuditLogService _audit;
    // Remember files & Driver Store packages that Windows actively refused to delete during this session
    // so we immediately report 0 Mo instead of re-listing undeletable items.
    private readonly ConcurrentDictionary<string, byte> _undeletablePaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _protectedInfs = new(StringComparer.OrdinalIgnoreCase);

    public SystemCleanerService(AuditLogService audit)
    {
        _audit = audit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    private const uint DELETE_ACCESS = 0x00010000;
    private const uint FILE_WRITE_DATA = 0x00000002;
    private const uint FILE_WRITE_ATTRIBUTES = 0x00000100;
    private const uint OPEN_EXISTING = 3;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint SHERB_NOCONFIRMATION = 0x00000001;
    private const uint SHERB_NOPROGRESSUI = 0x00000002;
    private const uint SHERB_NOSOUND = 0x00000004;

    public async Task<CleanerScanResult> ScanCleanableAsync(List<DriverStorePackage>? knownPackages = null)
    {
        return await Task.Run(() =>
        {
            var res = new CleanerScanResult();
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var userTemp = Path.GetTempPath();
            var winTemp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp");
            var wuCache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download");

            var gpuCacheDirs = new[]
            {
                Path.Combine(localApp, "D3DSCache"),
                Path.Combine(localApp, "AMD", "DxCache"),
                Path.Combine(localApp, "AMD", "GLCache"),
                Path.Combine(localApp, "NVIDIA", "DXCache"),
                Path.Combine(localApp, "NVIDIA", "GLCache"),
                Path.Combine(localApp, "NVIDIA Corporation", "NV_Cache"),
            };

            bool isAdmin = HardwareScannerService.IsRunningAsAdministrator();
            res.Categories.Add(MeasureDirCategory("user_temp", "Fichiers temporaires utilisateur", "Caches temporaires créés par les applications (sans risque).", userTemp, new[] { userTemp }, true, needsAdmin: false, isAdmin));
            res.Categories.Add(MeasureDirCategory("win_temp", "Fichiers temporaires Windows", "Anciens fichiers d'installation et logs temporaires système.", winTemp, new[] { winTemp }, true, needsAdmin: true, isAdmin));
            res.Categories.Add(MeasureDirCategory("gpu_cache", "Cache Shaders GPU (DirectX / AMD / NVIDIA)", "Shaders compilés qui s'accumulent après les mises à jour graphiques (reconstruits automatiquement).", "%LOCALAPPDATA%\\D3DSCache & GPU", gpuCacheDirs, true, needsAdmin: false, isAdmin));
            res.Categories.Add(MeasureDirCategory("wu_cache", "Cache téléchargements Windows Update", "Anciens paquets de mise à jour déjà installés par Windows.", wuCache, new[] { wuCache }, true, needsAdmin: true, isAdmin));

            // Recycle Bin
            var rb = QueryRecycleBin();
            res.Categories.Add(new CleanerCategory
            {
                Id = "recycle_bin",
                Name = "Corbeille Windows",
                Description = "Éléments supprimés en attente dans la corbeille.",
                PathDisplay = "Corbeille système",
                SizeBytes = rb.Bytes,
                SizeFormatted = FormatBytes(rb.Bytes),
                FileCount = (int)Math.Min(int.MaxValue, rb.Items),
                SafeByDefault = false
            });

            // Only list genuinely superseded (replaced by a newer active version) Driver Store packages
            // and exclude any package Windows already protected during this session.
            if (knownPackages != null)
            {
                res.ObsoleteDrivers = knownPackages
                    .Where(p => !p.IsActive && p.IsSuperseded && !_protectedInfs.ContainsKey(p.PublishedName))
                    .OrderByDescending(p => p.SizeBytes)
                    .ToList();
            }

            long fileBytes = res.Categories.Sum(c => c.SizeBytes);
            long drvBytes = res.ObsoleteDrivers.Sum(d => d.SizeBytes);
            res.TotalReclaimableBytes = fileBytes + drvBytes;
            res.TotalReclaimableFormatted = FormatBytes(res.TotalReclaimableBytes);
            res.ObsoleteDriversSizeFormatted = FormatBytes(drvBytes);

            _audit.Add("CLEANER", $"Analyse nettoyage : {res.TotalReclaimableFormatted} récupérables ({res.ObsoleteDrivers.Count} ancien(s) pilote(s) inutilisé(s)).");
            return res;
        });
    }

    public async Task<OperationResult> CleanSelectedCategoriesAsync(List<string> categoryIds)
    {
        return await Task.Run(() =>
        {
            long freedBytes = 0;
            int deletedFiles = 0;
            int skippedLocked = 0;
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            bool isAdmin = HardwareScannerService.IsRunningAsAdministrator();

            foreach (var id in categoryIds)
            {
                switch (id)
                {
                    case "user_temp":
                        var r1 = CleanDirectorySafe(Path.GetTempPath());
                        freedBytes += r1.Bytes; deletedFiles += r1.Files; skippedLocked += r1.Locked;
                        break;
                    case "win_temp":
                        var r2 = CleanDirectorySafe(Path.Combine(winDir, "Temp"));
                        freedBytes += r2.Bytes; deletedFiles += r2.Files; skippedLocked += r2.Locked;
                        break;
                    case "wu_cache":
                        var wuDir = Path.Combine(winDir, "SoftwareDistribution", "Download");
                        var r3 = CleanWindowsUpdateCache(wuDir, isAdmin);
                        freedBytes += r3.Bytes; deletedFiles += r3.Files; skippedLocked += r3.Locked;
                        break;
                    case "gpu_cache":
                        foreach (var dir in new[]
                        {
                            Path.Combine(localApp, "D3DSCache"),
                            Path.Combine(localApp, "AMD", "DxCache"),
                            Path.Combine(localApp, "AMD", "GLCache"),
                            Path.Combine(localApp, "NVIDIA", "DXCache"),
                            Path.Combine(localApp, "NVIDIA", "GLCache"),
                            Path.Combine(localApp, "NVIDIA Corporation", "NV_Cache"),
                        })
                        {
                            var r = CleanDirectorySafe(dir);
                            freedBytes += r.Bytes; deletedFiles += r.Files; skippedLocked += r.Locked;
                        }
                        break;
                    case "recycle_bin":
                        var rbBefore = QueryRecycleBin();
                        SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                        freedBytes += rbBefore.Bytes;
                        deletedFiles += (int)Math.Min(int.MaxValue, rbBefore.Items);
                        break;
                }
            }

            var lockNote = skippedLocked > 0
                ? $" ({skippedLocked} fichier(s) actuellement utilisé(s) par Windows ignoré(s) par sécurité)"
                : "";
            var msg = deletedFiles > 0
                ? $"Nettoyage terminé : {FormatBytes(freedBytes)} libérés ({deletedFiles} fichier(s) supprimé(s)){lockNote}."
                : (skippedLocked > 0
                    ? $"Tout ce qui pouvait être supprimé est déjà propre{lockNote}."
                    : "Tout est déjà propre, aucun fichier temporaire à supprimer.");

            _audit.Add("CLEANER", msg, $"Nettoyage local ({string.Join(", ", categoryIds)})");
            return new OperationResult { Success = true, Message = msg, Logs = _audit.GetAll() };
        });
    }

    public async Task<OperationResult> RemoveObsoleteDriversAsync(List<string> publishedInfNames)
    {
        return await Task.Run(() =>
        {
            if (publishedInfNames.Count == 0)
                return new OperationResult { Success = false, Message = "Aucun ancien pilote sélectionné.", Logs = _audit.GetAll() };

            if (!HardwareScannerService.IsRunningAsAdministrator())
            {
                return new OperationResult
                {
                    Success = false,
                    Message = "Droits administrateur requis pour supprimer d'anciens paquets du Driver Store. Clique sur « Passer en Administrateur ».",
                    Logs = _audit.GetAll()
                };
            }

            int removed = 0;
            int protectedCount = 0;
            foreach (var oem in publishedInfNames)
            {
                // Strict safety guard: ONLY allow oemXX.inf third-party packages, NEVER force-delete an active driver!
                if (!Regex.IsMatch(oem, @"^oem\d+\.inf$", RegexOptions.IgnoreCase)) continue;

                var psi = new ProcessStartInfo
                {
                    FileName = "pnputil.exe",
                    Arguments = $"/delete-driver {oem}",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) continue;
                p.WaitForExit(15000);
                if (p.ExitCode == 0) removed++;
                else
                {
                    protectedCount++;
                    _protectedInfs.TryAdd(oem, 0);
                }
            }

            var protNote = protectedCount > 0
                ? $" ({protectedCount} protégé(s) par Windows car encore référencé(s))"
                : "";
            var msg = removed > 0
                ? $"{removed} ancien(s) paquet(s) de pilotes inutilisés supprimé(s) proprement du Driver Store{protNote}."
                : "Aucun paquet supprimé (Windows protège automatiquement les pilotes encore liés à un périphérique).";

            _audit.Add("PNPUTIL", msg, $"pnputil /delete-driver ({string.Join(", ", publishedInfNames.Take(5))})");
            return new OperationResult { Success = removed > 0, Message = msg, Logs = _audit.GetAll() };
        });
    }

    public static List<DriverStorePackage> EnumerateDriverStorePackages(HashSet<string> activeInfNames)
    {
        var list = new List<DriverStorePackage>();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "pnputil.exe",
                Arguments = "/enum-drivers /devices",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return list;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(12000);

            // Split blocks separated by blank lines (language-agnostic parsing for FR/EN Windows!)
            var blocks = Regex.Split(output, @"\r?\n\s*\r?\n");
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var repoDir = Path.Combine(winDir, "System32", "DriverStore", "FileRepository");
            var infDir = Path.Combine(winDir, "INF");

            // Pre-index FileRepository folders once so each oemXX.inf claims a unique folder (no double-counting!)
            var repoPool = new Dictionary<string, List<(string Path, DateTime LastWriteUtc)>>(StringComparer.OrdinalIgnoreCase);
            if (Directory.Exists(repoDir))
            {
                try
                {
                    foreach (var dir in Directory.EnumerateDirectories(repoDir))
                    {
                        var name = Path.GetFileName(dir);
                        var infIdx = name.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
                        if (infIdx <= 0) continue;
                        var key = name[..(infIdx + 4)]; // e.g. "nv_dispi.inf"
                        if (!repoPool.TryGetValue(key, out var bucket))
                        {
                            bucket = new List<(string, DateTime)>();
                            repoPool[key] = bucket;
                        }
                        DateTime lwt = DateTime.MinValue;
                        try { lwt = Directory.GetLastWriteTimeUtc(dir); } catch { }
                        bucket.Add((dir, lwt));
                    }
                }
                catch { }
            }

            foreach (var block in blocks)
            {
                var lines = block.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length < 4) continue;

                string pub = "", orig = "", provider = "", cls = "", ver = "", date = "";
                bool hasAttachedDevice = false;

                foreach (var line in lines)
                {
                    var trimmed = line.Trim();
                    if (Regex.IsMatch(trimmed, @"^(Appareils|Devices)\s*:", RegexOptions.IgnoreCase))
                    {
                        hasAttachedDevice = true;
                        continue;
                    }
                    // Ignore indented device detail lines under "Appareils :" / "Devices:"
                    if (hasAttachedDevice) continue;

                    var idx = line.IndexOf(':');
                    if (idx <= 0) continue;
                    var key = line[..idx].Trim().ToLowerInvariant();
                    var val = line[(idx + 1)..].Trim();

                    if (val.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(val, @"^oem\d+\.inf$", RegexOptions.IgnoreCase) && string.IsNullOrEmpty(pub))
                        pub = val;
                    else if (val.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(orig))
                        orig = val;
                    else if (key.Contains("fournisseur") || key.Contains("provider"))
                        provider = val;
                    else if (key.Contains("nom de la classe") || key.Contains("class name"))
                        cls = val;
                    else if (key.Contains("version") && !key.Contains("whcp"))
                    {
                        // Format: "10/18/2024 32.0.21030.2001"
                        var parts = val.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2) { date = parts[0]; ver = parts[1]; }
                        else ver = val;
                    }
                }

                if (string.IsNullOrEmpty(pub)) continue;
                bool isActive = hasAttachedDevice || activeInfNames.Contains(pub);

                // Match this specific oemXX.inf to its unique FileRepository folder by closest timestamp
                long sz = 0;
                if (!string.IsNullOrEmpty(orig) && repoPool.TryGetValue(orig, out var candidates) && candidates.Count > 0)
                {
                    try
                    {
                        var oemPath = Path.Combine(infDir, pub);
                        DateTime oemTime = File.Exists(oemPath) ? File.GetLastWriteTimeUtc(oemPath) : DateTime.MinValue;

                        int bestIdx = 0;
                        if (oemTime != DateTime.MinValue && candidates.Count > 1)
                        {
                            long bestDiff = long.MaxValue;
                            for (int i = 0; i < candidates.Count; i++)
                            {
                                var diff = Math.Abs((candidates[i].LastWriteUtc - oemTime).Ticks);
                                if (diff < bestDiff)
                                {
                                    bestDiff = diff;
                                    bestIdx = i;
                                }
                            }
                        }

                        var chosen = candidates[bestIdx];
                        candidates.RemoveAt(bestIdx);
                        sz = GetDirSizeFast(chosen.Path, 200);
                    }
                    catch { }
                }

                list.Add(new DriverStorePackage
                {
                    PublishedName = pub,
                    OriginalName = string.IsNullOrEmpty(orig) ? pub : orig,
                    Provider = string.IsNullOrEmpty(provider) ? "Tiers" : provider,
                    ClassName = string.IsNullOrEmpty(cls) ? "Système" : cls,
                    Version = string.IsNullOrEmpty(ver) ? "—" : ver,
                    Date = date,
                    IsActive = isActive,
                    SizeBytes = sz,
                    SizeFormatted = sz > 0 ? FormatBytes(sz) : "< 1 Mo",
                    Reason = isActive ? "Utilisé actuellement" : "Ancien paquet non actif dans Driver Store"
                });
            }

            // Mark packages as superseded ONLY when an active package has the EXACT same OriginalName (e.g. nv_dispi.inf)
            // and this package has no attached devices — guaranteeing 100% safe & real deletion via pnputil.
            var activeOrigNames = list.Where(x => x.IsActive && !string.IsNullOrWhiteSpace(x.OriginalName))
                .Select(x => x.OriginalName.ToLowerInvariant())
                .ToHashSet();

            foreach (var pkg in list.Where(x => !x.IsActive))
            {
                if (activeOrigNames.Contains(pkg.OriginalName.ToLowerInvariant()))
                {
                    pkg.IsSuperseded = true;
                    pkg.Reason = "Remplacé par une version plus récente";
                }
            }
        }
        catch { }

        return list;
    }

    private CleanerCategory MeasureDirCategory(string id, string name, string desc, string pathDisplay, string[] paths, bool safeDefault, bool needsAdmin, bool isAdmin)
    {
        long cleanableBytes = 0;
        int cleanableFiles = 0;
        long lockedBytes = 0;
        int lockedFiles = 0;

        foreach (var p in paths)
        {
            if (!Directory.Exists(p)) continue;
            var (cb, cf, lb, lf) = MeasureDir(p, needsAdmin && !isAdmin);
            cleanableBytes += cb;
            cleanableFiles += cf;
            lockedBytes += lb;
            lockedFiles += lf;
        }

        return new CleanerCategory
        {
            Id = id,
            Name = name,
            Description = desc,
            PathDisplay = pathDisplay,
            SizeBytes = cleanableBytes,
            SizeFormatted = FormatBytes(cleanableBytes),
            FileCount = cleanableFiles,
            LockedBytes = lockedBytes,
            LockedSizeFormatted = FormatBytes(lockedBytes),
            LockedFileCount = lockedFiles,
            RequiresAdmin = needsAdmin && !isAdmin && lockedFiles > 0,
            SafeByDefault = safeDefault
        };
    }

    private (long CleanBytes, int CleanFiles, long LockedBytes, int LockedFiles) MeasureDir(string root, bool assumeAdminLocked)
    {
        long cleanBytes = 0, lockedBytes = 0;
        int cleanFiles = 0, lockedFiles = 0;
        int totalSeen = 0;

        try
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0 && totalSeen < 12000)
            {
                var cur = stack.Pop();
                if (IsOwnAppTempPath(cur)) continue;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(cur))
                    {
                        totalSeen++;
                        try
                        {
                            var fi = new FileInfo(f);
                            long len = fi.Length;
                            if (assumeAdminLocked || _undeletablePaths.ContainsKey(fi.FullName))
                            {
                                lockedBytes += len;
                                lockedFiles++;
                            }
                            else if (IsFileDeletableNow(fi))
                            {
                                cleanBytes += len;
                                cleanFiles++;
                            }
                            else
                            {
                                lockedBytes += len;
                                lockedFiles++;
                            }
                        }
                        catch { }
                    }
                    foreach (var d in Directory.EnumerateDirectories(cur))
                    {
                        if (!IsOwnAppTempPath(d))
                            stack.Push(d);
                    }
                }
                catch { }
            }
        }
        catch { }
        return (cleanBytes, cleanFiles, lockedBytes, lockedFiles);
    }

    private static bool IsOwnAppTempPath(string path)
    {
        // Never attempt to measure or delete DRIVR's own single-file extraction folder in %TEMP%\.net\DRIVR
        return path.Contains(@"\.net\DRIVR", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFileDeletableNow(FileInfo fi)
    {
        try
        {
            // Ask the Windows kernel directly for DELETE + WRITE_DATA + WRITE_ATTRIBUTES with exclusive share (0).
            // Unlike FileAccess.Read, this accurately catches memory-mapped DLLs/EXEs, TrustedInstaller ACLs,
            // ReadOnly protected files, and active handles so undeletable files report 0 Mo cleanly.
            IntPtr h = CreateFileW(
                fi.FullName,
                DELETE_ACCESS | FILE_WRITE_DATA | FILE_WRITE_ATTRIBUTES,
                0,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (h == INVALID_HANDLE_VALUE)
                return false;

            CloseHandle(h);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private (long Bytes, int Files, int Locked) CleanWindowsUpdateCache(string wuDir, bool isAdmin)
    {
        if (!Directory.Exists(wuDir)) return (0, 0, 0);

        // First attempt normal cleanup
        var first = CleanDirectorySafe(wuDir);
        if (!isAdmin || first.Locked == 0)
            return first;

        // If Admin and Windows Update service holds locks, briefly stop wuauserv, clean, and restart it
        RunServiceCommand("stop wuauserv");
        try
        {
            var second = CleanDirectorySafe(wuDir);
            return (first.Bytes + second.Bytes, first.Files + second.Files, second.Locked);
        }
        finally
        {
            RunServiceCommand("start wuauserv");
        }
    }

    private static void RunServiceCommand(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "net.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(8000);
        }
        catch { }
    }

    private static long GetDirSizeFast(string dir, int maxFiles)
    {
        long total = 0;
        int count = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                if (++count > maxFiles) break;
                try { total += new FileInfo(f).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private (long Bytes, int Files, int Locked) CleanDirectorySafe(string root)
    {
        long freed = 0;
        int deleted = 0;
        int locked = 0;
        if (!Directory.Exists(root)) return (0, 0, 0);

        var visitedDirs = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (IsOwnAppTempPath(cur)) continue;
            if (!cur.Equals(root, StringComparison.OrdinalIgnoreCase))
                visitedDirs.Add(cur);

            try
            {
                foreach (var f in Directory.EnumerateFiles(cur))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        var len = fi.Length;
                        if ((fi.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                            fi.Attributes = FileAttributes.Normal;
                        fi.Delete();
                        _undeletablePaths.TryRemove(fi.FullName, out _);
                        freed += len;
                        deleted++;
                    }
                    catch
                    {
                        locked++;
                        _undeletablePaths.TryAdd(f, 0);
                    }
                }

                foreach (var d in Directory.EnumerateDirectories(cur))
                {
                    if (!IsOwnAppTempPath(d))
                        stack.Push(d);
                }
            }
            catch { }
        }

        // Remove now-empty subdirectories bottom-up (deepest paths first)
        visitedDirs.Sort((a, b) => b.Length.CompareTo(a.Length));
        foreach (var d in visitedDirs)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(d).Any())
                    Directory.Delete(d, false);
            }
            catch { }
        }

        return (freed, deleted, locked);
    }

    private static (long Bytes, long Items) QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBin(null, ref info) == 0)
                return (info.i64Size, info.i64NumItems);
        }
        catch { }
        return (0, 0);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 Mo";
        if (bytes >= 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024 * 1024):0.00} Go";
        if (bytes >= 1024L * 1024)
            return $"{bytes / (1024.0 * 1024):0.0} Mo";
        return $"{Math.Max(1, bytes / 1024)} Ko";
    }
}
