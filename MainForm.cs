using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using DRIVR.Models;
using DRIVR.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace DRIVR;

public sealed class MainForm : Form
{
    private readonly WebView2 _webView;
    private readonly AuditLogService _audit;
    private readonly HardwareScannerService _scanner;
    private readonly WindowsUpdateDriverService _wuService;
    private readonly DriverMaintenanceService _maintenance;
    private readonly SystemCleanerService _cleaner;
    private readonly GpuLiveVersionService _gpuLive;
    private readonly SystemHealthService _health;
    private readonly WingetService _winget;
    private readonly GameOptimizationService _optimizer;
    private readonly Task<CoreWebView2Environment> _webViewEnvTask;
    private readonly Task _extractUiTask;
    private readonly string _uiDir;
    private SystemScanResult? _lastScan;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    private const int WM_NCLBUTTONDOWN = 0xA1;
    private const int HT_CAPTION = 0x2;
    private const int WM_NCHITTEST = 0x84;
    private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MainForm()
    {
        _audit = new AuditLogService();
        _scanner = new HardwareScannerService(_audit);
        _wuService = new WindowsUpdateDriverService(_audit);
        _maintenance = new DriverMaintenanceService(_audit);
        _cleaner = new SystemCleanerService(_audit);
        _gpuLive = new GpuLiveVersionService(_audit);
        _health = new SystemHealthService(_audit);
        _winget = new WingetService(_audit);
        _optimizer = new GameOptimizationService(_audit);

        // Pre-warm WebView2 environment and UI extraction in parallel BEFORE Form.Load!
        var appDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DRIVR"
        );
        _uiDir = Path.Combine(appDataRoot, "ui_v13");
        var webViewDataDir = Path.Combine(appDataRoot, "webview2");
        Directory.CreateDirectory(_uiDir);
        Directory.CreateDirectory(webViewDataDir);

        _extractUiTask = Task.Run(() => ExtractEmbeddedUi(_uiDir));
        _webViewEnvTask = CoreWebView2Environment.CreateAsync(null, webViewDataDir);

        Text = "DRIVR";
        FormBorderStyle = FormBorderStyle.None;
        Width = 1420;
        Height = 900;
        MinimumSize = new Size(1060, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(247, 247, 247);
        Padding = new Padding(4); // Allows smooth edge resize handles on frameless window

        try
        {
            using var iconStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DRIVR.Assets.drivr.ico");
            if (iconStream != null) Icon = new Icon(iconStream);
        }
        catch { }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(247, 247, 247)
        };
        Controls.Add(_webView);

        Load += OnFormLoad;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= 0x00020000; // WS_MINIMIZEBOX for taskbar minimize/restore animations
            cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Native Windows 11 crisp rounded window corners (DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2)
        try
        {
            int pref = 2;
            DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
        }
        catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            var pos = PointToClient(new Point(m.LParam.ToInt32()));
            const int grip = 8;
            bool left = pos.X <= grip;
            bool right = pos.X >= ClientSize.Width - grip;
            bool top = pos.Y <= grip;
            bool bottom = pos.Y >= ClientSize.Height - grip;

