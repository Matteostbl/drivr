using System.Diagnostics;
using DRIVR.Models;

namespace DRIVR.Services;

public sealed class DriverMaintenanceService
{
    private readonly AuditLogService _audit;

    public DriverMaintenanceService(AuditLogService audit)
    {
        _audit = audit;
    }

    public async Task<OperationResult> ExportAllDriversAsync(string targetFolder)
    {
        try
        {
            Directory.CreateDirectory(targetFolder);
            var args = $"/export-driver * \"{targetFolder}\"";
            var cmdDisplay = $"pnputil.exe {args}";
            _audit.Add("BACKUP", $"Export de tous les pilotes tiers vers {targetFolder}", cmdDisplay);

            var (ok, output) = await RunElevatedAwareAsync("pnputil.exe", args, requireAdmin: false);
            var infCount = Directory.Exists(targetFolder)
                ? Directory.GetFiles(targetFolder, "*.inf", SearchOption.AllDirectories).Length
                : 0;

            if (ok || infCount > 0)
            {
                _audit.Add("BACKUP", $"Sauvegarde terminée : {infCount} paquet(s) de pilotes exporté(s) dans {targetFolder}");
                return new OperationResult
                {
                    Success = true,
                    Message = $"Sauvegarde réussie : {infCount} pilotes exportés dans {targetFolder}",
                    Details = output,
                    Command = cmdDisplay,
                    Logs = _audit.GetAll()
                };
            }

            return new OperationResult
            {
                Success = false,
                Message = "Impossible d'exporter les pilotes (vérifie les droits d'accès au dossier).",
                Details = output,
                Command = cmdDisplay,
                Logs = _audit.GetAll()
            };
        }
        catch (Exception ex)
        {
            _audit.Add("ERROR", $"Erreur export pilotes : {ex.Message}");
            return new OperationResult { Success = false, Message = ex.Message, Logs = _audit.GetAll() };
        }
    }

    public async Task<OperationResult> ExportSingleDriverAsync(string infName, string targetFolder)
    {
        try
        {
            Directory.CreateDirectory(targetFolder);
            var args = $"/export-driver {infName} \"{targetFolder}\"";
            var cmdDisplay = $"pnputil.exe {args}";
            _audit.Add("BACKUP", $"Export du pilote {infName} vers {targetFolder}", cmdDisplay);

            var (ok, output) = await RunElevatedAwareAsync("pnputil.exe", args, requireAdmin: false);
            return new OperationResult
            {
                Success = ok,
                Message = ok
                    ? $"Pilote {infName} sauvegardé dans {targetFolder}"
                    : $"Échec export de {infName} (seuls les pilotes tiers oem*.inf sont exportables via pnputil).",
                Details = output,
                Command = cmdDisplay,
                Logs = _audit.GetAll()
            };
        }
        catch (Exception ex)
        {
            _audit.Add("ERROR", $"Erreur export {infName} : {ex.Message}");
            return new OperationResult { Success = false, Message = ex.Message, Logs = _audit.GetAll() };
        }
    }

    public async Task<OperationResult> RestoreDriversFromFolderAsync(string sourceFolder)
    {
        try
        {
            if (!Directory.Exists(sourceFolder))
            {
                return new OperationResult { Success = false, Message = "Le dossier sélectionné est introuvable.", Logs = _audit.GetAll() };
            }

            var infCount = Directory.GetFiles(sourceFolder, "*.inf", SearchOption.AllDirectories).Length;
            if (infCount == 0)
            {
                return new OperationResult { Success = false, Message = "Aucun fichier .inf trouvé dans ce dossier.", Logs = _audit.GetAll() };
            }

            var args = $"/add-driver \"{Path.Combine(sourceFolder, "*.inf")}\" /subdirs /install";
            var cmdDisplay = $"pnputil.exe {args}";
            _audit.Add("PNPUTIL", $"Restauration de {infCount} pilote(s) depuis {sourceFolder}", cmdDisplay);

            var (ok, output) = await RunElevatedAwareAsync("pnputil.exe", args, requireAdmin: true);
            _audit.Add(ok ? "PNPUTIL" : "ERROR", ok ? $"Restauration terminée ({infCount} fichiers .inf traités)." : "Restauration annulée ou échouée.");

            return new OperationResult
            {
                Success = ok,
                Message = ok
                    ? $"Restauration lancée et terminée ({infCount} fichiers .inf traités)."
                    : "La restauration a été annulée (UAC) ou a rencontré une erreur.",
                Details = output,
                Command = cmdDisplay,
                Logs = _audit.GetAll()
            };
        }
        catch (Exception ex)
        {
            _audit.Add("ERROR", $"Erreur restauration : {ex.Message}");
            return new OperationResult { Success = false, Message = ex.Message, Logs = _audit.GetAll() };
        }
    }

    public async Task<OperationResult> CreateRestorePointAsync()
    {
        var label = $"DRIVR_PreUpdate_{DateTime.Now:yyyyMMdd_HHmm}";
        var psCmd = $"Checkpoint-Computer -Description '{label}' -RestorePointType MODIFY_SETTINGS";
        _audit.Add("RESTORE", $"Création du point de restauration Windows « {label} »", $"powershell -Command \"{psCmd}\"");

        try
        {
            var (ok, output) = await RunElevatedAwareAsync(
                "powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -Command \"{psCmd}\"",
                requireAdmin: true
            );

            if (ok)
            {
                _audit.Add("RESTORE", $"Point de restauration Windows créé : {label}");
                return new OperationResult
                {
                    Success = true,
                    Message = $"Point de restauration créé : {label}",
                    Details = output,
                    Command = psCmd,
                    Logs = _audit.GetAll()
                };
            }

            _audit.Add("WARN", "Point de restauration non créé (la Protection Système Windows doit être activée sur C: ou droits UAC refusés).");
            return new OperationResult
            {
                Success = false,
                Message = "Impossible de créer le point de restauration (vérifie que la Protection du système est activée sur C: et accepte la demande administrateur).",
                Details = output,
                Command = psCmd,
                Logs = _audit.GetAll()
            };
        }
        catch (Exception ex)
        {
            _audit.Add("ERROR", $"Erreur point de restauration : {ex.Message}");
            return new OperationResult { Success = false, Message = ex.Message, Logs = _audit.GetAll() };
        }
    }

    private static async Task<(bool Ok, string Output)> RunElevatedAwareAsync(string fileName, string arguments, bool requireAdmin)
    {
        bool isAdmin = HardwareScannerService.IsRunningAsAdministrator();

        if (requireAdmin && !isAdmin)
        {
            // Trigger clean Windows UAC elevation prompt for this single sensitive operation
            var psiElevated = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psiElevated);
            if (proc == null) return (false, "Impossible de démarrer le processus élevé.");
            await proc.WaitForExitAsync();
            return (proc.ExitCode == 0 || proc.ExitCode == 3010, $"ExitCode={proc.ExitCode}");
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        using var p = Process.Start(psi);
        if (p == null) return (false, "Impossible de lancer la commande.");

        var stdoutTask = p.StandardOutput.ReadToEndAsync();
        var stderrTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();

        var combined = (await stdoutTask + "\n" + await stderrTask).Trim();
        return (p.ExitCode == 0 || p.ExitCode == 3010, combined);
    }
}
