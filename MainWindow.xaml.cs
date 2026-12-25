using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using EzShare.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace EzShare;

public partial class MainWindow : Window
{
    private readonly DiscoveryService _discoveryService;
    private readonly TransferServer _transferServer;
    private readonly TransferClient _transferClient;
    private readonly TrustedDeviceStore _trustedDevices;
    private readonly UpdateService _updateService;
    private readonly string _deviceId;
    private readonly string _deviceName;

    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _allowClose;
    private bool _runInBackground;
    private bool _startWithWindows;
    private bool _contextMenuEnabled;
    private bool _webViewReady;

    // Multi-file right-click batch collector
    private readonly object _quickSendLock = new();
    private readonly List<string> _queuedQuickSendPaths = new();
    private string _queuedQuickSendTargetId = "";
    private Timer? _quickSendDebounceTimer;
    private object? _pendingQuickSendPayload;
    private readonly List<string> _tempZipCleanupPaths = new();
    private string _lastReceivedSenderName = "Peer Device";
    private bool _backgroundServicesStarted;

    public MainWindow()
    {
        InitializeComponent();

        _deviceName = Environment.MachineName;
        _deviceId = LoadOrCreatePersistentDeviceId(_deviceName);

        var autoUpdateSetting = LoadConfigValue("AutoUpdateEnabled");
        bool autoUpdateEnabled = !string.Equals(autoUpdateSetting, "false", StringComparison.OrdinalIgnoreCase);

        _startWithWindows = !string.Equals(LoadConfigValue("StartWithWindows"), "false", StringComparison.OrdinalIgnoreCase);
        _contextMenuEnabled = !string.Equals(LoadConfigValue("ContextMenuEnabled"), "false", StringComparison.OrdinalIgnoreCase);
        _runInBackground = !string.Equals(LoadConfigValue("RunInBackground"), "false", StringComparison.OrdinalIgnoreCase);

        _trustedDevices = new TrustedDeviceStore();
        _updateService = new UpdateService(autoUpdateEnabled);
        _discoveryService = new DiscoveryService(_deviceId, _deviceName, _trustedDevices);
        _transferServer = new TransferServer(_trustedDevices, _deviceId, _deviceName);
        _transferClient = new TransferClient(_trustedDevices, _deviceId);

        var savedAdapterId = LoadConfigValue("PreferredAdapterId");
        if (!string.IsNullOrWhiteSpace(savedAdapterId))
        {
            _discoveryService.SetPreferredAdapter(savedAdapterId);
        }

        // Apply saved theme brushes & cached icon BEFORE the window is painted (Frame 0, zero flash!)
        ApplySavedThemeChromeOnBoot();
        InitializeSystemTray();

        if (App.StartMinimizedToTray)
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
            Visibility = Visibility.Hidden;
        }

        StateChanged += (s, e) => UpdateMaximizeIcon();

        WireUpEvents();

        if (App.SingleInstance != null)
        {
            App.SingleInstance.CommandReceived += OnSingleInstanceCommandReceived;
        }

        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;