            if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
            if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
            if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
            if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
            if (left) { m.Result = (IntPtr)HTLEFT; return; }
            if (right) { m.Result = (IntPtr)HTRIGHT; return; }
            if (top) { m.Result = (IntPtr)HTTOP; return; }
            if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
            return;
        }
        base.WndProc(ref m);
    }

    private async void OnFormLoad(object? sender, EventArgs e)
    {
        try
        {
            await Task.WhenAll(_extractUiTask, _webViewEnvTask);
            var env = await _webViewEnvTask;
            await _webView.EnsureCoreWebView2Async(env);

            var settings = _webView.CoreWebView2.Settings;
            settings.AreDefaultContextMenusEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.AreDevToolsEnabled = true;

            _webView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                "drivr.local",
                _uiDir,
                CoreWebView2HostResourceAccessKind.Allow
            );

            _webView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
            _webView.CoreWebView2.Navigate("https://drivr.local/index.html");
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Impossible d'initialiser l'interface WebView2.\n\nDétail : {ex.Message}",
                "DRIVR — Erreur",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error
            );
        }
    }

    private static void ExtractEmbeddedUi(string uiDir)
    {
        var asm = Assembly.GetExecutingAssembly();
        var files = new[]
        {
            ("DRIVR.UI.index.html", "index.html"),
            ("DRIVR.UI.styles.css", "styles.css"),
            ("DRIVR.UI.app.js", "app.js"),
        };

        foreach (var (resName, fileName) in files)
        {
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream == null) continue;
            var outPath = Path.Combine(uiDir, fileName);

            using var ms = new MemoryStream((int)stream.Length);
            stream.CopyTo(ms);
            var newBytes = ms.ToArray();

            // Skip disk rewrite when embedded asset is already identical (faster repeat launches)
            if (File.Exists(outPath))
            {
                try
                {
                    var existing = File.ReadAllBytes(outPath);
                    if (existing.AsSpan().SequenceEqual(newBytes))
                        continue;
                }
                catch { }
            }

            File.WriteAllBytes(outPath, newBytes);
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string? reqId = null;
        try
        {
            var node = JsonNode.Parse(e.WebMessageAsJson);
            reqId = node?["id"]?.GetValue<string>();
            var action = node?["action"]?.GetValue<string>() ?? "";
            var payload = node?["payload"];

            // Instant UI window chrome controls (macOS traffic lights & titlebar drag)
            switch (action)
            {
                case "windowDrag":
                    BeginInvoke(() =>
                    {
                        ReleaseCapture();
                        SendMessage(Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
                    });
                    SendResponse(reqId, true, new { dragged = true });
                    return;

                case "windowClose":
                    BeginInvoke(Close);
                    SendResponse(reqId, true, new { closed = true });
                    return;

                case "windowMinimize":
                    BeginInvoke(() => WindowState = FormWindowState.Minimized);
                    SendResponse(reqId, true, new { minimized = true });
                    return;

                case "windowMaximize":
                    BeginInvoke(() =>
                    {
                        if (WindowState == FormWindowState.Maximized)
                        {
                            WindowState = FormWindowState.Normal;
                            Padding = new Padding(4);
                        }
                        else
                        {
                            Padding = new Padding(0);
                            MaximumSize = Screen.FromHandle(Handle).WorkingArea.Size;
                            WindowState = FormWindowState.Maximized;
                        }
                    });
                    SendResponse(reqId, true, new { maximized = WindowState == FormWindowState.Maximized });
                    return;

                case "setTheme":
                    var dark = payload?["dark"]?.GetValue<bool>() ?? false;
                    BeginInvoke(() =>
                    {
                        var bg = dark ? Color.FromArgb(15, 15, 15) : Color.FromArgb(247, 247, 247);
                        if (BackColor != bg)
                        {
                            BackColor = bg;
                            _webView.DefaultBackgroundColor = bg;
                            Invalidate(true);
                        }
                    });
                    SendResponse(reqId, true, new { dark });
                    return;
            }

            object? data = action switch
            {
                "scan" => await HandleScanAsync(payload?["includeWindowsUpdate"]?.GetValue<bool>() ?? true),
                "searchCatalog" => await _wuService.SearchMicrosoftCatalogAsync(
                    payload?["query"]?.GetValue<string>() ?? "",
                    payload?["currentVersion"]?.GetValue<string>()
                ),
                "installUpdate" => await HandleInstallUpdateAsync(
                    payload?["updateId"]?.GetValue<string>() ?? "",
                    payload?["createRestorePoint"]?.GetValue<bool>() ?? false
                ),
                "installAllUpdates" => await HandleInstallAllUpdatesAsync(
                    payload?["createRestorePoint"]?.GetValue<bool>() ?? true
                ),
                "rollbackLocalDriver" => await _wuService.RollbackToLocalPackageAsync(
                    payload?["publishedInf"]?.GetValue<string>() ?? ""
                ),
                "scanCleaner" => await HandleScanCleanerAsync(),
                "runCleaner" => await _cleaner.CleanSelectedCategoriesAsync(
                    payload?["ids"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList() ?? new List<string>()
                ),
                "removeObsoleteDrivers" => await _cleaner.RemoveObsoleteDriversAsync(
                    payload?["infs"]?.AsArray().Select(x => x?.GetValue<string>() ?? "").Where(s => !string.IsNullOrEmpty(s)).ToList() ?? new List<string>()
                ),
                "scanHealth" => await _health.ScanHealthAsync(_lastScan),
                "scanApps" => await _winget.CheckAppUpdatesAsync(),
                "upgradeApp" => await _winget.UpgradePackageAsync(
                    payload?["packageId"]?.GetValue<string>() ?? "",
                    payload?["name"]?.GetValue<string>() ?? "Application"
                ),
                "scanOptimization" => await _optimizer.ScanAsync(),
                "toggleOptimization" => await _optimizer.ToggleTweakAsync(
                    payload?["id"]?.GetValue<string>() ?? "",
                    payload?["enable"]?.GetValue<bool>() ?? true
                ),
                "applyGamingProfile" => await _optimizer.ApplyGamingProfileAsync(),
                "restoreOptimizationDefaults" => await _optimizer.RestoreDefaultsAsync(),
                "toggleStartupApp" => await _optimizer.ToggleStartupAppAsync(
                    payload?["id"]?.GetValue<string>() ?? "",
                    payload?["enable"]?.GetValue<bool>() ?? true
                ),
                "downloadAndInstallVendor" => await _gpuLive.DownloadAndLaunchInstallerAsync(
                    payload?["driverId"]?.GetValue<string>() ?? "",
                    payload?["url"]?.GetValue<string>() ?? "",
                    payload?["version"]?.GetValue<string>() ?? "",
                    evt => SendEvent("downloadProgress", evt)
                ),
                "pickFolder" => PickFolderDialog(payload?["initialPath"]?.GetValue<string>()),
                "exportAllDrivers" => await HandleExportAllAsync(payload?["folder"]?.GetValue<string>()),
                "exportSingleDriver" => await HandleExportSingleAsync(
                    payload?["infName"]?.GetValue<string>() ?? "",
                    payload?["folder"]?.GetValue<string>()
                ),
                "restoreDrivers" => await HandleRestoreAsync(payload?["folder"]?.GetValue<string>()),
                "createRestorePoint" => await _maintenance.CreateRestorePointAsync(),
                "openUrl" => HandleOpenExternalUrl(payload?["url"]?.GetValue<string>() ?? ""),
                "restartAsAdmin" => HandleRestartAsAdmin(),
                "getLogs" => _audit.GetAll(),
                _ => throw new InvalidOperationException($"Action inconnue : {action}")
            };

            SendResponse(reqId, ok: true, data: data);
        }
        catch (Exception ex)
        {
            SendResponse(reqId, ok: false, error: ex.Message);
        }
    }

    private async Task<SystemScanResult> HandleScanAsync(bool includeWindowsUpdate)
    {
        void PushProgress(ScanProgressEvent evt) => SendEvent("scanProgress", evt);

        var scan = await Task.Run(() => _scanner.ScanLocalHardware(PushProgress));
        if (includeWindowsUpdate)
        {
            await _wuService.CheckWindowsUpdateDriversAsync(scan, PushProgress);
        }

        // Direct official NVIDIA / AMD GPU version check (fast, silent offline fallback)
        await _gpuLive.EnrichGpuDriversAsync(scan, PushProgress);
        PushProgress(new ScanProgressEvent { Percent = 100, Stage = "Analyse terminée", Detail = $"{scan.TotalDrivers} pilotes analysés." });

        scan.Logs = _audit.GetAll();
        _lastScan = scan;
        return scan;
    }

    private async Task<OperationResult> HandleInstallUpdateAsync(string updateId, bool createRestorePoint)
    {
        if (createRestorePoint && HardwareScannerService.IsRunningAsAdministrator())
            await _maintenance.CreateRestorePointAsync();
        return await _wuService.InstallWindowsUpdateDriversAsync(new[] { updateId });
    }

    private async Task<OperationResult> HandleInstallAllUpdatesAsync(bool createRestorePoint)
    {
        if (_lastScan == null)
            return new OperationResult { Success = false, Message = "Lance d'abord un scan.", Logs = _audit.GetAll() };

        var ids = _lastScan.Drivers
            .Where(d => d.HasUpdate && !string.IsNullOrWhiteSpace(d.UpdateId))
            .Select(d => d.UpdateId!)
            .ToList();

        if (ids.Count == 0)
            return new OperationResult { Success = true, Message = "Tous tes pilotes sont déjà à jour !", Logs = _audit.GetAll() };

        if (createRestorePoint && HardwareScannerService.IsRunningAsAdministrator())
            await _maintenance.CreateRestorePointAsync();

        return await _wuService.InstallWindowsUpdateDriversAsync(ids);
    }

    private async Task<CleanerScanResult> HandleScanCleanerAsync()
    {
        // Always refresh Driver Store packages live via pnputil /enum-drivers /devices so deletions reflect immediately
        var activeInfs = _lastScan?.Drivers
            .Select(d => d.InfName)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase)
            ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var freshPackages = await Task.Run(() => SystemCleanerService.EnumerateDriverStorePackages(activeInfs));
        if (_lastScan != null)
        {
            _lastScan.DriverStorePackages = freshPackages;
            _lastScan.ObsoleteDriversCount = freshPackages.Count(p => !p.IsActive && p.IsSuperseded);
        }

        return await _cleaner.ScanCleanableAsync(freshPackages);
    }

    private string? PickFolderDialog(string? initialPath)
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Choisis un dossier (local ou clé USB)",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = true
        };
        if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            dlg.InitialDirectory = initialPath;
        return dlg.ShowDialog(this) == DialogResult.OK ? dlg.SelectedPath : null;
    }

    private async Task<OperationResult> HandleExportAllAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = PickFolderDialog(null);
            if (string.IsNullOrWhiteSpace(folder))
                return new OperationResult { Success = false, Message = "Export annulé.", Logs = _audit.GetAll() };
            folder = Path.Combine(folder, $"DRIVR_Backup_{DateTime.Now:yyyy-MM-dd}");
        }
        return await _maintenance.ExportAllDriversAsync(folder);
    }

    private async Task<OperationResult> HandleExportSingleAsync(string infName, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = PickFolderDialog(null);
            if (string.IsNullOrWhiteSpace(folder))
                return new OperationResult { Success = false, Message = "Sauvegarde annulée.", Logs = _audit.GetAll() };
        }
        return await _maintenance.ExportSingleDriverAsync(infName, folder);
    }

    private async Task<OperationResult> HandleRestoreAsync(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = PickFolderDialog(null);
            if (string.IsNullOrWhiteSpace(folder))
                return new OperationResult { Success = false, Message = "Restauration annulée.", Logs = _audit.GetAll() };
        }
        return await _maintenance.RestoreDriversFromFolderAsync(folder);
    }

    private object HandleOpenExternalUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true });
            _audit.Add("LINK", $"Ouverture source officielle : {uri.Host}", uri.ToString());
            return new { opened = true };
        }
        return new { opened = false };
    }

    private object HandleRestartAsAdmin()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exePath)) return new { restarted = false };
        try
        {
            Process.Start(new ProcessStartInfo { FileName = exePath, UseShellExecute = true, Verb = "runas" });
            Application.Exit();
            return new { restarted = true };
        }
        catch { return new { restarted = false }; }
    }

    private void PostJsonToUi(string payload)
    {
        if (IsDisposed || !IsHandleCreated) return;
        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(() =>
                {
                    if (!IsDisposed)
                        _webView.CoreWebView2?.PostWebMessageAsJson(payload);
                });
            }
            catch { }
        }
        else
        {
            _webView.CoreWebView2?.PostWebMessageAsJson(payload);
        }
    }

    private void SendResponse(string? reqId, bool ok, object? data = null, string? error = null)
    {
        var payload = JsonSerializer.Serialize(new { id = reqId, ok, data, error }, JsonOpts);
        PostJsonToUi(payload);
    }

    private void SendEvent(string eventName, object data)
    {
        var payload = JsonSerializer.Serialize(new { @event = eventName, data }, JsonOpts);
        PostJsonToUi(payload);
    }
}
