using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using DRIVR.Models;

namespace DRIVR.Services;

/// <summary>
/// 100% native Windows App Updater powered by Microsoft's built-in `winget` CLI.
/// Zero third-party servers, zero ads, silent official updates.
/// </summary>
public sealed class WingetService
{
    private readonly AuditLogService _audit;

    public WingetService(AuditLogService audit)
    {
        _audit = audit;
    }

    public async Task<WingetScanResult> CheckAppUpdatesAsync()
    {
        return await Task.Run(() =>
        {
            var result = new WingetScanResult();
            try
            {
                var (code, stdout, stderr) = RunWinget("upgrade --accept-source-agreements --disable-interactivity");
                if (code == -1)
                {
                    result.WingetAvailable = false;
                    result.StatusNote = "Le gestionnaire natif Windows (winget) n'est pas installé sur ce PC.";
                    return result;
                }

                var updates = ParseWingetUpgradeOutput(stdout);
                result.Updates = updates;
                result.StatusNote = updates.Count > 0
                    ? $"{updates.Count} application(s) peuvent être mises à jour via Windows Winget."
                    : "Toutes tes applications détectées sont déjà à jour !";

                _audit.Add("WINGET", result.StatusNote, "winget upgrade --accept-source-agreements");
            }
            catch (Exception ex)
            {
                result.WingetAvailable = false;
                result.StatusNote = $"Impossible de consulter winget : {ex.Message}";
            }
            return result;
        });
    }

    public async Task<OperationResult> UpgradePackageAsync(string packageId, string appName)
    {
        return await Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(packageId))
                return new OperationResult { Success = false, Message = "Identifiant d'application invalide.", Logs = _audit.GetAll() };

            // Security: strict package ID character allowlist
            if (!Regex.IsMatch(packageId, @"^[A-Za-z0-9._\-+]+$"))
                return new OperationResult { Success = false, Message = "Identifiant de paquet refusé par sécurité.", Logs = _audit.GetAll() };

            var args = $"upgrade --id {packageId} --exact --silent --accept-package-agreements --accept-source-agreements --disable-interactivity";
            var (code, stdout, stderr) = RunWinget(args, timeoutMs: 240_000);

            bool ok = code == 0;
            var msg = ok
                ? $"{appName} a été mis à jour avec succès."
                : $"Mise à jour de {appName} incomplète (code {code}). Ferme l'application si elle est ouverte puis réessaie.";

            _audit.Add("WINGET", msg, $"winget {args}");
            return new OperationResult { Success = ok, Message = msg, Logs = _audit.GetAll() };
        });
    }

    private static List<WingetAppUpdate> ParseWingetUpgradeOutput(string stdout)
    {
        var list = new List<WingetAppUpdate>();
        if (string.IsNullOrWhiteSpace(stdout)) return list;

        var lines = stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        int sepIdx = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length >= 25 && trimmed.All(c => c == '-'))
            {
                sepIdx = i;
                break;
            }
        }

        if (sepIdx <= 0) return list;

        // Parse rows below the dashed separator using multi-space splitting (robust across FR/EN locales and truncated Unicode names)
        for (int i = sepIdx + 1; i < lines.Length; i++)
        {
            var raw = lines[i].Trim();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            // Stop at footer summary line (e.g. "5 mises à niveau disponibles." / "5 upgrades available.")
            if (Regex.IsMatch(raw, @"^\d+\s+(mise|upgrade|package|paquet)", RegexOptions.IgnoreCase)) break;
            if (raw.StartsWith("Les paquets suivants", StringComparison.OrdinalIgnoreCase) ||
                raw.StartsWith("The following packages", StringComparison.OrdinalIgnoreCase)) break;

            // Split columns separated by 2+ spaces
            var cols = Regex.Split(raw, @"\s{2,}").Where(c => !string.IsNullOrWhiteSpace(c)).ToArray();
            if (cols.Length < 4) continue;

            string source = cols.Length >= 5 ? cols[^1] : "winget";
            string avail = cols.Length >= 5 ? cols[^2] : cols[^1];
            string inst  = cols.Length >= 5 ? cols[^3] : cols[^2];
            string id    = cols.Length >= 5 ? cols[^4] : cols[^3];
            string name  = string.Join(" ", cols.Take(cols.Length >= 5 ? cols.Length - 4 : cols.Length - 3)).Trim();

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) continue;
            if (inst.Contains("Unknown", StringComparison.OrdinalIgnoreCase) || inst.Contains("Inconnu", StringComparison.OrdinalIgnoreCase))
                continue;
            // Filter out truncated IDs with ellipsis
            if (id.EndsWith("…") || id.EndsWith("...")) continue;

            list.Add(new WingetAppUpdate
            {
                Name = name.TrimEnd('…').Trim(),
                PackageId = id.Trim(),
                InstalledVersion = inst.Trim(),
                AvailableVersion = avail.Trim(),
                Source = source.Trim()
            });
        }

        return list;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunWinget(string arguments, int timeoutMs = 45_000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "winget.exe",
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "", "");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                return (-2, "", "Timeout");
            }
            return (p.ExitCode, outTask.Result, errTask.Result);
        }
        catch
        {
            return (-1, "", "winget not found");
        }
    }
}