        // If started in background (login or headless right-click share), boot services immediately
        if (App.StartMinimizedToTray)
        {
            StartBackgroundServices();
            if (App.InitialQuickSend != null)
            {
                var init = App.InitialQuickSend;
                App.InitialQuickSend = null;
                EnqueueQuickSendItem(init.TargetDeviceId, init.Path);
            }
        }
    }

    private void StartBackgroundServices()
    {
        if (_backgroundServicesStarted) return;
        _backgroundServicesStarted = true;

        _ = Task.Run(() =>
        {
            _discoveryService.Start();
            var folder = LoadSavedDestinationFolder();
            int standbyPort = _transferServer.StartStandby(folder);
            _discoveryService.SetTrustedStandby(true, standbyPort);
            SyncShellIntegrations();
        });
    }

    private void InitializeSystemTray()
    {
        try
        {
            _trayIcon = new System.Windows.Forms.NotifyIcon
            {
                Text = "EzShare — Local LAN File Transfer",
                Visible = true
            };

            UpdateTrayIconImage();

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Open EzShare", null, (s, e) => Dispatcher.Invoke(RestoreFromTray));
            menu.Items.Add("Open Downloads Folder", null, (s, e) =>
            {
                var folder = LoadSavedDestinationFolder();
                if (Directory.Exists(folder))
                {
                    Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                }
            });
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Quit EzShare", null, (s, e) => Dispatcher.Invoke(() =>
            {
                _allowClose = true;
                Close();
            }));

            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == System.Windows.Forms.MouseButtons.Left)
                {
                    Dispatcher.Invoke(RestoreFromTray);
                }
            };
            _trayIcon.BalloonTipClicked += (s, e) =>
            {
                try
                {
                    var folder = LoadSavedDestinationFolder();
                    if (Directory.Exists(folder))
                    {
                        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                    }
                }
                catch { }
            };
        }
        catch { }
    }

    private void UpdateTrayIconImage()
    {
        if (_trayIcon == null) return;
        try
        {
            var iconPath = GetCurrentEffectiveIconPath();
            if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
            {
                using var ico = new System.Drawing.Icon(iconPath);
                _trayIcon.Icon = (System.Drawing.Icon)ico.Clone();
            }
        }
        catch { }
    }

    private string GetCurrentEffectiveIconPath()
    {
        var savedThemeId = LoadConfigValue("ThemeId") ?? "paper-pine";
        var iconOverride = LoadConfigValue("IconThemeOverride") ?? "auto";
        var effectiveId = !string.Equals(iconOverride, "auto", StringComparison.OrdinalIgnoreCase)
            ? iconOverride
            : savedThemeId;
        var cachedIco = ThemeIconService.GetIconPathForTheme(effectiveId);
        if (File.Exists(cachedIco)) return cachedIco;
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
    }

    private void HideToTray()
    {
        ShowInTaskbar = false;
        Hide();
    }

    private void RestoreFromTray()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OnSingleInstanceCommandReceived(InstanceCommandMessage msg)
    {
        if (string.Equals(msg.Action, "activate", StringComparison.OrdinalIgnoreCase))
        {
            Dispatcher.Invoke(RestoreFromTray);
            return;
        }

        if (string.Equals(msg.Action, "quick-send", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(msg.Path))
        {
            EnqueueQuickSendItem(msg.TargetDeviceId, msg.Path);
        }
    }

    private void EnqueueQuickSendItem(string targetDeviceId, string fileOrFolderPath)
    {
        lock (_quickSendLock)
        {
            if (_queuedQuickSendPaths.Count == 0 || !string.IsNullOrWhiteSpace(targetDeviceId))
            {
                _queuedQuickSendTargetId = targetDeviceId ?? "";
            }
            if (!_queuedQuickSendPaths.Contains(fileOrFolderPath, StringComparer.OrdinalIgnoreCase))
            {
                _queuedQuickSendPaths.Add(fileOrFolderPath);
            }

            _quickSendDebounceTimer?.Dispose();
            _quickSendDebounceTimer = new Timer(_ => FlushQuickSendBatch(), null, 350, Timeout.Infinite);
        }
    }

    private void FlushQuickSendBatch()
    {
        List<string> rawPaths;
        string targetId;
        lock (_quickSendLock)
        {
            rawPaths = new List<string>(_queuedQuickSendPaths);
            targetId = _queuedQuickSendTargetId;
            _queuedQuickSendPaths.Clear();
            _queuedQuickSendTargetId = "";
            _quickSendDebounceTimer?.Dispose();
            _quickSendDebounceTimer = null;
        }

        if (rawPaths.Count == 0) return;

        Task.Run(async () =>
        {
            var stagedList = new List<StagedFile>();
            var uiFiles = new List<object>();

            foreach (var rawPath in rawPaths)
            {
                try
                {
                    if (File.Exists(rawPath))
                    {
                        var fi = new FileInfo(rawPath);
                        stagedList.Add(new StagedFile { Path = fi.FullName, Name = fi.Name, Size = fi.Length });
                        uiFiles.Add(new { path = fi.FullName, name = fi.Name, size = fi.Length });
                    }
                    else if (Directory.Exists(rawPath))
                    {
                        var dirInfo = new DirectoryInfo(rawPath);
                        var tempDir = Path.Combine(Path.GetTempPath(), "EzShareFolderSend");
                        if (!Directory.Exists(tempDir)) Directory.CreateDirectory(tempDir);
                        var zipName = $"{dirInfo.Name}.zip";
                        var zipPath = Path.Combine(tempDir, $"{dirInfo.Name}_{Guid.NewGuid().ToString("N").Substring(0, 6)}.zip");
                        if (File.Exists(zipPath)) File.Delete(zipPath);
                        ZipFile.CreateFromDirectory(dirInfo.FullName, zipPath, CompressionLevel.Fastest, true);
                        lock (_tempZipCleanupPaths) { _tempZipCleanupPaths.Add(zipPath); }
                        var zfi = new FileInfo(zipPath);
                        stagedList.Add(new StagedFile { Path = zipPath, Name = zipName, Size = zfi.Length });
                        uiFiles.Add(new { path = zipPath, name = zipName, size = zfi.Length });
                    }
                }
                catch { }
            }

            if (stagedList.Count == 0) return;

            var targetPeer = _trustedDevices.GetById(targetId);

            // HEADLESS SEAMLESS TRANSFER: if a saved device was selected, send completely in background without opening any window!
            if (!string.IsNullOrWhiteSpace(targetId) && targetPeer != null)
            {
                await ExecuteSilentQuickSendAsync(targetPeer, stagedList);
                return;
            }

            // Otherwise ("Choose Another Device..."), open window so user can pick a nearby receiver
            var payload = new
            {
                targetDeviceId = targetId,
                targetDeviceName = targetPeer?.DeviceName ?? "",
                files = uiFiles
            };

            Dispatcher.Invoke(() =>
            {
                RestoreFromTray();
                if (_webViewReady && WebView.CoreWebView2 != null)
                {
                    DispatchJsEvent("quick-send-requested", JsonSerializer.Serialize(payload));
                }
                else
                {
                    _pendingQuickSendPayload = payload;
                }
            });
        });
    }

    private async Task ExecuteSilentQuickSendAsync(TrustedDevice targetPeer, List<StagedFile> files)
    {
        StartBackgroundServices();
        var peerLabel = string.IsNullOrWhiteSpace(targetPeer.DeviceName) ? "Saved Device" : targetPeer.DeviceName;
        UpdateTrayTooltip($"EzShare — Connecting to {peerLabel}...");

        var tcs = new TaskCompletionSource<DeviceInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<List<DeviceInfo>> handler = (devices) =>
        {
            var match = devices.FirstOrDefault(d =>
                string.Equals(d.Id, targetPeer.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                tcs.TrySetResult(match);
            }
        };

        _discoveryService.DevicesUpdated += handler;
        try
        {
            _discoveryService.StartSearching();
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(8500));
            _discoveryService.StopSearching();

            if (completed != tcs.Task || tcs.Task.Result == null)
            {
                CleanupTempZips();
                ShowTrayNotification(
                    "EzShare — Device Not Found",
                    $"Could not reach {peerLabel} on your local network. Make sure EzShare is running on it.",
                    System.Windows.Forms.ToolTipIcon.Warning);
                return;
            }

            var livePeer = tcs.Task.Result;
            UpdateTrayTooltip($"EzShare — Sending {files.Count} file{(files.Count == 1 ? "" : "s")} to {peerLabel}...");

            var summary = await _transferClient.SendFilesAsync(
                livePeer.Ip,
                livePeer.Port,
                files,
                _deviceName,
                pairCode: "",
                targetDeviceId: livePeer.Id,
                targetDeviceName: livePeer.Name,
                targetDeviceOs: livePeer.Os,
                rememberDevice: false);

            var mb = FormatSizeShort(summary.TotalSizeBytes);
            ShowTrayNotification(
                $"Sent to {peerLabel}",
                $"Transferred {summary.TotalFiles} file{(summary.TotalFiles == 1 ? "" : "s")} ({mb}).",
                System.Windows.Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            CleanupTempZips();
            var msg = ex.Message ?? "Transfer failed.";
            if (msg.StartsWith("TRUST_REVOKED:", StringComparison.Ordinal))
            {
                ShowTrayNotification(
                    $"Pairing Required for {peerLabel}",
                    "Saved trust was removed on the receiver. Open EzShare to re-pair.",
                    System.Windows.Forms.ToolTipIcon.Warning);
            }
            else
            {
                ShowTrayNotification(
                    $"Failed Sending to {peerLabel}",
                    msg,
                    System.Windows.Forms.ToolTipIcon.Error);
            }
        }
        finally
        {
            _discoveryService.DevicesUpdated -= handler;
            UpdateTrayTooltip("EzShare — Local LAN File Transfer");
        }
    }

    private void UpdateTrayTooltip(string text)
    {
        try
        {
            if (_trayIcon != null)
            {
                _trayIcon.Text = text.Length > 63 ? text.Substring(0, 63) : text;
            }
        }
        catch { }
    }

    private void ShowTrayNotification(string title, string message, System.Windows.Forms.ToolTipIcon icon)
    {
        Dispatcher.Invoke(() =>
        {
            try
            {
                _trayIcon?.ShowBalloonTip(5000, title, message, icon);
            }
            catch { }
        });
    }

    private static string FormatSizeShort(long bytes)
    {
        if (bytes >= 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB";
        if (bytes >= 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }

    private void CleanupTempZips()
    {
        lock (_tempZipCleanupPaths)
        {
            foreach (var p in _tempZipCleanupPaths)
            {
                try { if (File.Exists(p)) File.Delete(p); } catch { }
            }
            _tempZipCleanupPaths.Clear();
        }
    }

    private void SyncShellIntegrations()
    {
        try
        {
            var exePath = FirewallService.GetCurrentExecutablePath();
            ShellIntegrationService.SetStartWithWindows(_startWithWindows, exePath);
            ShellIntegrationService.SyncExplorerContextMenu(
                _contextMenuEnabled,
                _trustedDevices.GetAllPublic(),
                exePath,
                GetCurrentEffectiveIconPath());
        }
        catch { }
    }

    private void WireUpEvents()
    {
        _discoveryService.DevicesUpdated += (devices) =>
        {
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(devices);
                DispatchJsEvent("devices-updated", json);
            });
        };

        _discoveryService.NetworkStatusChanged += (netStatus) =>
        {
            if (netStatus.ActiveAdapter != null)
            {
                SaveConfigValue("LastKnownIp", netStatus.ActiveAdapter.Ip);
                SaveConfigValue("LastKnownNetName", netStatus.ActiveAdapter.Name);
                SaveConfigValue("LastKnownNetType", netStatus.ActiveAdapter.Type);
            }
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(netStatus);
                DispatchJsEvent("network-status-updated", json);
            });
        };

        _trustedDevices.DevicesChanged += (trustedList) =>
        {
            // Keep Windows Explorer right-click submenu in sync whenever Saved Devices change
            _ = Task.Run(SyncShellIntegrations);
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(trustedList);
                DispatchJsEvent("trusted-devices-updated", json);
            });
        };

        _updateService.StatusChanged += (updateStatus) =>
        {
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(updateStatus);
                DispatchJsEvent("update-status-updated", json);
            });
        };

        _transferServer.TransferRequested += (req) =>
        {
            _lastReceivedSenderName = string.IsNullOrWhiteSpace(req.SenderName) ? "Peer Device" : req.SenderName;
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(req);
                DispatchJsEvent("transfer-requested", json);
            });
        };

        _transferServer.TransferProgress += (prog) =>
        {
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(prog);
                DispatchJsEvent("transfer-progress", json);
            });
        };

        _transferServer.TransferComplete += (summary) =>
        {
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(summary);
                DispatchJsEvent("transfer-complete", json);

                // Always send a clean Windows completion notification when receiving in background/unfocused
                if (!IsVisible || WindowState == WindowState.Minimized || !IsActive)
                {
                    var sizeText = FormatSizeShort(summary.TotalSizeBytes);
                    ShowTrayNotification(
                        $"Received from {_lastReceivedSenderName}",
                        $"Saved {summary.TotalFiles} file{(summary.TotalFiles == 1 ? "" : "s")} ({sizeText}). Click to open folder.",
                        System.Windows.Forms.ToolTipIcon.Info);
                }
            });
        };

        _transferServer.TransferCancelled += (reason) =>
        {
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(new { reason });
                DispatchJsEvent("transfer-cancelled", json);
            });
        };

        _transferClient.TransferProgress += (prog) =>
        {
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(prog);
                DispatchJsEvent("transfer-progress", json);
            });
        };

        _transferClient.TransferComplete += (summary) =>
        {
            CleanupTempZips();
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(summary);
                DispatchJsEvent("transfer-complete", json);
            });
        };

        _transferClient.TransferCancelled += (reason) =>
        {
            CleanupTempZips();
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(new { reason });
                DispatchJsEvent("transfer-cancelled", json);
            });
        };

        _transferClient.TransferFailed += (reason) =>
        {
            CleanupTempZips();
            Dispatcher.Invoke(() =>
            {
                var json = JsonSerializer.Serialize(new { reason });
                DispatchJsEvent("transfer-failed", json);
            });
        };
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_webViewReady) return;

        // Start UDP discovery + Trusted Standby + Shell integration sync on background thread
        StartBackgroundServices();

        var baseDir = AppDomain.CurrentDomain.BaseDirectory;
        var rendererDir = Path.Combine(baseDir, "src", "renderer");

        if (!Directory.Exists(rendererDir))
        {
            rendererDir = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "src", "renderer"));
        }

        // Reuse the WebView2 environment that started pre-warming in App.OnStartup
        CoreWebView2Environment webViewEnv;
        if (App.PrewarmedWebViewEnvTask != null)
        {
            webViewEnv = await App.PrewarmedWebViewEnvTask;
        }
        else
        {
            var userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "EzShare",
                "WebView2");
            var options = new CoreWebView2EnvironmentOptions(
                "--disable-features=msSmartScreenProtection --disable-background-networking --disable-sync --no-first-run --disable-default-apps");
            webViewEnv = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
        }

        await WebView.EnsureCoreWebView2Async(webViewEnv);

        WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "ezshare.local",
            rendererDir,
            CoreWebView2HostResourceAccessKind.Allow);

        // Inject JS IPC bridge into renderer
        await WebView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
            const _listeners = {};
            window.__ezshare_dispatch = function(eventName, data) {
                if (_listeners[eventName]) {
                    _listeners[eventName].forEach(fn => fn(typeof data === 'string' ? JSON.parse(data) : data));
                }
            };

            let _reqId = 0;
            const _pending = {};

            window.__ezshare_resolve = function(id, result, error) {
                if (_pending[id]) {
                    if (error) _pending[id].reject(new Error(error));
                    else _pending[id].resolve(result);
                    delete _pending[id];
                }
            };

            function callNative(action, payload) {
                return new Promise((resolve, reject) => {
                    const id = ++_reqId;
                    _pending[id] = { resolve, reject };
                    window.chrome.webview.postMessage({ id, action, payload });
                });
            }

            window.ezshare = {
                selectFiles: () => callNative('selectFiles'),
                selectDirectory: () => callNative('selectDirectory'),
                openFolder: (p) => callNative('openFolder', p),
                getLocalInfo: () => callNative('getLocalInfo'),
                getNetworkStatus: () => callNative('getNetworkStatus'),
                selectNetworkAdapter: (adapterId) => callNative('selectNetworkAdapter', adapterId || ''),
                getFirewallStatus: () => callNative('getFirewallStatus'),
                configureFirewall: () => callNative('configureFirewall'),
                getTrustedDevices: () => callNative('getTrustedDevices'),
                removeTrustedDevice: (deviceId) => callNative('removeTrustedDevice', deviceId),
                clearTrustedDevices: () => callNative('clearTrustedDevices'),
                checkForUpdates: () => callNative('checkForUpdates'),
                downloadUpdate: () => callNative('downloadUpdate'),
                installUpdate: () => callNative('installUpdate'),
                setAutoUpdateEnabled: (enabled) => callNative('setAutoUpdateEnabled', !!enabled),
                setStartWithWindows: (enabled) => callNative('setStartWithWindows', !!enabled),
                setContextMenuEnabled: (enabled) => callNative('setContextMenuEnabled', !!enabled),
                setRunInBackground: (enabled) => callNative('setRunInBackground', !!enabled),
                getPendingQuickSend: () => callNative('getPendingQuickSend'),
                setTheme: (themeMeta) => callNative('setTheme', themeMeta),
                syncAllThemeIcons: (palettes) => callNative('syncAllThemeIcons', palettes),
                setShortcutIconPreference: (mode, spec) => callNative('setShortcutIconPreference', { mode, spec }),
                createDesktopShortcut: (spec) => callNative('createDesktopShortcut', spec),
                openIconsFolder: () => callNative('openIconsFolder'),
                resolveDroppedFiles: (fileList) => new Promise((resolve, reject) => {
                    try {
                        const id = ++_reqId;
                        _pending[id] = { resolve, reject };
                        const arr = Array.from(fileList || []);
                        if (window.chrome.webview.postMessageWithAdditionalObjects) {
                            window.chrome.webview.postMessageWithAdditionalObjects({ id, action: 'resolveDroppedFiles' }, arr);
                        } else {
                            delete _pending[id];
                            resolve([]);
                        }
                    } catch (err) {
                        resolve([]);
                    }
                }),
                startDiscovery: () => callNative('startDiscovery'),
                stopDiscovery: () => callNative('stopDiscovery'),
                sendFiles: (targetDevice, files, pairCode, rememberDevice) => callNative('sendFiles', { targetDevice, files, pairCode, rememberDevice: !!rememberDevice }),
                cancelSend: () => callNative('cancelSend'),
                cancelTransfer: () => callNative('cancelTransfer'),
                startReceiver: (folder) => callNative('startReceiver', folder),
                stopReceiver: () => callNative('stopReceiver'),
                changeDestinationFolder: (folder) => callNative('changeDestinationFolder', folder),

                onDevicesUpdated: (cb) => {
                    _listeners['devices-updated'] = _listeners['devices-updated'] || [];
                    _listeners['devices-updated'].push(cb);
                },
                onNetworkStatusUpdated: (cb) => {
                    _listeners['network-status-updated'] = _listeners['network-status-updated'] || [];
                    _listeners['network-status-updated'].push(cb);
                },
                onFirewallStatusUpdated: (cb) => {
                    _listeners['firewall-status-updated'] = _listeners['firewall-status-updated'] || [];
                    _listeners['firewall-status-updated'].push(cb);
                },
                onTrustedDevicesUpdated: (cb) => {
                    _listeners['trusted-devices-updated'] = _listeners['trusted-devices-updated'] || [];
                    _listeners['trusted-devices-updated'].push(cb);
                },
                onUpdateStatusUpdated: (cb) => {
                    _listeners['update-status-updated'] = _listeners['update-status-updated'] || [];
                    _listeners['update-status-updated'].push(cb);
                },
                onQuickSendRequested: (cb) => {
                    _listeners['quick-send-requested'] = _listeners['quick-send-requested'] || [];
                    _listeners['quick-send-requested'].push(cb);
                },
                onTransferProgress: (cb) => {
                    _listeners['transfer-progress'] = _listeners['transfer-progress'] || [];
                    _listeners['transfer-progress'].push(cb);
                },
                onTransferComplete: (cb) => {
                    _listeners['transfer-complete'] = _listeners['transfer-complete'] || [];
                    _listeners['transfer-complete'].push(cb);
                },
                onTransferRequested: (cb) => {
                    _listeners['transfer-requested'] = _listeners['transfer-requested'] || [];
                    _listeners['transfer-requested'].push(cb);
                },
                onTransferCancelled: (cb) => {
                    _listeners['transfer-cancelled'] = _listeners['transfer-cancelled'] || [];
                    _listeners['transfer-cancelled'].push(cb);
                },
                onTransferFailed: (cb) => {
                    _listeners['transfer-failed'] = _listeners['transfer-failed'] || [];
                    _listeners['transfer-failed'].push(cb);
                },
                onError: (cb) => {
                    _listeners['error'] = _listeners['error'] || [];
                    _listeners['error'].push(cb);
                }
            };
        ");

        WebView.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
        WebView.CoreWebView2.NavigationCompleted += (s, args) =>
        {
            _webViewReady = true;
            if (App.InitialQuickSend != null)
            {
                var init = App.InitialQuickSend;
                App.InitialQuickSend = null;
                EnqueueQuickSendItem(init.TargetDeviceId, init.Path);
            }
        };
        WebView.CoreWebView2.Navigate("https://ezshare.local/index.html");

        // Run fast O(1) firewall check and background LAN detection immediately without stalling UI
        _ = EnsureFirewallOnStartupAsync();
        _ = Task.Run(() => _discoveryService.NotifyNetworkChanged());

        // Automatically check GitHub Releases for a newer version
        _ = CheckUpdatesOnStartupAsync();
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(2500);
            await _updateService.CheckForUpdatesAsync(autoDownloadIfAvailable: _updateService.AutoUpdateEnabled);
        }
        catch { }
    }

    private async Task EnsureFirewallOnStartupAsync()
    {
        try
        {
            var status = await Task.Run(() => FirewallService.GetFirewallStatus());

            if (status.IsConfigured)
            {
                Dispatcher.Invoke(() => DispatchJsEvent("firewall-status-updated", JsonSerializer.Serialize(status)));
                return;
            }

            var alreadyPrompted = LoadConfigValue("FirewallAutoPrompted");

            if (status.IsElevated || !string.Equals(alreadyPrompted, "true", StringComparison.OrdinalIgnoreCase))
            {
                SaveConfigValue("FirewallAutoPrompted", "true");

                var (_, updatedStatus, _) = await FirewallService.EnsureFirewallRulesAsync();
                Dispatcher.Invoke(() => DispatchJsEvent("firewall-status-updated", JsonSerializer.Serialize(updatedStatus)));
            }
            else
            {
                Dispatcher.Invoke(() => DispatchJsEvent("firewall-status-updated", JsonSerializer.Serialize(status)));
            }
        }
        catch { }
    }

    private async void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var json = e.WebMessageAsJson;
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            int id = root.GetProperty("id").GetInt32();
            string action = root.GetProperty("action").GetString() ?? "";
            JsonElement payload = root.TryGetProperty("payload", out var p) ? p : default;

            object? result = null;
            string? error = null;

            try
            {
                switch (action)
                {
                    case "selectFiles":
                        result = HandleSelectFiles();
                        break;

                    case "selectDirectory":
                        result = HandleSelectDirectory();
                        break;

                    case "openFolder":
                        string? folderPath = payload.GetString();
                        if (!string.IsNullOrEmpty(folderPath) && Directory.Exists(folderPath))
                        {
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = folderPath,
                                UseShellExecute = true
                            });
                        }
                        result = true;
                        break;

                    case "getLocalInfo":
                        var fastFwStatus = await Task.Run(() => FirewallService.GetFirewallStatus());
                        _ = Task.Run(() => _discoveryService.NotifyNetworkChanged());
                        result = new
                        {
                            deviceId = _deviceId,
                            deviceName = _deviceName,
                            version = UpdateService.GetCurrentVersionString(),
                            ip = LoadConfigValue("LastKnownIp") ?? "127.0.0.1",
                            networkName = LoadConfigValue("LastKnownNetName") ?? "",
                            networkType = LoadConfigValue("LastKnownNetType") ?? "",
                            networkDescription = "",
                            firewallStatus = fastFwStatus,
                            trustedDevices = _trustedDevices.GetAllPublic(),
                            updateStatus = _updateService.GetStatus(),
                            autoUpdateEnabled = _updateService.AutoUpdateEnabled,
                            startWithWindows = _startWithWindows,
                            contextMenuEnabled = _contextMenuEnabled,
                            runInBackground = _runInBackground,
                            iconThemeOverride = LoadConfigValue("IconThemeOverride") ?? "auto",
                            iconsDirectory = ThemeIconService.GetIconsDirectory(),
                            os = "windows"
                        };
                        break;

                    case "getPendingQuickSend":
                        result = _pendingQuickSendPayload;
                        _pendingQuickSendPayload = null;
                        break;

                    case "getTrustedDevices":
                        result = _trustedDevices.GetAllPublic();
                        break;

                    case "removeTrustedDevice":
                        string remId = payload.ValueKind == JsonValueKind.String ? (payload.GetString() ?? "") : "";
                        result = _trustedDevices.Remove(remId);
                        break;

                    case "clearTrustedDevices":
                        _trustedDevices.ClearAll();
                        result = true;
                        break;

                    case "checkForUpdates":
                        result = await _updateService.CheckForUpdatesAsync(autoDownloadIfAvailable: _updateService.AutoUpdateEnabled);
                        break;

                    case "downloadUpdate":
                        result = await _updateService.DownloadUpdateAsync();
                        break;

                    case "installUpdate":
                        bool launched = _updateService.ApplyStagedUpdateAndRestart();
                        result = launched;
                        if (launched)
                        {
                            _ = Task.Run(async () =>
                            {
                                await Task.Delay(250);
                                Dispatcher.Invoke(() =>
                                {
                                    _allowClose = true;
                                    Close();
                                });
                            });
                        }
                        break;

                    case "setAutoUpdateEnabled":
                        bool autoUpd = payload.ValueKind == JsonValueKind.True;
                        _updateService.AutoUpdateEnabled = autoUpd;
                        SaveConfigValue("AutoUpdateEnabled", autoUpd ? "true" : "false");
                        result = _updateService.GetStatus();
                        break;

                    case "setStartWithWindows":
                        _startWithWindows = payload.ValueKind == JsonValueKind.True;
                        SaveConfigValue("StartWithWindows", _startWithWindows ? "true" : "false");
                        result = ShellIntegrationService.SetStartWithWindows(_startWithWindows);
                        break;

                    case "setContextMenuEnabled":
                        _contextMenuEnabled = payload.ValueKind == JsonValueKind.True;
                        SaveConfigValue("ContextMenuEnabled", _contextMenuEnabled ? "true" : "false");
                        result = ShellIntegrationService.SyncExplorerContextMenu(
                            _contextMenuEnabled,
                            _trustedDevices.GetAllPublic(),
                            null,
                            GetCurrentEffectiveIconPath());
                        break;

                    case "setRunInBackground":
                        _runInBackground = payload.ValueKind == JsonValueKind.True;
                        SaveConfigValue("RunInBackground", _runInBackground ? "true" : "false");
                        result = _runInBackground;
                        break;

                    case "setTheme":
                        ApplyNativeThemeChrome(payload);
                        result = true;
                        break;

                    case "syncAllThemeIcons":
                        var palettes = JsonSerializer.Deserialize<List<ThemePaletteIconSpec>>(payload.GetRawText()) ?? new List<ThemePaletteIconSpec>();
                        _ = Task.Run(() => ThemeIconService.EnsureAllThemeIcons(palettes));
                        result = true;
                        break;

                    case "setShortcutIconPreference":
                        string iconMode = payload.TryGetProperty("mode", out var modeEl) ? (modeEl.GetString() ?? "auto") : "auto";
                        SaveConfigValue("IconThemeOverride", iconMode);
                        if (payload.TryGetProperty("spec", out var specEl) && specEl.ValueKind == JsonValueKind.Object)
                        {
                            var iconSpec = JsonSerializer.Deserialize<ThemePaletteIconSpec>(specEl.GetRawText());
                            if (iconSpec != null)
                            {
                                ApplyLiveWindowAndShortcutIcon(iconSpec);
                            }
                        }
                        result = true;
                        break;

                    case "createDesktopShortcut":
                        var scSpec = JsonSerializer.Deserialize<ThemePaletteIconSpec>(payload.GetRawText()) ?? new ThemePaletteIconSpec();
                        ApplyLiveWindowAndShortcutIcon(scSpec, syncShortcuts: false);
                        result = await Task.Run(() => ThemeIconService.CreateOrUpdateDesktopShortcut(scSpec));
                        break;

                    case "openIconsFolder":
                        var iconsDir = ThemeIconService.GetIconsDirectory();
                        Process.Start(new ProcessStartInfo { FileName = iconsDir, UseShellExecute = true });
                        result = true;
                        break;

                    case "resolveDroppedFiles":
                        result = HandleDroppedFiles(e.AdditionalObjects);
                        break;

                    case "getNetworkStatus":
                        result = _discoveryService.GetCurrentNetworkStatus();
                        break;

                    case "selectNetworkAdapter":
                        string adapterId = payload.ValueKind == JsonValueKind.String ? (payload.GetString() ?? "") : "";
                        SaveConfigValue("PreferredAdapterId", adapterId);
                        result = _discoveryService.SetPreferredAdapter(adapterId);
                        break;

                    case "getFirewallStatus":
                        result = await Task.Run(() => FirewallService.GetFirewallStatus());
                        break;

                    case "configureFirewall":
                        var (fwSuccess, fwUpdated, fwError) = await FirewallService.EnsureFirewallRulesAsync();
                        DispatchJsEvent("firewall-status-updated", JsonSerializer.Serialize(fwUpdated));
                        result = new
                        {
                            success = fwSuccess,
                            status = fwUpdated,
                            error = fwError
                        };
                        break;

                    case "startDiscovery":
                        _discoveryService.StartSearching();
                        result = true;
                        break;

                    case "stopDiscovery":
                        _discoveryService.StopSearching();
                        result = true;
                        break;

                    case "sendFiles":
                        var devElem = payload.GetProperty("targetDevice");
                        var ip = devElem.GetProperty("ip").GetString() ?? "";
                        var port = devElem.GetProperty("port").GetInt32();
                        var targetId = devElem.TryGetProperty("id", out var tid) ? (tid.GetString() ?? "") : "";
                        var targetName = devElem.TryGetProperty("name", out var tname) ? (tname.GetString() ?? "Device") : "Device";
                        var targetOs = devElem.TryGetProperty("os", out var tos) ? (tos.GetString() ?? "windows") : "windows";
                        var filesElem = payload.GetProperty("files");
                        string pairCode = payload.TryGetProperty("pairCode", out var pc) ? pc.GetString() ?? "" : "";
                        bool rememberDevice = payload.TryGetProperty("rememberDevice", out var remEl) && remEl.ValueKind == JsonValueKind.True;

                        var staged = new List<StagedFile>();
                        foreach (var f in filesElem.EnumerateArray())
                        {
                            staged.Add(new StagedFile
                            {
                                Path = f.GetProperty("path").GetString() ?? "",
                                Name = f.GetProperty("name").GetString() ?? ""
                            });
                        }

                        _discoveryService.StopSearching();
                        result = await _transferClient.SendFilesAsync(
                            ip,
                            port,
                            staged,
                            _deviceName,
                            pairCode,
                            targetId,
                            targetName,
                            targetOs,
                            rememberDevice);
                        break;

                    case "cancelSend":
                    case "cancelTransfer":
                        _transferClient.Cancel();
                        _transferServer.CancelActiveTransfer();
                        result = true;
                        break;

                    case "startReceiver":
                        string destFolder = payload.GetString() ?? "";
                        if (string.IsNullOrWhiteSpace(destFolder))
                        {
                            destFolder = LoadSavedDestinationFolder();
                        }
                        else
                        {
                            SaveDestinationFolder(destFolder);
                        }
                        int assignedPort = _transferServer.Start(destFolder);
                        _discoveryService.SetReceiverReady(true, assignedPort);
                        _discoveryService.SetTrustedStandby(true, assignedPort);
                        var receiverNet = _discoveryService.GetCurrentNetworkStatus();
                        result = new
                        {
                            port = assignedPort,
                            destinationFolder = destFolder,
                            pairCode = _transferServer.PairCode,
                            ip = receiverNet.ActiveAdapter?.Ip ?? "127.0.0.1",
                            networkName = receiverNet.ActiveAdapter?.Name ?? "",
                            networkType = receiverNet.ActiveAdapter?.Type ?? ""
                        };
                        break;

                    case "stopReceiver":
                        _discoveryService.SetReceiverReady(false);
                        _transferServer.EnterStandbyMode();
                        result = true;
                        break;

                    case "changeDestinationFolder":
                        string newFolder = payload.GetString() ?? "";
                        if (!string.IsNullOrWhiteSpace(newFolder))
                        {
                            _transferServer.SetDestinationFolder(newFolder);
                            SaveDestinationFolder(newFolder);
                        }
                        result = true;
                        break;

                    default:
                        error = $"Unknown action {action}";
                        break;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            var resJson = JsonSerializer.Serialize(result);
            var errJson = JsonSerializer.Serialize(error);
            await WebView.CoreWebView2.ExecuteScriptAsync($"window.__ezshare_resolve({id}, {resJson}, {errJson});");
        }
        catch { }
    }

    private List<object> HandleDroppedFiles(IReadOnlyList<object>? additionalObjects)
    {
        var list = new List<object>();
        if (additionalObjects == null) return list;

        foreach (var obj in additionalObjects)
        {
            try
            {
                if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                {
                    if (File.Exists(file.Path))
                    {
                        var fi = new FileInfo(file.Path);
                        list.Add(new { path = file.Path, name = fi.Name, size = fi.Length });
                    }
                    else if (Directory.Exists(file.Path))
                    {
                        var dirInfo = new DirectoryInfo(file.Path);
                        var tempDir = Path.Combine(Path.GetTempPath(), "EzShareFolderSend");
                        if (!Directory.Exists(tempDir)) Directory.CreateDirectory(tempDir);
                        var zipPath = Path.Combine(tempDir, $"{dirInfo.Name}_{Guid.NewGuid().ToString("N").Substring(0, 6)}.zip");
                        if (File.Exists(zipPath)) File.Delete(zipPath);
                        ZipFile.CreateFromDirectory(dirInfo.FullName, zipPath, CompressionLevel.Fastest, true);
                        lock (_tempZipCleanupPaths) { _tempZipCleanupPaths.Add(zipPath); }
                        var zfi = new FileInfo(zipPath);
                        list.Add(new { path = zipPath, name = $"{dirInfo.Name}.zip", size = zfi.Length });
                    }
                }
            }
            catch { }
        }
        return list;
    }

    private void ApplySavedThemeChromeOnBoot()
    {
        try
        {
            var savedThemeJson = LoadConfigValue("ThemeChromeJson");
            var savedThemeId = LoadConfigValue("ThemeId") ?? "paper-pine";
            var iconOverride = LoadConfigValue("IconThemeOverride") ?? "auto";

            if (!string.IsNullOrWhiteSpace(savedThemeJson))
            {
                using var doc = JsonDocument.Parse(savedThemeJson!);
                ApplyThemeBrushesOnly(doc.RootElement);
            }
            else if (BuiltInThemeChromeFallbacks.TryGetValue(savedThemeId, out var fallbackJson))
            {
                using var doc = JsonDocument.Parse(fallbackJson);
                ApplyThemeBrushesOnly(doc.RootElement);
            }

            var effectiveIconId = !string.Equals(iconOverride, "auto", StringComparison.OrdinalIgnoreCase)
                ? iconOverride
                : savedThemeId;
            var cachedIco = ThemeIconService.GetIconPathForTheme(effectiveIconId);
            var fallbackIco = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.ico");
            var targetIco = File.Exists(cachedIco) ? cachedIco : fallbackIco;
            if (File.Exists(targetIco))
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(targetIco);
                bmp.EndInit();
                bmp.Freeze();
                Icon = bmp;
            }
        }
        catch { }
    }

    private void ApplyThemeBrushesOnly(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        void SetBrush(string resourceKey, string propName)
        {
            if (payload.TryGetProperty(propName, out var el))
            {
                var hex = el.GetString();
                if (!string.IsNullOrWhiteSpace(hex))
                {
                    var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
                    Resources[resourceKey] = new System.Windows.Media.SolidColorBrush(color);
                }
            }
        }

        SetBrush("WindowBgBrush", "bg");
        SetBrush("TitleBarBgBrush", "surface");
        SetBrush("TitleBarBorderBrush", "border");
        SetBrush("TitleBarFgBrush", "text");
        SetBrush("TitleBarMutedBrush", "muted");
        SetBrush("TitleBarHoverBrush", "surfaceHover");
        SetBrush("TitleBarPressBrush", "border");
        SetBrush("TitleBarBadgeBgBrush", "bg");
        SetBrush("TitleBarAccentBrush", "primary");
        SetBrush("TitleBarAccentFgBrush", "primaryText");

        if (payload.TryGetProperty("bg", out var bgEl))
        {
            var bgHex = bgEl.GetString();
            if (!string.IsNullOrWhiteSpace(bgHex))
            {
                try
                {
                    var dc = System.Drawing.ColorTranslator.FromHtml(bgHex);
                    WebView.DefaultBackgroundColor = dc;
                }
                catch { }
            }
        }
    }

    private static readonly Dictionary<string, string> BuiltInThemeChromeFallbacks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["obsidian-vermilion"] = "{\"bg\":\"#141413\",\"surface\":\"#1E1E1C\",\"surfaceHover\":\"#272724\",\"border\":\"#2E2E2B\",\"text\":\"#F4F3EE\",\"muted\":\"#9A9891\",\"primary\":\"#FF521B\",\"primaryText\":\"#FFFFFF\"}",
        ["espresso-amber"]     = "{\"bg\":\"#161210\",\"surface\":\"#221C19\",\"surfaceHover\":\"#2B2420\",\"border\":\"#362C27\",\"text\":\"#F5EFEA\",\"muted\":\"#A3958B\",\"primary\":\"#E59A38\",\"primaryText\":\"#1A1208\"}",
        ["moss-matcha"]        = "{\"bg\":\"#121714\",\"surface\":\"#1A221D\",\"surfaceHover\":\"#222C26\",\"border\":\"#2B3830\",\"text\":\"#EFF3EE\",\"muted\":\"#8C9B90\",\"primary\":\"#B8E986\",\"primaryText\":\"#101B09\"}",
        ["graphite-bone"]      = "{\"bg\":\"#111111\",\"surface\":\"#1A1A1A\",\"surfaceHover\":\"#232323\",\"border\":\"#2B2B2B\",\"text\":\"#FAFAFA\",\"muted\":\"#8F8F8F\",\"primary\":\"#F5F5F5\",\"primaryText\":\"#111111\"}",
        ["charcoal-saffron"]   = "{\"bg\":\"#171615\",\"surface\":\"#22201E\",\"surfaceHover\":\"#2B2825\",\"border\":\"#33302D\",\"text\":\"#F3F1ED\",\"muted\":\"#99938B\",\"primary\":\"#F2B705\",\"primaryText\":\"#1A1604\"}",
        ["zinc-copper"]        = "{\"bg\":\"#161617\",\"surface\":\"#202022\",\"surfaceHover\":\"#29292C\",\"border\":\"#313135\",\"text\":\"#F2F2F3\",\"muted\":\"#94949B\",\"primary\":\"#D47B4A\",\"primaryText\":\"#1A0E07\"}",
        ["plum-apricot"]       = "{\"bg\":\"#191318\",\"surface\":\"#241C23\",\"surfaceHover\":\"#2E242D\",\"border\":\"#382B36\",\"text\":\"#F6EFF4\",\"muted\":\"#A3929E\",\"primary\":\"#EB8A68\",\"primaryText\":\"#21100A\"}",
        ["cinder-rose"]        = "{\"bg\":\"#151415\",\"surface\":\"#201E20\",\"surfaceHover\":\"#292629\",\"border\":\"#332F33\",\"text\":\"#F5F2F4\",\"muted\":\"#9D959B\",\"primary\":\"#E26D7A\",\"primaryText\":\"#1F0B0E\"}",
        ["paper-pine"]         = "{\"bg\":\"#F6F4EF\",\"surface\":\"#FFFFFF\",\"surfaceHover\":\"#F0EDE6\",\"border\":\"#E2DDD2\",\"text\":\"#1C1B18\",\"muted\":\"#6E6A60\",\"primary\":\"#1F5E4B\",\"primaryText\":\"#FFFFFF\"}",
        ["swiss-red"]          = "{\"bg\":\"#ECECE8\",\"surface\":\"#F9F9F6\",\"surfaceHover\":\"#E4E4DE\",\"border\":\"#D4D4CD\",\"text\":\"#141414\",\"muted\":\"#65655E\",\"primary\":\"#D93829\",\"primaryText\":\"#FFFFFF\"}",
        ["sandstone-clay"]     = "{\"bg\":\"#EFEAE2\",\"surface\":\"#FAF7F2\",\"surfaceHover\":\"#E8E0D4\",\"border\":\"#DDD5C7\",\"text\":\"#241E1A\",\"muted\":\"#786D62\",\"primary\":\"#C44D2C\",\"primaryText\":\"#FFFFFF\"}",
        ["porcelain-ochre"]    = "{\"bg\":\"#F4F3F0\",\"surface\":\"#FFFFFF\",\"surfaceHover\":\"#ECEAE4\",\"border\":\"#E4E2DC\",\"text\":\"#1B1B19\",\"muted\":\"#706E68\",\"primary\":\"#B87E14\",\"primaryText\":\"#FFFFFF\"}",
        ["sage-pine"]          = "{\"bg\":\"#E9EFEA\",\"surface\":\"#F8FBF8\",\"surfaceHover\":\"#DFEAE1\",\"border\":\"#CEDBD0\",\"text\":\"#1A2420\",\"muted\":\"#5F7068\",\"primary\":\"#2B463C\",\"primaryText\":\"#FFFFFF\"}",
        ["linen-espresso"]     = "{\"bg\":\"#F5F0E6\",\"surface\":\"#FCF9F4\",\"surfaceHover\":\"#EDE5D7\",\"border\":\"#E2D8C8\",\"text\":\"#261C15\",\"muted\":\"#78685B\",\"primary\":\"#5C3D2E\",\"primaryText\":\"#FFFFFF\"}",
        ["cloud-teal"]         = "{\"bg\":\"#F2F4F3\",\"surface\":\"#FFFFFF\",\"surfaceHover\":\"#E7ECEA\",\"border\":\"#DCE2DF\",\"text\":\"#16201E\",\"muted\":\"#5D6E6A\",\"primary\":\"#0F766E\",\"primaryText\":\"#FFFFFF\"}",
        ["alabaster-ink"]      = "{\"bg\":\"#F7F7F5\",\"surface\":\"#FFFFFF\",\"surfaceHover\":\"#EFEFED\",\"border\":\"#E5E5E0\",\"text\":\"#141414\",\"muted\":\"#666662\",\"primary\":\"#141414\",\"primaryText\":\"#FFFFFF\"}"
    };

    private void ApplyNativeThemeChrome(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object) return;
        try
        {
            ApplyThemeBrushesOnly(payload);
            SaveConfigValue("ThemeChromeJson", payload.GetRawText());

            if (payload.TryGetProperty("id", out var idEl))
            {
                var themeId = idEl.GetString();
                if (!string.IsNullOrWhiteSpace(themeId))
                {
                    SaveConfigValue("ThemeId", themeId!);
                }
            }

            var iconOverride = LoadConfigValue("IconThemeOverride") ?? "auto";
            if (string.Equals(iconOverride, "auto", StringComparison.OrdinalIgnoreCase))
            {
                var spec = JsonSerializer.Deserialize<ThemePaletteIconSpec>(payload.GetRawText());
                if (spec != null)
                {
                    ApplyLiveWindowAndShortcutIcon(spec, syncShortcuts: true);
                }
            }
        }
        catch { }
    }

    private void ApplyLiveWindowAndShortcutIcon(ThemePaletteIconSpec spec, bool syncShortcuts = true)
    {
        try
        {
            var img = ThemeIconService.RenderWindowImageSource(spec);
            if (img != null)
            {
                Icon = img;
            }
            if (syncShortcuts)
            {
                _ = Task.Run(() =>
                {
                    var res = ThemeIconService.ApplyThemeIconToShortcuts(spec);
                    Dispatcher.Invoke(UpdateTrayIconImage);
                    if (_contextMenuEnabled)
                    {
                        ShellIntegrationService.SyncExplorerContextMenu(true, _trustedDevices.GetAllPublic(), null, res.IconPath);
                    }
                });
            }
            else
            {
                _ = Task.Run(() =>
                {
                    ThemeIconService.EnsureThemeIconFile(spec);
                    Dispatcher.Invoke(UpdateTrayIconImage);
                });
            }
        }
        catch { }
    }

    private List<object> HandleSelectFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Files to Send",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            return dialog.FileNames.Select(p => (object)new
            {
                path = p,
                name = Path.GetFileName(p),
                size = new FileInfo(p).Length
            }).ToList();
        }
        return new List<object>();
    }

    private string? HandleSelectDirectory()
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "Choose Folder to Store Received Files",
            ShowNewFolderButton = true
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK &&
            !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            return dialog.SelectedPath;
        }
        return null;
    }

    private void DispatchJsEvent(string eventName, string jsonPayload)
    {
        if (WebView.CoreWebView2 != null)
        {
            WebView.CoreWebView2.ExecuteScriptAsync($"window.__ezshare_dispatch('{eventName}', {jsonPayload});");
        }
    }

    private static string LoadOrCreatePersistentDeviceId(string machineName)
    {
        var saved = LoadConfigValue("DeviceId");
        if (!string.IsNullOrWhiteSpace(saved))
        {
            return saved!;
        }

        var created = $"win_{machineName}_{Guid.NewGuid().ToString("N").Substring(0, 8)}";
        SaveConfigValue("DeviceId", created);
        return created;
    }

    private static string GetConfigFilePath()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShare");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        return Path.Combine(dir, "config.json");
    }

    private static Dictionary<string, string> LoadConfigDictionary()
    {
        try
        {
            var configPath = GetConfigFilePath();
            if (File.Exists(configPath))
            {
                var json = File.ReadAllText(configPath);
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                if (dict != null) return dict;
            }
        }
        catch { }
        return new Dictionary<string, string>();
    }

    private static string? LoadConfigValue(string key)
    {
        var dict = LoadConfigDictionary();
        return dict.TryGetValue(key, out var val) ? val : null;
    }

    private static void SaveConfigValue(string key, string value)
    {
        try
        {
            var configPath = GetConfigFilePath();
            var dict = LoadConfigDictionary();
            dict[key] = value;
            var json = JsonSerializer.Serialize(dict, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(configPath, json);
        }
        catch { }
    }

    private static string LoadSavedDestinationFolder()
    {
        try
        {
            var saved = LoadConfigValue("DestinationFolder");
            if (!string.IsNullOrWhiteSpace(saved))
            {
                if (!Directory.Exists(saved)) Directory.CreateDirectory(saved!);
                return saved!;
            }
        }
        catch { }

        var defaultFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "EzShare");
        try
        {
            if (!Directory.Exists(defaultFolder)) Directory.CreateDirectory(defaultFolder);
        }
        catch { }
        return defaultFolder;
    }

    private static void SaveDestinationFolder(string folder)
    {
        SaveConfigValue("DestinationFolder", folder);
    }

    private void BtnMinimize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void BtnMaximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateMaximizeIcon();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void CustomTitleBar_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            BtnMaximize_Click(sender, e);
        }
        else if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void UpdateMaximizeIcon()
    {
        if (MaximizeIcon != null)
        {
            if (WindowState == WindowState.Maximized)
            {
                MaximizeIcon.Data = System.Windows.Media.Geometry.Parse("M 2,0 L 10,0 10,8 8,8 8,10 0,10 0,2 2,2 Z M 2,2 L 8,2 8,8 2,8 Z");
            }
            else
            {
                MaximizeIcon.Data = System.Windows.Media.Geometry.Parse("M 0,0 L 10,0 10,10 0,10 Z");
            }
        }
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose && _runInBackground)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        if (App.SingleInstance != null)
        {
            App.SingleInstance.CommandReceived -= OnSingleInstanceCommandReceived;
            App.SingleInstance.Dispose();
        }

        CleanupTempZips();
        _discoveryService.Dispose();
        _transferServer.Dispose();
        _transferClient.Dispose();
        _updateService.Dispose();
    }
}
