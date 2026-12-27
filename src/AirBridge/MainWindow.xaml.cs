using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AirBridge.Models;
using AirBridge.Services;
using Microsoft.Win32;
using WinForms = System.Windows.Forms;

namespace AirBridge;

public partial class MainWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly AppSettings _settings;
    private readonly TransferHub _hub;
    private readonly LanServer _server;
    private readonly MdnsResponderService _mdns = new();
    private readonly ClipboardMonitorService _clipboardMonitor;
    private readonly List<string> _initialSendPaths;
    private readonly bool _startMinimized;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _telemetryTimer;
    private readonly Queue<double> _speedHistory = new();
    private readonly Queue<PendingTransferApproval> _approvalQueue = new();
    private readonly Dictionary<UIElement, int> _animTokens = new();
    private PendingTransferApproval? _activeApproval;
    private bool _servicesStarted;
    private bool _isSavingSettings;
    private bool _sharedThumbRefreshQueued;
    private bool _receivedThumbRefreshQueued;
    private List<(string Path, string Name, string? Sha256)> _lightboxItems = new();
    private int _lightboxIndex = -1;
    private bool _isPeerTransferring;

    private WinForms.NotifyIcon? _trayIcon;
    private bool _forceExit;
    private bool _isInitializingUi = true;
    private List<NetworkAdapterOption> _adapters = new();
    private string _currentIp = "127.0.0.1";

    public MainWindow(List<string>? initialSendPaths = null, bool startMinimized = false)
    {
        InitializeComponent();

        _initialSendPaths = initialSendPaths ?? new List<string>();
        _startMinimized = startMinimized;
        _settingsService = new SettingsService();
        _settings = _settingsService.Load();
        _hub = new TransferHub(_settings);
        _server = new LanServer(_hub);
        _clipboardMonitor = new ClipboardMonitorService(Dispatcher);
        _clipboardMonitor.ClipboardTextCaptured += OnLiveClipboardTextCaptured;
        _clipboardMonitor.ClipboardImageCaptured += OnLiveClipboardImageCaptured;

        for (int i = 0; i < 40; i++) _speedHistory.Enqueue(0);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            HideToastAnimated();
        };

        _telemetryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _telemetryTimer.Tick += TelemetryTimer_Tick;

        ApplyCurrentTheme(persist: false);
        ApplyLanguage(_settings.Language, persist: false, showToast: false);
        WireHubEvents();
        SetWindowIcon();
        SetupTrayIcon();
        SyncControlsFromSettings();

        SourceInitialized += (_, _) =>
        {
            WindowDwmHelper.ApplyModernChrome(this, IsDarkTheme);
            AttachClipboardMonitorIfReady();
        };
        Loaded += MainWindow_Loaded;
    }

    private bool IsDarkTheme => !string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase);

    public void StartServicesSilently()
    {
        _ = EnsureServicesStartedAsync();
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await EnsureServicesStartedAsync();
        UpdateNavIndicator(GetSelectedTabIndex(), animate: false);
        RedrawSparkline();
    }

    private async Task EnsureServicesStartedAsync()
    {
        if (_servicesStarted) return;
        _servicesStarted = true;

        try
        {
            int actualPort = await _server.StartAsync(_settings.Port);
            _settings.Port = actualPort;
            _settingsService.Save(_settings);

            UpdateServerStatusBadge();
            RefreshAdapters();
            StartOrUpdateMdns();
            UpdateFirewallButtonState();
            RefreshAllLists();
            AttachClipboardMonitorIfReady();
            _telemetryTimer.Start();
            _isInitializingUi = false;

            if (_initialSendPaths.Count > 0)
            {
                AddPathsToShare(_initialSendPaths);
            }
            else if (!_startMinimized && _hub.GetPendingResumeCount() > 0)
            {
                ShowToast($"发现 {_hub.GetPendingResumeCount()} 个未完成断点缓存，重新选择原文件可接着传");
            }
        }
        catch (Exception ex)
        {
            _servicesStarted = false;
            ServerStatusText.Text = "服务启动失败";
            ServerDot.Fill = (Brush)FindResource("DangerBrush");
            if (IsVisible)
            {
                MessageBox.Show(this, $"无法启动局域网服务：{ex.Message}", "AirBridge 启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void UpdateServerStatusBadge()
    {
        string schemeTag = _server.IsHttpsActive ? LocalizationService.T("StatusHttpsTag") : string.Empty;
        ServerStatusText.Text = LocalizationService.T("StatusRunning", schemeTag, ActivePort);
        ServerDot.Fill = (Brush)FindResource("GreenBrush");
        UpdateTelemetryProtoBadge();
    }

    private void UpdateTelemetryProtoBadge()
    {
        if (TelemetryProtoText == null || TelemetryProtoBadge == null) return;
        string proto = _server.IsHttpsActive ? "HTTPS TLS" : "HTTP LAN";
        string mdnsTag = _mdns.IsActive ? " · mDNS" : string.Empty;
        TelemetryProtoText.Text = proto + mdnsTag;
        if (_server.IsHttpsActive)
        {
            TelemetryProtoBadge.Background = (Brush)FindResource("GreenSoftBrush");
            TelemetryProtoText.Foreground = (Brush)FindResource("GreenBrush");
        }
        else
        {
            TelemetryProtoBadge.Background = (Brush)FindResource("AccentSoftBrush");
            TelemetryProtoText.Foreground = (Brush)FindResource("AccentBrush");
        }
    }

    private void ApplyLanguage(string langCode, bool persist, bool showToast)
    {
        string normalized = LocalizationService.NormalizeLanguage(langCode);
        _settings.Language = normalized;
        LocalizationService.ApplyLanguage(normalized);

        if (LanguagePillText != null)
        {
            LanguagePillText.Text = LocalizationService.GetShortDisplayLabel(normalized);
        }

        if (persist)
        {
            _settingsService.Save(_settings);
            _hub.BroadcastEventFireAndForget("shared_updated");
        }

        // Refresh all dynamically formatted C# text bindings & tray menu
        RebuildTrayMenu();
        UpdateCurrentPageTitle(GetSelectedTabIndex());
        if (_servicesStarted)
        {
            UpdateServerStatusBadge();
            UpdateConnectionQrAndUrl();
            UpdateFirewallButtonState();
            RefreshAllLists();
            RefreshPeerRadarState();
            RedrawSparkline();
        }

        if (showToast)
        {
            ShowToast(LocalizationService.T("ToastLangSwitched", LocalizationService.GetFullDisplayName(normalized)));
        }
    }

    private void CycleLanguage_Click(object sender, RoutedEventArgs e)
    {
        string next = LocalizationService.GetNextLanguage(_settings.Language);
        ApplyLanguage(next, persist: true, showToast: true);
    }

    private void RebuildTrayMenu()
    {
        if (_trayIcon == null) return;
        try
        {
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add(LocalizationService.T("TrayOpen"), null, (_, _) => Dispatcher.BeginInvoke(RestoreFromTray));
            menu.Items.Add(LocalizationService.T("TrayOpenDir"), null, (_, _) => Dispatcher.BeginInvoke(OpenSaveDirectory));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(LocalizationService.T("TrayExit"), null, (_, _) => Dispatcher.BeginInvoke(ExitApplication));
            _trayIcon.ContextMenuStrip = menu;
        }
        catch { }
    }

    private void ApplyCurrentTheme(bool persist)
    {
        bool dark = IsDarkTheme;
        App.ApplyTheme(dark);
        WindowDwmHelper.ApplyModernChrome(this, dark);

        // Update sun/moon icon path
        ThemeToggleIcon.Data = dark
            ? Geometry.Parse("M 12,3 V 5 M 12,19 V 21 M 4.2,4.2 L 5.6,5.6 M 18.4,18.4 L 19.8,19.8 M 3,12 H 5 M 19,12 H 21 M 4.2,19.8 L 5.6,18.4 M 18.4,5.6 L 19.8,4.2 M 16,12 A 4,4 0 1 1 8,12 A 4,4 0 1 1 16,12 Z")
            : Geometry.Parse("M 12,3 A 9,9 0 1 0 21,12 A 7,7 0 0 1 12,3 Z");

        if (persist)
        {
            _settingsService.Save(_settings);
            RefreshAllLists();
            UpdateTelemetryProtoBadge();
        }
    }

    private void WireHubEvents()
    {
        _hub.SharedItemsChanged += () => Dispatcher.BeginInvoke(RefreshSharedList);
        _hub.ReceivedFilesChanged += () => Dispatcher.BeginInvoke(RefreshReceivedList);
        _hub.TextMessagesChanged += () => Dispatcher.BeginInvoke(RefreshTextList);
        _hub.ClientsChanged += () => Dispatcher.BeginInvoke(RefreshClientStatus);
        _hub.LibraryRootsChanged += () => Dispatcher.BeginInvoke(RefreshLibraryList);
        _mdns.PeersChanged += () => Dispatcher.BeginInvoke(RefreshPeerRadarState);

        _hub.IncomingTextFromPhone += msg => Dispatcher.BeginInvoke(() =>
        {
            if (_settings.AutoCopyIncomingText)
            {
                TrySetClipboard(msg.Content);
                ShowToast("收到手机文字并已自动写入剪贴板");
            }
            else
            {
                ShowToast("收到来自手机的新文字");
            }
        });

        _hub.FileReceivedFromPhone += record => Dispatcher.BeginInvoke(() =>
        {
            UpdateDiskSpaceDisplay();
            ShowToast($"已接收：{record.FileName} ({SharedItem.FormatBytes(record.ReceivedBytes)})");
            if (_settings.AutoOpenReceivedFile && File.Exists(record.SavedPath))
            {
                try { Process.Start(new ProcessStartInfo(record.SavedPath) { UseShellExecute = true }); } catch { }
            }
            if (!IsVisible || WindowState == WindowState.Minimized)
            {
                _trayIcon?.ShowBalloonTip(
                    2500,
                    "AirBridge 收到新文件",
                    $"{record.FileName} ({SharedItem.FormatBytes(record.ReceivedBytes)})",
                    WinForms.ToolTipIcon.Info);
            }
        });

        _hub.ClipboardImageReceivedFromPhone += record => Dispatcher.BeginInvoke(() =>
        {
            if (_settings.AutoCopyIncomingText && File.Exists(record.SavedPath))
            {
                _clipboardMonitor.MarkSelfWriteImage();
                if (TrySetClipboardImageFromFile(record.SavedPath))
                {
                    ShowToast($"收到手机截图并已写入 Windows 剪贴板（直接 Ctrl+V 可用）");
                }
            }
        });

        _hub.StatusNotification += msg => Dispatcher.BeginInvoke(() => ShowToast(msg));

        _hub.TransferApprovalRequested += pending => Dispatcher.BeginInvoke(() => EnqueueApprovalRequest(pending));
    }

    public void HandleExternalIpcMessage(IpcMessage message)
    {
        if (string.Equals(message.Action, "send", StringComparison.OrdinalIgnoreCase) && message.Paths.Count > 0)
        {
            AddPathsToShare(message.Paths, fromContextMenu: true);
            RestoreFromTray();
        }
        else
        {
            RestoreFromTray();
        }
    }

    private void SetWindowIcon()
    {
        try
        {
            using var ms = new MemoryStream(IconGenerator.GetSquircleLogoPng());
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();

            Icon = bmp;
            if (BrandLogoImage != null)
            {
                BrandLogoImage.Source = bmp;
            }
        }
        catch
        {
            // Keep default window icon if unavailable
        }
    }

    private void SetupTrayIcon()
    {
        try
        {
            var menu = new WinForms.ContextMenuStrip();
            menu.Items.Add(LocalizationService.T("TrayOpen"), null, (_, _) => Dispatcher.BeginInvoke(RestoreFromTray));
            menu.Items.Add(LocalizationService.T("TrayOpenDir"), null, (_, _) => Dispatcher.BeginInvoke(OpenSaveDirectory));
            menu.Items.Add(new WinForms.ToolStripSeparator());
            menu.Items.Add(LocalizationService.T("TrayExit"), null, (_, _) => Dispatcher.BeginInvoke(ExitApplication));

            _trayIcon = new WinForms.NotifyIcon
            {
                Text = "AirBridge · iOS ↔ Windows 极速互传",
                Icon = IconGenerator.CreateTrayIcon(),
                ContextMenuStrip = menu,
                Visible = true
            };
            _trayIcon.DoubleClick += (_, _) => Dispatcher.BeginInvoke(RestoreFromTray);
        }
        catch
        {
            // Continue cleanly even if tray creation is blocked
        }
    }

    private void SyncControlsFromSettings()
    {
        _isInitializingUi = true;
        PreferMdnsCheckBox.IsChecked = _settings.PreferMdnsAddress;
        ContextMenuCheckBox.IsChecked = ShellIntegrationService.IsContextMenuInstalled();
        RequirePinCheckBox.IsChecked = _settings.RequirePin;
        FixedPinCheckBox.IsChecked = _settings.KeepFixedPin;
        AutoCopyTextCheckBox.IsChecked = _settings.AutoCopyIncomingText;
        AutoSyncClipboardCheckBox.IsChecked = _settings.AutoSyncClipboardToPhone;
        ClipboardLiveBadge.Visibility = _settings.AutoSyncClipboardToPhone ? Visibility.Visible : Visibility.Collapsed;
        MinimizeToTrayCheckBox.IsChecked = _settings.MinimizeToTray;
        SaveDirText.Text = _settings.SaveDirectory;
        SelectChunkModeInCombo(_settings.ChunkMode);
        UpdateDiskSpaceDisplay();
        UpdatePinDisplay();
        _isInitializingUi = false;
    }

    private void SelectChunkModeInCombo(string? mode)
    {
        string normalized = (mode ?? "auto").ToLowerInvariant();
        foreach (ComboBoxItem item in ChunkModeComboBox.Items)
        {
            if (string.Equals(item.Tag as string, normalized, StringComparison.OrdinalIgnoreCase))
            {
                ChunkModeComboBox.SelectedItem = item;
                return;
            }
        }
        ChunkModeComboBox.SelectedIndex = 0;
    }

    private void UpdateDiskSpaceDisplay()
    {
        var disk = _hub.GetSaveDriveStatus();
        if (disk == null)
        {
            DiskSpaceText.Text = LocalizationService.T("DiskNoLimit");
            return;
        }

        bool isFat32 = string.Equals(disk.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase);
        bool lowSpace = disk.AvailableFreeBytes < 5L * 1024L * 1024L * 1024L;

        if (isFat32)
        {
            DiskSpacePill.Background = (Brush)FindResource("OrangeSoftBrush");
            DiskSpaceText.Foreground = (Brush)FindResource("OrangeBrush");
            DiskSpaceText.Text = LocalizationService.T("DiskFat32", SharedItem.FormatBytes(disk.AvailableFreeBytes));
        }
        else if (lowSpace)
        {
            DiskSpacePill.Background = (Brush)FindResource("OrangeSoftBrush");
            DiskSpaceText.Foreground = (Brush)FindResource("OrangeBrush");
            DiskSpaceText.Text = LocalizationService.T("DiskLow", SharedItem.FormatBytes(disk.AvailableFreeBytes));
        }
        else
        {
            DiskSpacePill.Background = (Brush)FindResource("GreenSoftBrush");
            DiskSpaceText.Foreground = (Brush)FindResource("GreenBrush");
            DiskSpaceText.Text = LocalizationService.T("DiskOk", SharedItem.FormatBytes(disk.AvailableFreeBytes), disk.DriveFormat);
        }
    }

    private void UpdatePinDisplay()
    {
        string pin = _settings.Pin.PadRight(6, '0');
        TextBlock[] cells = { PinDigit0, PinDigit1, PinDigit2, PinDigit3, PinDigit4, PinDigit5 };
        for (int i = 0; i < 6; i++)
        {
            cells[i].Text = pin[i].ToString();
        }
        PinDigitsGrid.Opacity = _settings.RequirePin ? 1.0 : 0.35;
    }

    private void RefreshAdapters()
    {
        _adapters = NetworkService.GetCandidateAdapters();
        string? previousIp = _currentIp;

        AdapterComboBox.ItemsSource = _adapters;
        var match = _adapters.FirstOrDefault(a => a.IpAddress == previousIp) ?? _adapters.First();
        AdapterComboBox.SelectedItem = match;
        _currentIp = match.IpAddress;
        UpdateConnectionQrAndUrl();
    }

    private string ActiveScheme => _server.IsHttpsActive ? "https" : "http";

    private int ActivePort => _server.BoundPort > 0 ? _server.BoundPort : _settings.Port;

    private string MdnsFullHost => $"{MdnsResponderService.SanitizeHostLabel(_settings.MdnsHostName)}.local";

    private string BuildIpBaseUrl() => $"{ActiveScheme}://{_currentIp}:{ActivePort}";

    private string BuildMdnsBaseUrl() => $"{ActiveScheme}://{MdnsFullHost}:{ActivePort}";

    private string BuildCaCertDownloadUrl()
    {
        int certPort = _server.CertHelperHttpPort > 0 ? _server.CertHelperHttpPort : ActivePort;
        string scheme = _server.CertHelperHttpPort > 0 ? "http" : ActiveScheme;
        return $"{scheme}://{_currentIp}:{certPort}/cert-guide";
    }

    private string BuildBaseUrl() => (_settings.PreferMdnsAddress && _mdns.IsActive) ? BuildMdnsBaseUrl() : BuildIpBaseUrl();

    private string BuildQrUrl()
    {
        // QR code uses selected primary URL (mDNS airbridge.local when active & preferred, otherwise direct LAN IP)
        string baseUrl = BuildBaseUrl();
        return _settings.RequirePin ? $"{baseUrl}/?t={_settings.Pin}" : baseUrl;
    }

    private string BuildShortcutUploadUrl()
    {
        string baseUrl = _settings.PreferMdnsAddress ? BuildMdnsBaseUrl() : BuildIpBaseUrl();
        return _settings.RequirePin ? $"{baseUrl}/api/shortcut/upload?token={_settings.Pin}" : $"{baseUrl}/api/shortcut/upload";
    }

    private string BuildShortcutTextUrl()
    {
        string baseUrl = _settings.PreferMdnsAddress ? BuildMdnsBaseUrl() : BuildIpBaseUrl();
        return _settings.RequirePin ? $"{baseUrl}/api/shortcut/text?token={_settings.Pin}" : $"{baseUrl}/api/shortcut/text";
    }

    private void StartOrUpdateMdns()
    {
        if (!IPAddress.TryParse(_currentIp, out var ip)) return;

        if (!_mdns.IsActive)
        {
            _mdns.Start(_settings.MdnsHostName, ip, ActivePort, _settings.DeviceName, _server.IsHttpsActive);
        }
        else
        {
            _mdns.UpdateEndpoint(ip, ActivePort, _settings.DeviceName, _server.IsHttpsActive);
        }

        UpdateConnectionQrAndUrl();
        UpdateTelemetryProtoBadge();
        RefreshPeerRadarState();
    }

    private void UpdateConnectionQrAndUrl()
    {
        string primaryUrl = BuildBaseUrl();
        LanUrlText.Text = primaryUrl;

        if (_settings.PreferMdnsAddress && _mdns.IsActive)
        {
            SecondaryAddressText.Text = LocalizationService.T("SecondaryIp", BuildIpBaseUrl());
        }
        else
        {
            SecondaryAddressText.Text = _mdns.IsActive
                ? LocalizationService.T("SecondaryMdns", BuildMdnsBaseUrl())
                : LocalizationService.T("SecondaryMdnsOff");
        }

        ModalShortcutFileUrl.Text = BuildShortcutUploadUrl();
        ModalShortcutTextUrl.Text = BuildShortcutTextUrl();
        HttpsCertUrlText.Text = LocalizationService.T("SettingsCertUrlFmt", BuildCaCertDownloadUrl());
        try
        {
            QrCodeImage.Source = QrCodeGenerator.CreateWpfBitmap(BuildQrUrl(), pixelsPerModule: 10, quietZoneModules: 3);
        }
        catch
        {
            // Ignore QR errors
        }
    }

    private void UpdateFirewallButtonState()
    {
        int port = _server.BoundPort > 0 ? _server.BoundPort : _settings.Port;
        _ = Task.Run(() =>
        {
            bool ok = NetworkService.IsFirewallRuleConfigured(port);
            Dispatcher.BeginInvoke(() => SetFirewallVisualState(ok));
        });
    }

    private void SetFirewallVisualState(bool configured)
    {
        if (configured)
        {
            FirewallButtonText.Text = LocalizationService.T("FirewallAllowed");
            FirewallIcon.Stroke = (Brush)FindResource("GreenBrush");
        }
        else
        {
            FirewallButtonText.Text = LocalizationService.T("FirewallAllowBtn");
            FirewallIcon.Stroke = (Brush)FindResource("AccentBrush");
        }
    }

    private void RefreshAllLists()
    {
        RefreshSharedList();
        RefreshReceivedList();
        RefreshLibraryList();
        RefreshTextList();
        RefreshClientStatus();
        UpdateDiskSpaceDisplay();
    }

    private void RefreshLibraryList()
    {
        var roots = _hub.GetLibraryRoots();
        LibraryCountBadge.Text = roots.Count.ToString();
        LibraryEmptyHint.Visibility = roots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var okBg = (Brush)FindResource("GreenSoftBrush");
        var okFg = (Brush)FindResource("GreenBrush");
        var warnBg = (Brush)FindResource("OrangeSoftBrush");
        var warnFg = (Brush)FindResource("OrangeBrush");

        LibraryItemsControl.ItemsSource = roots.Select(r => new LibraryRootRowVm
        {
            Id = r.Id,
            Name = r.Name,
            FullPath = r.FullPath,
            StatusLabel = r.Exists ? LocalizationService.T("LibraryStatusOk") : LocalizationService.T("LibraryStatusMissing"),
            StatusBgBrush = r.Exists ? okBg : warnBg,
            StatusFgBrush = r.Exists ? okFg : warnFg
        }).ToList();
    }

    private void ScheduleSharedThumbRefresh()
    {
        if (_sharedThumbRefreshQueued) return;
        _sharedThumbRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _sharedThumbRefreshQueued = false;
            RefreshSharedList();
        });
    }

    private void ScheduleReceivedThumbRefresh()
    {
        if (_receivedThumbRefreshQueued) return;
        _receivedThumbRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _receivedThumbRefreshQueued = false;
            RefreshReceivedList();
        });
    }

    private void RefreshSharedList()
    {
        var items = _hub.GetSharedItems();
        SendCountBadge.Text = items.Count.ToString();
        SharedEmptyHint.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        SharedItemsControl.ItemsSource = items.Select(i =>
        {
            BitmapSource? thumb = null;
            if (!i.IsDirectory)
            {
                if (!ThumbnailHelper.TryGetCachedThumbnail(i.FullPath, out thumb))
                {
                    ThumbnailHelper.WarmThumbnailAsync(i.FullPath, ScheduleSharedThumbRefresh);
                }
            }
            (string shortLabel, Brush bg, Brush fg) = GetTypeBadgeVisual(i.Name, i.IsDirectory);
            return new SharedRowVm
            {
                Id = i.Id,
                Name = i.Name,
                FullPath = i.FullPath,
                Thumbnail = thumb,
                ThumbnailVisibility = thumb != null ? Visibility.Visible : Visibility.Collapsed,
                VectorBadgeVisibility = thumb == null ? Visibility.Visible : Visibility.Collapsed,
                PreviewButtonVisibility = !i.IsDirectory && ThumbnailHelper.IsSupportedImage(i.FullPath) ? Visibility.Visible : Visibility.Collapsed,
                TypeShortLabel = shortLabel,
                BadgeBgBrush = bg,
                BadgeFgBrush = fg,
                Subtitle = LocalizationService.T("SharedItemSub", i.KindBadge, i.FormattedSize, i.DownloadCount)
            };
        }).ToList();
    }

    private string _selectedReceivedCategory = "all";

    private void RefreshReceivedList()
    {
        var allItems = _hub.GetReceivedFiles();
        int completedCount = allItems.Count(x => x.Status == TransferStatus.Completed);
        int activeCount = allItems.Count(x => x.Status == TransferStatus.InProgress);

        ReceiveTabLabel.Text = activeCount > 0 ? LocalizationService.T("NavReceiving") : LocalizationService.T("NavReceive");
        ReceiveCountBadge.Text = completedCount.ToString();

        string search = ReceivedSearchBox?.Text.Trim() ?? string.Empty;
        string category = _selectedReceivedCategory;

        var filtered = allItems.Where(r =>
        {
            if (category != "all" && !string.Equals(MediaOrganizerService.ClassifyFileCategory(r.FileName), category, StringComparison.Ordinal))
            {
                return false;
            }
            if (!string.IsNullOrEmpty(search))
            {
                bool matchName = r.FileName.Contains(search, StringComparison.OrdinalIgnoreCase);
                bool matchSrc = r.Source.Contains(search, StringComparison.OrdinalIgnoreCase);
                bool matchHash = !string.IsNullOrEmpty(r.Sha256Hex) && r.Sha256Hex.Contains(search, StringComparison.OrdinalIgnoreCase);
                if (!matchName && !matchSrc && !matchHash) return false;
            }
            return true;
        }).ToList();

        ReceivedEmptyHint.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (ReceivedEmptyTitleText != null)
        {
            ReceivedEmptyTitleText.Text = allItems.Count > 0 && filtered.Count == 0
                ? LocalizationService.T("ReceiveEmptyFiltered")
                : LocalizationService.T("ReceiveEmptyTitle");
        }

        ReceivedItemsControl.ItemsSource = filtered.Select(r =>
        {
            bool done = r.Status == TransferStatus.Completed;
            bool active = r.Status == TransferStatus.InProgress;
            BitmapSource? thumb = null;
            if (done)
            {
                if (!ThumbnailHelper.TryGetCachedThumbnail(r.SavedPath, out thumb))
                {
                    ThumbnailHelper.WarmThumbnailAsync(r.SavedPath, ScheduleReceivedThumbRefresh);
                }
            }
            (string shortLabel, Brush bg, Brush fg) = GetTypeBadgeVisual(r.FileName, false);

            string subtitle = r.Status switch
            {
                TransferStatus.InProgress =>
                    $"{SharedItem.FormatBytes(r.ReceivedBytes)} / {SharedItem.FormatBytes(r.TotalBytes)} · {r.ProgressPercent:0}% · {r.Source}",
                TransferStatus.Completed =>
                    $"{SharedItem.FormatBytes(r.ReceivedBytes)} · 来自 {r.Source} · {(r.CompletedAt ?? r.StartedAt):MM-dd HH:mm:ss}",
                TransferStatus.Cancelled => $"已取消 · {r.Source}",
                _ => $"失败: {r.ErrorMessage}"
            };

            bool hasHash = done && !string.IsNullOrEmpty(r.Sha256Hex);
            string hashLabel = !hasHash
                ? string.Empty
                : (r.IntegrityVerified == true
                    ? $"SHA-256 ✓ {r.Sha256Hex![..8]}"
                    : $"SHA-256 · {r.Sha256Hex![..8]}");

            return new ReceivedRowVm
            {
                Id = r.Id,
                FileName = r.FileName,
                SavedPath = r.SavedPath,
                Thumbnail = thumb,
                ThumbnailVisibility = thumb != null ? Visibility.Visible : Visibility.Collapsed,
                VectorBadgeVisibility = thumb == null ? Visibility.Visible : Visibility.Collapsed,
                PreviewButtonVisibility = done && ThumbnailHelper.IsSupportedImage(r.SavedPath) && File.Exists(r.SavedPath)
                    ? Visibility.Visible
                    : Visibility.Collapsed,
                TypeShortLabel = shortLabel,
                BadgeBgBrush = bg,
                BadgeFgBrush = fg,
                StatusSubtitle = subtitle,
                ProgressPercent = r.ProgressPercent,
                SpeedText = $"{SharedItem.FormatBytes((long)r.SpeedBytesPerSecond)}/s",
                SpeedBadgeVisibility = active ? Visibility.Visible : Visibility.Collapsed,
                ProgressVisibility = active ? Visibility.Visible : Visibility.Collapsed,
                CompletedActionsVisibility = done ? Visibility.Visible : Visibility.Collapsed,
                Sha256Hex = r.Sha256Hex ?? string.Empty,
                HashBadgeText = hashLabel,
                HashBadgeVisibility = hasHash ? Visibility.Visible : Visibility.Collapsed
            };
        }).ToList();
    }

    private void RefreshTextList()
    {
        var allMsgs = _hub.GetTextMessages();
        TextCountBadge.Text = allMsgs.Count.ToString();

        string search = TextSearchBox?.Text.Trim() ?? string.Empty;
        var msgs = string.IsNullOrEmpty(search)
            ? allMsgs
            : allMsgs.Where(m =>
                m.Content.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                m.Sender.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();

        TextEmptyHint.Visibility = msgs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var surfaceBrush = (Brush)FindResource("Surface2Brush");
        var accentSoft = (Brush)FindResource("AccentSoftBrush");

        TextItemsControl.ItemsSource = msgs.Select(m => new TextRowVm
        {
            Id = m.Id,
            Content = m.Content,
            CardBgBrush = m.Sender == "Windows" ? accentSoft : surfaceBrush,
            Header = m.Sender == "Windows"
                ? LocalizationService.T("TextFromWindows", m.CreatedAt.ToString("MM-dd HH:mm:ss"))
                : LocalizationService.T("TextFromRemote", m.Sender, m.CreatedAt.ToString("MM-dd HH:mm:ss"))
        }).ToList();
    }

    private void ReceivedFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (ClearReceivedSearchBtn != null && ReceivedSearchBox != null)
        {
            ClearReceivedSearchBtn.Visibility = string.IsNullOrEmpty(ReceivedSearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        }
        if (!_isInitializingUi) RefreshReceivedList();
    }

    private void ReceivedCategoryChip_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string tag)
        {
            _selectedReceivedCategory = tag;
            if (!_isInitializingUi) RefreshReceivedList();
        }
    }

    private void ClearReceivedSearch_Click(object sender, RoutedEventArgs e)
    {
        ReceivedSearchBox.Text = string.Empty;
        ReceivedSearchBox.Focus();
    }

    private void TextSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ClearTextSearchBtn != null && TextSearchBox != null)
        {
            ClearTextSearchBtn.Visibility = string.IsNullOrEmpty(TextSearchBox.Text) ? Visibility.Collapsed : Visibility.Visible;
        }
        if (!_isInitializingUi) RefreshTextList();
    }

    private void ClearTextSearch_Click(object sender, RoutedEventArgs e)
    {
        TextSearchBox.Text = string.Empty;
        TextSearchBox.Focus();
    }

    private void CopySha256_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string hash && !string.IsNullOrWhiteSpace(hash))
        {
            TrySetClipboard(hash);
            ShowToast($"已复制完整 SHA-256：{hash[..16]}…");
        }
    }

    private void RefreshClientStatus()
    {
        var clients = _hub.GetConnectedClients();
        if (clients.Count == 0)
        {
            ClientStatusPill.Background = (Brush)FindResource("OrangeSoftBrush");
            ClientStatusDot.Fill = (Brush)FindResource("OrangeBrush");
            ClientPulseRing.Visibility = Visibility.Collapsed;
            ConnectedClientsText.Foreground = (Brush)FindResource("OrangeBrush");
            ConnectedClientsText.Text = LocalizationService.T("WaitingIphone");
        }
        else
        {
            ClientStatusPill.Background = (Brush)FindResource("GreenSoftBrush");
            ClientStatusDot.Fill = (Brush)FindResource("GreenBrush");
            ClientPulseRing.Visibility = Visibility.Visible;
            ConnectedClientsText.Foreground = (Brush)FindResource("GreenBrush");
            ConnectedClientsText.Text = clients.Count == 1
                ? LocalizationService.T("ConnectedSingle", clients[0].DeviceLabel)
                : LocalizationService.T("ConnectedMulti", clients.Count);
        }

        if (DevicesModal.Visibility == Visibility.Visible)
        {
            RefreshDevicesModalList();
        }
    }

    // ---------- Live Throughput Sparkline ----------

    private void TelemetryTimer_Tick(object? sender, EventArgs e)
    {
        var (currentBps, peakBps, totalBytes) = _hub.SampleThroughput(1.0);
        double currentMbps = currentBps / (1024.0 * 1024.0);
        double peakMbps = peakBps / (1024.0 * 1024.0);

        _speedHistory.Dequeue();
        _speedHistory.Enqueue(currentMbps);

        LiveSpeedText.Text = currentMbps >= 100 ? $"{currentMbps:0} MB/s" : $"{currentMbps:0.0} MB/s";
        PeakSpeedText.Text = LocalizationService.T("PeakSpeedFmt", peakMbps);

        string bandHint = (currentMbps > 0.2 && currentMbps < 8.0)
            ? LocalizationService.T("BandSlowHint")
            : LocalizationService.T("BandNormalHint");
        SessionTotalText.Text = LocalizationService.T("SessionTotalFmt", SharedItem.FormatBytes(totalBytes), bandHint);

        RedrawSparkline();
    }

    private void SparklineCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RedrawSparkline();

    private void RedrawSparkline()
    {
        double w = SparklineCanvas.ActualWidth;
        double h = SparklineCanvas.ActualHeight;
        if (w <= 4 || h <= 4) return;

        double[] samples = _speedHistory.ToArray();
        double maxVal = Math.Max(10.0, samples.Max() * 1.15);
        double stepX = w / Math.Max(1, samples.Length - 1);

        var linePts = new PointCollection(samples.Length);
        var areaPts = new PointCollection(samples.Length + 2) { new Point(0, h) };

        for (int i = 0; i < samples.Length; i++)
        {
            double x = i * stepX;
            double ratio = Math.Clamp(samples[i] / maxVal, 0, 1);
            double y = h - 3 - ratio * (h - 6);
            var pt = new Point(x, y);
            linePts.Add(pt);
            areaPts.Add(pt);
        }
        areaPts.Add(new Point(w, h));

        SparklineLine.Points = linePts;
        SparklineArea.Points = areaPts;

        if (linePts.Count > 0)
        {
            Point tip = linePts[^1];
            Canvas.SetLeft(SparklineTipDot, tip.X - 3);
            Canvas.SetTop(SparklineTipDot, tip.Y - 3);
            Canvas.SetLeft(SparklineTipHalo, tip.X - 5);
            Canvas.SetTop(SparklineTipHalo, tip.Y - 5);
        }
    }

    // ---------- Kinetic Animation Helpers (GPU RenderTransform + Opacity) ----------

    private int GetSelectedTabIndex() =>
        NavReceiveRadio?.IsChecked == true ? 1
        : (NavLibraryRadio?.IsChecked == true ? 2
        : (NavTextRadio?.IsChecked == true ? 3 : 0));

    private void NavHostGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateNavIndicator(GetSelectedTabIndex(), animate: false);
    }

    private void UpdateCurrentPageTitle(int tabIndex)
    {
        if (CurrentPageTitleText == null) return;
        CurrentPageTitleText.Text = tabIndex switch
        {
            1 => LocalizationService.T("NavReceive"),
            2 => LocalizationService.T("NavLibrary"),
            3 => LocalizationService.T("NavClipboard"),
            _ => LocalizationService.T("NavSend")
        };
    }

    private void UpdateNavIndicator(int tabIndex, bool animate)
    {
        UpdateCurrentPageTitle(tabIndex);
        if (NavHostGrid == null || NavIndicatorBorder == null || NavHostGrid.ActualWidth <= 0) return;

        // Vertical macOS Sidebar Sliding Pill (each row is 36px high + 2px spacing = 38px pitch)
        const double rowHeight = 36.0;
        const double rowPitch = 38.0;
        NavIndicatorBorder.Width = Math.Max(0, NavHostGrid.ActualWidth);
        NavIndicatorBorder.Height = rowHeight;
        double targetY = tabIndex * rowPitch;

        if (!animate)
        {
            NavIndicatorY.BeginAnimation(TranslateTransform.YProperty, null);
            NavIndicatorY.Y = targetY;
            return;
        }

        var anim = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        NavIndicatorY.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    private static void AnimatePanelEntrance(Border panel, TranslateTransform translateY)
    {
        panel.Opacity = 0;
        translateY.Y = 12;

        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var slide = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        panel.BeginAnimation(OpacityProperty, fade);
        translateY.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    private void AnimatePinCascade()
    {
        ScaleTransform[] scales = { PinTileScale0, PinTileScale1, PinTileScale2, PinTileScale3, PinTileScale4, PinTileScale5 };
        for (int i = 0; i < scales.Length; i++)
        {
            var delay = TimeSpan.FromMilliseconds(i * 35);
            var sx = new DoubleAnimation(0.76, 1.0, TimeSpan.FromMilliseconds(260))
            {
                BeginTime = delay,
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 }
            };
            var sy = new DoubleAnimation(0.76, 1.0, TimeSpan.FromMilliseconds(260))
            {
                BeginTime = delay,
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 }
            };
            scales[i].BeginAnimation(ScaleTransform.ScaleXProperty, sx);
            scales[i].BeginAnimation(ScaleTransform.ScaleYProperty, sy);
        }
    }

    private int NextAnimToken(UIElement elem)
    {
        int next = _animTokens.TryGetValue(elem, out int cur) ? cur + 1 : 1;
        _animTokens[elem] = next;
        return next;
    }

    private void ShowModalAnimated(Grid backdrop, ScaleTransform scale, TranslateTransform translateY)
    {
        NextAnimToken(backdrop);
        backdrop.Opacity = 0;
        backdrop.Visibility = Visibility.Visible;

        backdrop.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });

        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.22 };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
        translateY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(230))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void HideModalAnimated(Grid backdrop)
    {
        if (backdrop.Visibility != Visibility.Visible) return;
        int token = NextAnimToken(backdrop);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) =>
        {
            if (_animTokens.TryGetValue(backdrop, out int cur) && cur == token)
            {
                backdrop.Visibility = Visibility.Collapsed;
            }
        };
        backdrop.BeginAnimation(OpacityProperty, fade);
    }

    // ---------- Settings Modal (Custom Port, Device Name, Auto-Start, HEIC, Archive, Confirm, HTTPS) ----------

    private void OpenSettingsModal_Click(object sender, RoutedEventArgs e)
    {
        SelectLanguageInSettingsCombo(_settings.Language);
        SettingDeviceNameBox.Text = _settings.DeviceName;
        SettingMdnsHostBox.Text = MdnsResponderService.SanitizeHostLabel(_settings.MdnsHostName);
        SettingPortBox.Text = ActivePort.ToString();
        SettingAutoStartCheckBox.IsChecked = ShellIntegrationService.IsAutoStartEnabled();
        SettingHeicToJpgCheckBox.IsChecked = _settings.AutoConvertHeicToJpg;
        SettingAutoOrganizeCheckBox.IsChecked = _settings.AutoOrganizeReceivedFiles;
        SettingAutoOpenCheckBox.IsChecked = _settings.AutoOpenReceivedFile;
        SettingRequireConfirmCheckBox.IsChecked = _settings.RequireConfirmBeforeReceive;
        SettingEnableHttpsCheckBox.IsChecked = _settings.EnableHttps;
        PendingCacheInfoText.Text = LocalizationService.T("SettingsPendingCache", _hub.GetPendingResumeCount());
        HttpsCertUrlText.Text = LocalizationService.T("SettingsCertUrlFmt", BuildCaCertDownloadUrl());
        ShowModalAnimated(SettingsModal, SettingsModalScale, SettingsModalY);
    }

    private void SelectLanguageInSettingsCombo(string? lang)
    {
        string norm = LocalizationService.NormalizeLanguage(lang);
        foreach (ComboBoxItem item in SettingLanguageCombo.Items)
        {
            if (string.Equals(item.Tag as string, norm, StringComparison.OrdinalIgnoreCase))
            {
                SettingLanguageCombo.SelectedItem = item;
                return;
            }
        }
        SettingLanguageCombo.SelectedIndex = 0;
    }

    private void CloseSettingsModal_Click(object sender, RoutedEventArgs e) => HideModalAnimated(SettingsModal);

    private void SettingsModalBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => HideModalAnimated(SettingsModal);

    private async void SaveSettingsModal_Click(object sender, RoutedEventArgs e)
    {
        if (_isSavingSettings) return;
        _isSavingSettings = true;

        try
        {
            string newDeviceName = SettingDeviceNameBox.Text.Trim();
            if (string.IsNullOrEmpty(newDeviceName)) newDeviceName = Environment.MachineName;

            string newMdns = MdnsResponderService.SanitizeHostLabel(SettingMdnsHostBox.Text);
            if (!int.TryParse(SettingPortBox.Text.Trim(), out int newPort) || newPort < 1024 || newPort > 65535)
            {
                ShowToast("端口号请输入 1024 ～ 65535 之间的数字");
                return;
            }

            bool wantAutoStart = SettingAutoStartCheckBox.IsChecked == true;
            if (wantAutoStart != ShellIntegrationService.IsAutoStartEnabled())
            {
                var (_, autoMsg) = ShellIntegrationService.SetAutoStart(wantAutoStart);
                ShowToast(autoMsg);
            }

            bool needServerRestart =
                newPort != ActivePort ||
                (SettingEnableHttpsCheckBox.IsChecked == true) != _server.IsHttpsActive;

            bool mdnsChanged = !string.Equals(newMdns, _settings.MdnsHostName, StringComparison.OrdinalIgnoreCase);

            string newLang = (SettingLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? _settings.Language;
            bool langChanged = !string.Equals(
                LocalizationService.NormalizeLanguage(newLang),
                LocalizationService.NormalizeLanguage(_settings.Language),
                StringComparison.OrdinalIgnoreCase);

            _settings.Language = LocalizationService.NormalizeLanguage(newLang);
            _settings.DeviceName = newDeviceName;
            _settings.MdnsHostName = newMdns;
            _settings.Port = newPort;
            _settings.AutoConvertHeicToJpg = SettingHeicToJpgCheckBox.IsChecked == true;
            _settings.AutoOrganizeReceivedFiles = SettingAutoOrganizeCheckBox.IsChecked == true;
            _settings.AutoOpenReceivedFile = SettingAutoOpenCheckBox.IsChecked == true;
            _settings.RequireConfirmBeforeReceive = SettingRequireConfirmCheckBox.IsChecked == true;
            _settings.EnableHttps = SettingEnableHttpsCheckBox.IsChecked == true;
            _settingsService.Save(_settings);

            if (langChanged)
            {
                ApplyLanguage(_settings.Language, persist: false, showToast: false);
            }

            HideModalAnimated(SettingsModal);

            if (needServerRestart)
            {
                try
                {
                    ServerStatusText.Text = "正在重启服务...";
                    await _server.StopAsync();
                    int bound = await _server.StartAsync(_settings.Port);
                    _settings.Port = bound;
                    _settingsService.Save(_settings);
                    UpdateServerStatusBadge();
                    UpdateFirewallButtonState();
                }
                catch (Exception ex)
                {
                    ShowToast($"重启服务失败：{ex.Message}");
                    return;
                }
            }

            if (mdnsChanged || needServerRestart)
            {
                _mdns.Stop();
                StartOrUpdateMdns();
            }
            else
            {
                UpdateConnectionQrAndUrl();
            }

            _hub.BroadcastEventFireAndForget("shared_updated");
            ShowToast(needServerRestart
                ? (_server.IsHttpsActive ? $"已启用 HTTPS 加密服务（端口 {ActivePort}）" : $"已保存并重启服务（端口 {ActivePort}）")
                : "偏好设置已保存生效");
        }
        finally
        {
            _isSavingSettings = false;
        }
    }

    private void ClearResumeCache_Click(object sender, RoutedEventArgs e)
    {
        int removed = _hub.ClearPendingResumeCache();
        PendingCacheInfoText.Text = "当前未完成断点缓存：0 项";
        ShowToast(removed > 0 ? $"已清理 {removed} 项未完成断点缓存" : "当前没有未完成的断点缓存");
    }

    private void CopyCaCertUrl_Click(object sender, RoutedEventArgs e)
    {
        TrySetClipboard(BuildCaCertDownloadUrl());
        ShowToast("已复制本地根证书下载链接，在 iPhone Safari 打开即可安装");
    }

    private void LocateCaCert_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(_server.Certificates.RootCaCerPath))
            {
                var ips = _adapters.Select(a => a.IpAddress).ToList();
                var (cert, _) = _server.Certificates.EnsureServerCertificate(_settings.MdnsHostName, ips);
                cert.Dispose();
            }
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_server.Certificates.RootCaCerPath}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"导出根证书失败：{ex.Message}");
        }
    }

    // ---------- Connected Devices Manager Modal ----------

    private void OpenDevicesModal_Click(object sender, RoutedEventArgs e)
    {
        RefreshDevicesModalList();
        ShowModalAnimated(DevicesModal, DevicesModalScale, DevicesModalY);
    }

    private void CloseDevicesModal_Click(object sender, RoutedEventArgs e) => HideModalAnimated(DevicesModal);

    private void DevicesModalBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => HideModalAnimated(DevicesModal);

    private void RefreshDevicesModalList()
    {
        var clients = _hub.GetConnectedClients();
        DevicesEmptyText.Visibility = clients.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DevicesListControl.ItemsSource = clients.Select(c =>
        {
            bool trusted = _hub.IsDeviceTrusted(c.RemoteIp);
            return new DeviceRowVm
            {
                Id = c.Id,
                DeviceLabel = c.DeviceLabel,
                RemoteIp = c.RemoteIp,
                Subtitle = $"IP: {c.RemoteIp} · 连接于 {c.ConnectedAt:HH:mm:ss}",
                TrustedBadgeVisibility = trusted ? Visibility.Visible : Visibility.Collapsed,
                TrustToggleLabel = trusted ? LocalizationService.T("BtnUntrust") : LocalizationService.T("BtnTrust")
            };
        }).ToList();
    }

    private void ToggleTrustDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string ip && !string.IsNullOrWhiteSpace(ip))
        {
            if (_hub.IsDeviceTrusted(ip))
            {
                _hub.RevokeDeviceTrust(ip);
                ShowToast($"已取消对 {ip} 的免确认信任");
            }
            else
            {
                _hub.TrustDeviceIp(ip);
                ShowToast($"已将 {ip} 设为本次会话信任设备");
            }
            RefreshDevicesModalList();
        }
    }

    private async void KickDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string clientId)
        {
            bool ok = await _hub.DisconnectClientAsync(clientId, revokeTrust: true);
            if (ok)
            {
                ShowToast("已断开该设备连接");
                RefreshDevicesModalList();
            }
        }
    }

    // ---------- Receive Confirmation Approval Queue ----------

    private void EnqueueApprovalRequest(PendingTransferApproval pending)
    {
        if (pending.IsCompleted) return;

        // Auto-dismiss modal if the phone cancels or the 60s timeout expires
        _ = pending.CompletedTask.ContinueWith(_ =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_activeApproval, pending))
                {
                    ShowNextApprovalModal();
                }
            });
        }, TaskScheduler.Default);

        _approvalQueue.Enqueue(pending);
        if (_activeApproval == null)
        {
            ShowNextApprovalModal();
        }
        if (!IsVisible || WindowState == WindowState.Minimized)
        {
            RestoreFromTray();
        }
    }

    private void ShowNextApprovalModal()
    {
        PendingTransferApproval? next = null;
        while (_approvalQueue.Count > 0)
        {
            var candidate = _approvalQueue.Dequeue();
            if (!candidate.IsCompleted)
            {
                next = candidate;
                break;
            }
        }

        if (next == null)
        {
            _activeApproval = null;
            HideModalAnimated(ApprovalModal);
            return;
        }

        _activeApproval = next;
        ApprovalSourceText.Text = LocalizationService.T("ApprovalFromFmt", _activeApproval.Source, _activeApproval.RemoteIp);
        ApprovalFileNameText.Text = _activeApproval.FileName;
        ApprovalFileSizeText.Text = _activeApproval.TotalBytes > 0
            ? LocalizationService.T("ApprovalSizeFmt", SharedItem.FormatBytes(_activeApproval.TotalBytes))
            : LocalizationService.T("ApprovalSizeStream");
        ShowModalAnimated(ApprovalModal, ApprovalModalScale, ApprovalModalY);
        Activate();
    }

    private void ApprovalAllowOnce_Click(object sender, RoutedEventArgs e) => ResolveCurrentApproval(ApprovalDecision.AllowOnce);
    private void ApprovalTrust_Click(object sender, RoutedEventArgs e) => ResolveCurrentApproval(ApprovalDecision.TrustDevice);
    private void ApprovalDeny_Click(object sender, RoutedEventArgs e) => ResolveCurrentApproval(ApprovalDecision.Deny);

    private void ResolveCurrentApproval(ApprovalDecision decision)
    {
        var current = _activeApproval;
        _activeApproval = null;

        if (current != null)
        {
            _hub.ResolveApproval(current.Id, decision);
            if (decision == ApprovalDecision.TrustDevice)
            {
                ShowToast($"已信任 {current.RemoteIp}，本次会话后续文件自动放行");
            }
            else if (decision == ApprovalDecision.Deny)
            {
                ShowToast($"已拒绝接收：{current.FileName}");
            }
        }
        ShowNextApprovalModal();
    }

    private void ShowToast(string message)
    {
        NextAnimToken(ToastBanner);
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        ToastBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        ToastTranslateY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
        });
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToastAnimated()
    {
        if (ToastBanner.Visibility != Visibility.Visible) return;
        int token = NextAnimToken(ToastBanner);
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(180));
        fade.Completed += (_, _) =>
        {
            if (_animTokens.TryGetValue(ToastBanner, out int cur) && cur == token)
            {
                ToastBanner.Visibility = Visibility.Collapsed;
            }
        };
        ToastBanner.BeginAnimation(OpacityProperty, fade);
        ToastTranslateY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, TimeSpan.FromMilliseconds(180)));
    }

    // ---------- Window Chrome Controls ----------

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootChromeContainer.Padding = maximized ? new Thickness(7) : new Thickness(0);
        MaxRestoreIcon.Data = maximized
            ? Geometry.Parse("M 1,3 H 7 V 9 H 1 Z M 3,1 H 9 V 7")
            : Geometry.Parse("M 1,1 H 9 V 9 H 1 Z");
    }

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeWindow_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindow_Click(object sender, RoutedEventArgs e) => Close();

    private void ToggleTheme_Click(object sender, RoutedEventArgs e)
    {
        _settings.Theme = IsDarkTheme ? "light" : "dark";
        ApplyCurrentTheme(persist: true);
        ShowToast(IsDarkTheme ? LocalizationService.T("ToastThemeDark") : LocalizationService.T("ToastThemeLight"));
    }

    // ---------- Navigation Tabs ----------

    private void NavTab_Checked(object sender, RoutedEventArgs e)
    {
        if (PanelSend == null || PanelReceive == null || PanelLibrary == null || PanelText == null) return;
        int idx = GetSelectedTabIndex();
        UpdateNavIndicator(idx, animate: IsLoaded);

        PanelSend.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelReceive.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelLibrary.Visibility = idx == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelText.Visibility = idx == 3 ? Visibility.Visible : Visibility.Collapsed;

        if (IsLoaded)
        {
            if (idx == 0) AnimatePanelEntrance(PanelSend, PanelSendY);
            else if (idx == 1) AnimatePanelEntrance(PanelReceive, PanelReceiveY);
            else if (idx == 2) AnimatePanelEntrance(PanelLibrary, PanelLibraryY);
            else AnimatePanelEntrance(PanelText, PanelTextY);
        }
    }

    // ---------- Drag & Drop ----------

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            if (DropOverlay.Visibility != Visibility.Visible)
            {
                DropOverlay.Opacity = 0;
                DropOverlay.Visibility = Visibility.Visible;
                DropOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
                var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 };
                DropOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.90, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                DropOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.90, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
            e.Handled = true;
        }
    }

    private void Window_PreviewDragLeave(object sender, DragEventArgs e)
    {
        Point pos = e.GetPosition(this);
        if (pos.X <= 0 || pos.Y <= 0 || pos.X >= ActualWidth || pos.Y >= ActualHeight)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            AddPathsToShare(paths);
        }
    }

    private void AddPathsToShare(IEnumerable<string> paths, bool fromContextMenu = false)
    {
        var pathList = paths.ToList();
        _ = Task.Run(() =>
        {
            var added = _hub.AddSharedPaths(pathList);
            Dispatcher.BeginInvoke(() =>
            {
                if (added.Count > 0)
                {
                    NavSendRadio.IsChecked = true;
                    string prefix = fromContextMenu ? "右键菜单已分享" : "已分享";
                    ShowToast($"{prefix} {added.Count} 项，iPhone 端已实时可见");
                }
            });
        });
    }

    // ---------- Global Ctrl+V Screenshot / Clipboard Direct-Send ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Lightbox & Modal keyboard navigation
        if (LightboxModal.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { HideModalAnimated(LightboxModal); e.Handled = true; return; }
            if (e.Key == Key.Left) { NavigateLightbox(-1); e.Handled = true; return; }
            if (e.Key == Key.Right) { NavigateLightbox(1); e.Handled = true; return; }
        }
        else if (e.Key == Key.Escape)
        {
            if (DiagnosticsModal.Visibility == Visibility.Visible) { HideModalAnimated(DiagnosticsModal); e.Handled = true; return; }
            if (PeerRadarModal.Visibility == Visibility.Visible) { HideModalAnimated(PeerRadarModal); e.Handled = true; return; }
            if (SettingsModal.Visibility == Visibility.Visible) { HideModalAnimated(SettingsModal); e.Handled = true; return; }
            if (DevicesModal.Visibility == Visibility.Visible) { HideModalAnimated(DevicesModal); e.Handled = true; return; }
            if (ShortcutsModal.Visibility == Visibility.Visible) { HideModalAnimated(ShortcutsModal); e.Handled = true; return; }
        }

        if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        bool textBoxFocused = Keyboard.FocusedElement == WindowsTextInput;

        try
        {
            if (Clipboard.ContainsImage())
            {
                if (TryShareClipboardImage())
                {
                    e.Handled = true;
                }
                return;
            }

            if (!textBoxFocused && Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (files.Count > 0)
                {
                    AddPathsToShare(files);
                    e.Handled = true;
                }
            }
        }
        catch
        {
            // Ignore transient clipboard lock
        }
    }

    private void PasteScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (!TryShareClipboardImage())
        {
            ShowToast("剪贴板里当前没有图片，请先 Win+Shift+S 截图后再试");
        }
    }

    private bool TryShareClipboardImage()
    {
        try
        {
            if (!Clipboard.ContainsImage()) return false;
            BitmapSource? img = Clipboard.GetImage();
            if (img == null) return false;

            string clipDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AirBridge",
                "ClipboardImages");
            Directory.CreateDirectory(clipDir);

            // Keep cache tidy (max 40 recent clipboard PNGs)
            try
            {
                var oldFiles = new DirectoryInfo(clipDir)
                    .GetFiles("*.png")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Skip(40);
                foreach (var old in oldFiles) old.Delete();
            }
            catch { }

            string filePath = MimeTypeHelper.GetUniqueFilePath(clipDir, $"Windows截图_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(img));
            using (var fs = File.Create(filePath))
            {
                encoder.Save(fs);
            }

            var added = _hub.AddSharedPaths(new[] { filePath });
            if (added.Count > 0)
            {
                NavSendRadio.IsChecked = true;
                ShowToast($"已将剪贴板截图分享给 iPhone ({SharedItem.FormatBytes(added[0].SizeBytes)})");
                return true;
            }
        }
        catch (Exception ex)
        {
            ShowToast($"读取剪贴板图片失败：{ex.Message}");
        }
        return false;
    }

    private static bool TrySetClipboardImageFromFile(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            Clipboard.SetImage(bmp);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ---------- Sidebar & Modal Actions ----------

    private void AdapterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AdapterComboBox.SelectedItem is NetworkAdapterOption opt)
        {
            _currentIp = opt.IpAddress;
            StartOrUpdateMdns();
        }
    }

    private void MdnsOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _settings.PreferMdnsAddress = PreferMdnsCheckBox.IsChecked == true;
        _settingsService.Save(_settings);
        UpdateConnectionQrAndUrl();
        _hub.BroadcastEventFireAndForget("shared_updated");
        ShowToast(_settings.PreferMdnsAddress
            ? $"已优先使用固定域名 {MdnsFullHost}（换 IP 不失效）"
            : $"已切换为直连 IP 地址 {_currentIp}");
    }

    private void ContextMenuOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        bool wantInstall = ContextMenuCheckBox.IsChecked == true;
        var (ok, msg) = wantInstall
            ? ShellIntegrationService.InstallContextMenu()
            : ShellIntegrationService.UninstallContextMenu();
        ShowToast(msg);
        if (!ok)
        {
            _isInitializingUi = true;
            ContextMenuCheckBox.IsChecked = ShellIntegrationService.IsContextMenuInstalled();
            _isInitializingUi = false;
        }
    }

    private void ChunkModeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializingUi) return;
        if (ChunkModeComboBox.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _settings.ChunkMode = mode;
            _settingsService.Save(_settings);
            string label = mode switch
            {
                "turbo" => "极速大文件模式（32 MB 分片）",
                "stable" => "稳健模式（8 MB 分片）",
                _ => "智能自适应分片模式（4–32 MB）"
            };
            ShowToast($"已切换为 {label}");
        }
    }

    private void RefreshAdapters_Click(object sender, RoutedEventArgs e)
    {
        RefreshAdapters();
        StartOrUpdateMdns();
        ShowToast($"已刷新网卡并广播 {MdnsFullHost}，当前 IP：{_currentIp}");
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        TrySetClipboard(BuildBaseUrl());
        ShowToast(LocalizationService.T("ToastUrlCopied"));
    }

    private void CopyPin_Click(object sender, RoutedEventArgs e)
    {
        TrySetClipboard(_settings.Pin);
        AnimatePinCascade();
        ShowToast(LocalizationService.T("ToastPinCopied", _settings.Pin));
    }

    private void CopyPinCard_MouseUp(object sender, MouseButtonEventArgs e)
    {
        TrySetClipboard(_settings.Pin);
        AnimatePinCascade();
        ShowToast(LocalizationService.T("ToastPinCopied", _settings.Pin));
    }

    private void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(BuildQrUrl()) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"打开浏览器失败：{ex.Message}");
        }
    }

    private void RegeneratePin_Click(object sender, RoutedEventArgs e)
    {
        _settings.Pin = SettingsService.GeneratePin();
        _settingsService.Save(_settings);
        UpdatePinDisplay();
        AnimatePinCascade();
        UpdateConnectionQrAndUrl();
        ShowToast(LocalizationService.T("ToastPinRegenerated"));
    }

    private void SecurityOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _settings.RequirePin = RequirePinCheckBox.IsChecked == true;
        _settings.KeepFixedPin = FixedPinCheckBox.IsChecked == true;
        _settingsService.Save(_settings);
        UpdatePinDisplay();
        UpdateConnectionQrAndUrl();
    }

    private void AllowFirewall_Click(object sender, RoutedEventArgs e)
    {
        int port = _server.BoundPort > 0 ? _server.BoundPort : _settings.Port;
        (bool ok, string msg) = NetworkService.AddFirewallRuleElevated(port);
        ShowToast(msg);
        if (ok) SetFirewallVisualState(true);
    }

    private void OpenShortcutsModal_Click(object sender, RoutedEventArgs e)
    {
        UpdateConnectionQrAndUrl();
        ShowModalAnimated(ShortcutsModal, ShortcutsModalScale, ShortcutsModalY);
    }

    private void CloseShortcutsModal_Click(object sender, RoutedEventArgs e) => HideModalAnimated(ShortcutsModal);

    private void ShortcutsModalBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => HideModalAnimated(ShortcutsModal);

    private void StopModalBubble_MouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void CopyShortcutUrl_Click(object sender, RoutedEventArgs e)
    {
        TrySetClipboard(BuildShortcutUploadUrl());
        ShowToast("已复制 iOS 快捷指令文件直传地址");
    }

    private void CopyShortcutTextUrl_Click(object sender, RoutedEventArgs e)
    {
        TrySetClipboard(BuildShortcutTextUrl());
        ShowToast("已复制 iOS 快捷指令文字直传地址");
    }

    private void TrayOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _settings.MinimizeToTray = MinimizeToTrayCheckBox.IsChecked == true;
        _settingsService.Save(_settings);
    }

    // ---------- Send Tab Actions ----------

    private void PickFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要发送到 iPhone 的文件",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
        {
            AddPathsToShare(dialog.FileNames);
        }
    }

    private void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "选择要分享给 iPhone 的文件夹",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            AddPathsToShare(new[] { dialog.SelectedPath });
        }
    }

    private void ClearShared_Click(object sender, RoutedEventArgs e)
    {
        _hub.ClearSharedItems();
        ShowToast("已清空分享列表");
    }

    private void RemoveSharedItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            _hub.RemoveSharedItem(id);
        }
    }

    // ---------- Receive Tab Actions ----------

    private void ChangeSaveDir_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "选择手机发来文件的保存目录",
            UseDescriptionForTitle = true,
            SelectedPath = _settings.SaveDirectory
        };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            _settings.SaveDirectory = dialog.SelectedPath;
            SettingsService.EnsureDirectoryExists(_settings.SaveDirectory);
            _settingsService.Save(_settings);
            _hub.LoadPersistedIncompleteSessions();
            SaveDirText.Text = _settings.SaveDirectory;
            UpdateDiskSpaceDisplay();
            int pending = _hub.GetPendingResumeCount();
            ShowToast(pending > 0 ? $"已更新保存目录（发现 {pending} 项可续传缓存）" : "已更新保存目录");
        }
    }

    private void OpenSaveDir_Click(object sender, RoutedEventArgs e) => OpenSaveDirectory();

    private void OpenSaveDirectory()
    {
        SettingsService.EnsureDirectoryExists(_settings.SaveDirectory);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_settings.SaveDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowToast($"无法打开文件夹：{ex.Message}");
        }
    }

    private void ClearReceived_Click(object sender, RoutedEventArgs e)
    {
        _hub.ClearCompletedReceivedFiles();
        ShowToast("已清除接收记录（磁盘文件不受影响）");
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path && File.Exists(path))
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowToast($"打开文件失败：{ex.Message}");
            }
        }
    }

    private void LocateFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path && (File.Exists(path) || Directory.Exists(path)))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowToast($"定位文件失败：{ex.Message}");
            }
        }
    }

    // ---------- Connection Diagnostics Modal (Feature 5) ----------

    private void OpenDiagnosticsModal_Click(object sender, RoutedEventArgs e)
    {
        ShowModalAnimated(DiagnosticsModal, DiagnosticsModalScale, DiagnosticsModalY);
        _ = RunAndRenderDiagnosticsAsync();
    }

    private void CloseDiagnosticsModal_Click(object sender, RoutedEventArgs e) => HideModalAnimated(DiagnosticsModal);
    private void DiagnosticsModalBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => HideModalAnimated(DiagnosticsModal);
    private void RerunDiagnostics_Click(object sender, RoutedEventArgs e) => _ = RunAndRenderDiagnosticsAsync();

    private void FixFirewallFromDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        AllowFirewall_Click(sender, e);
        _ = RunAndRenderDiagnosticsAsync();
    }

    private async Task RunAndRenderDiagnosticsAsync()
    {
        DiagnosticsSummaryText.Text = "正在全面检测网卡、服务端口、防火墙、Wi-Fi 频段与存储健康度...";
        DiagnosticsListControl.ItemsSource = null;

        var items = await NetworkDiagnosticsService.RunDiagnosticsAsync(_hub, _server, _mdns, _currentIp);
        int warnCount = items.Count(i => i.Severity == DiagnosticSeverity.Warning);
        int errCount = items.Count(i => i.Severity == DiagnosticSeverity.Error);

        DiagnosticsSummaryText.Text = errCount > 0
            ? LocalizationService.T("DiagSummaryErr", errCount, warnCount)
            : (warnCount > 0 ? LocalizationService.T("DiagSummaryWarn", warnCount) : LocalizationService.T("DiagSummaryOk", items.Count));

        var okBg = (Brush)FindResource("GreenSoftBrush");
        var okFg = (Brush)FindResource("GreenBrush");
        var warnBg = (Brush)FindResource("OrangeSoftBrush");
        var warnFg = (Brush)FindResource("OrangeBrush");
        var errBg = (Brush)FindResource("DangerSoftBrush");
        var errFg = (Brush)FindResource("DangerBrush");

        DiagnosticsListControl.ItemsSource = items.Select(x => new DiagnosticRowVm
        {
            Title = x.Title,
            Detail = x.Detail,
            Suggestion = x.Suggestion,
            BadgeLabel = x.Severity switch
            {
                DiagnosticSeverity.Ok => LocalizationService.T("DiagBadgeOk"),
                DiagnosticSeverity.Warning => LocalizationService.T("DiagBadgeWarn"),
                _ => LocalizationService.T("DiagBadgeErr")
            },
            BadgeBgBrush = x.Severity switch
            {
                DiagnosticSeverity.Ok => okBg,
                DiagnosticSeverity.Warning => warnBg,
                _ => errBg
            },
            BadgeFgBrush = x.Severity switch
            {
                DiagnosticSeverity.Ok => okFg,
                DiagnosticSeverity.Warning => warnFg,
                _ => errFg
            },
            FixFirewallVisibility = x.CanFixFirewall ? Visibility.Visible : Visibility.Collapsed
        }).ToList();
    }

    // ---------- Windows Built-In Image Lightbox (Feature 5) ----------

    private void OpenSharedLightbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            OpenSharedLightboxForPath(path);
        }
    }

    private void SharedThumb_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            OpenSharedLightboxForPath(path);
        }
    }

    private void OpenSharedLightboxForPath(string path)
    {
        var gallery = _hub.GetSharedItems()
            .Where(i => !i.IsDirectory && ThumbnailHelper.IsSupportedImage(i.FullPath) && File.Exists(i.FullPath))
            .Select(i => (i.FullPath, i.Name, (string?)null))
            .ToList();
        OpenLightboxAt(gallery, path);
    }

    private void OpenReceivedLightbox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path)
        {
            OpenReceivedLightboxForPath(path);
        }
    }

    private void ReceivedThumb_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path)
        {
            OpenReceivedLightboxForPath(path);
        }
    }

    private void OpenReceivedLightboxForPath(string path)
    {
        var gallery = _hub.GetReceivedFiles()
            .Where(r => r.Status == TransferStatus.Completed && ThumbnailHelper.IsSupportedImage(r.SavedPath) && File.Exists(r.SavedPath))
            .Select(r => (r.SavedPath, r.FileName, r.Sha256Hex))
            .ToList();
        OpenLightboxAt(gallery, path);
    }

    private void OpenLightboxAt(List<(string Path, string Name, string? Sha256)> gallery, string selectedPath)
    {
        if (gallery.Count == 0) return;
        _lightboxItems = gallery;
        _lightboxIndex = gallery.FindIndex(g => string.Equals(g.Path, selectedPath, StringComparison.OrdinalIgnoreCase));
        if (_lightboxIndex < 0) _lightboxIndex = 0;

        ShowModalAnimated(LightboxModal, LightboxModalScale, LightboxModalY);
        LoadCurrentLightboxImage();
    }

    private void NavigateLightbox(int delta)
    {
        if (_lightboxItems.Count <= 1) return;
        _lightboxIndex = (_lightboxIndex + delta + _lightboxItems.Count) % _lightboxItems.Count;
        LoadCurrentLightboxImage();
    }

    private void LoadCurrentLightboxImage()
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _lightboxItems.Count) return;
        var current = _lightboxItems[_lightboxIndex];
        LightboxTitleText.Text = current.Name;
        LightboxCounterText.Text = $"{_lightboxIndex + 1} / {_lightboxItems.Count}";
        LightboxMetaText.Text = "正在加载高清原图...";

        string capturedPath = current.Path;
        string? capturedHash = current.Sha256;
        int capturedIdx = _lightboxIndex;

        _ = Task.Run(() =>
        {
            try
            {
                var fi = new FileInfo(capturedPath);
                using var fs = new FileStream(capturedPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.DecodePixelWidth = 1920;
                bmp.StreamSource = fs;
                bmp.EndInit();
                bmp.Freeze();

                string hashPart = !string.IsNullOrEmpty(capturedHash) ? $" · SHA-256: {capturedHash[..12]}…" : string.Empty;
                string meta = $"{bmp.PixelWidth}×{bmp.PixelHeight} · {SharedItem.FormatBytes(fi.Length)}{hashPart}";
                Dispatcher.BeginInvoke(() =>
                {
                    if (_lightboxIndex == capturedIdx && LightboxModal.Visibility == Visibility.Visible)
                    {
                        LightboxImage.Source = bmp;
                        LightboxMetaText.Text = meta;
                    }
                });
            }
            catch (Exception ex)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    if (_lightboxIndex == capturedIdx)
                    {
                        LightboxMetaText.Text = $"无法解码预览：{ex.Message}";
                    }
                });
            }
        });
    }

    private void CloseLightboxModal_Click(object sender, RoutedEventArgs e) => HideModalAnimated(LightboxModal);
    private void LightboxModalBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => HideModalAnimated(LightboxModal);
    private void LightboxPrev_Click(object sender, RoutedEventArgs e) => NavigateLightbox(-1);
    private void LightboxNext_Click(object sender, RoutedEventArgs e) => NavigateLightbox(1);

    private void LightboxCopyImage_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _lightboxItems.Count) return;
        string path = _lightboxItems[_lightboxIndex].Path;
        _clipboardMonitor.MarkSelfWriteImage();
        if (TrySetClipboardImageFromFile(path))
        {
            ShowToast("已将图片复制到 Windows 剪贴板");
        }
    }

    private void LightboxLocate_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _lightboxItems.Count) return;
        string path = _lightboxItems[_lightboxIndex].Path;
        if (File.Exists(path))
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); } catch { }
        }
    }

    private void LightboxOpenSystem_Click(object sender, RoutedEventArgs e)
    {
        if (_lightboxIndex < 0 || _lightboxIndex >= _lightboxItems.Count) return;
        string path = _lightboxItems[_lightboxIndex].Path;
        if (File.Exists(path))
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
        }
    }

    // ---------- Multi-PC LAN Radar Modal (Feature 6) ----------

    private void OpenPeerRadarModal_Click(object sender, RoutedEventArgs e)
    {
        _mdns.TriggerPeerDiscoveryScan();
        RefreshPeerRadarState();
        ShowModalAnimated(PeerRadarModal, PeerRadarModalScale, PeerRadarModalY);
    }

    private void ClosePeerRadarModal_Click(object sender, RoutedEventArgs e) => HideModalAnimated(PeerRadarModal);
    private void PeerRadarModalBackdrop_MouseDown(object sender, MouseButtonEventArgs e) => HideModalAnimated(PeerRadarModal);

    private void ScanPeers_Click(object sender, RoutedEventArgs e)
    {
        _mdns.TriggerPeerDiscoveryScan();
        RefreshPeerRadarState();
        ShowToast("已向局域网发送多电脑雷达发现广播");
    }

    private void RefreshPeerRadarState()
    {
        var peers = _mdns.GetDiscoveredPeers();
        if (PeerRadarLabel != null)
        {
            PeerRadarLabel.Text = peers.Count > 0
                ? LocalizationService.T("BtnRadarCount", peers.Count)
                : LocalizationService.T("BtnRadar");
        }
        if (PeerEmptyText == null || PeerListControl == null) return;

        PeerEmptyText.Visibility = peers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        PeerListControl.ItemsSource = peers.Select(p => new PeerRowVm
        {
            InstanceId = p.InstanceId,
            DeviceName = p.DeviceName,
            BaseUrl = p.BaseUrl,
            Subtitle = $"{p.BaseUrl} · {(p.Scheme == "https" ? "HTTPS 加密" : "局域网直连")}"
        }).ToList();
    }

    private void SendFileToPeer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string baseUrl)
        {
            _ = PickAndSendFilesToPeerAsync(baseUrl);
        }
    }

    private void SendTextToPeer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string baseUrl)
        {
            _ = SendClipboardTextToPeerAsync(baseUrl);
        }
    }

    private void SendFileToManualPeer_Click(object sender, RoutedEventArgs e)
    {
        string url = NormalizeManualPeerUrl(ManualPeerUrlBox.Text);
        if (string.IsNullOrEmpty(url)) { ShowToast("请输入有效的对方地址（如 http://192.168.1.50:9527）"); return; }
        _ = PickAndSendFilesToPeerAsync(url);
    }

    private void SendTextToManualPeer_Click(object sender, RoutedEventArgs e)
    {
        string url = NormalizeManualPeerUrl(ManualPeerUrlBox.Text);
        if (string.IsNullOrEmpty(url)) { ShowToast("请输入有效的对方地址（如 http://192.168.1.50:9527）"); return; }
        _ = SendClipboardTextToPeerAsync(url);
    }

    private static string NormalizeManualPeerUrl(string raw)
    {
        string trimmed = (raw ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed) || trimmed.Equals("http://", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("https://", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }
        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = "http://" + trimmed;
        }
        return Uri.TryCreate(trimmed, UriKind.Absolute, out _) ? trimmed : string.Empty;
    }

    private async Task PickAndSendFilesToPeerAsync(string targetBaseUrl)
    {
        if (_isPeerTransferring) { ShowToast("当前已有正在进行的电脑间传输，请稍候"); return; }

        var dialog = new OpenFileDialog
        {
            Title = $"选择要发送到 {targetBaseUrl} 的文件",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) != true || dialog.FileNames.Length == 0) return;

        string pin = PeerPinBox.Text.Trim();
        _isPeerTransferring = true;
        PeerTransferBar.Visibility = Visibility.Visible;
        PeerTransferProgress.Value = 0;

        try
        {
            int sentOk = 0;
            for (int i = 0; i < dialog.FileNames.Length; i++)
            {
                string file = dialog.FileNames[i];
                string fileName = Path.GetFileName(file);
                PeerTransferStatusText.Text = $"正在发送 ({i + 1}/{dialog.FileNames.Length})：{fileName} ...";
                PeerTransferProgress.Value = 0;

                var (ok, msg, _) = await PeerTransferClient.SendFileToPeerAsync(
                    targetBaseUrl,
                    pin,
                    file,
                    _settings.DeviceName,
                    (pct, bps) => Dispatcher.BeginInvoke(() =>
                    {
                        PeerTransferProgress.Value = pct;
                        PeerTransferStatusText.Text = $"({i + 1}/{dialog.FileNames.Length}) {fileName} · {pct:0}% · {SharedItem.FormatBytes((long)bps)}/s";
                    }));

                if (!ok)
                {
                    PeerTransferStatusText.Text = msg;
                    ShowToast(msg);
                    return;
                }
                sentOk++;
            }

            PeerTransferStatusText.Text = $"全部 {sentOk} 个文件已送达目标电脑（SHA-256 校验通过）";
            ShowToast($"已极速发送 {sentOk} 个文件到目标电脑（SHA-256 ✓）");
        }
        finally
        {
            _isPeerTransferring = false;
        }
    }

    private async Task SendClipboardTextToPeerAsync(string targetBaseUrl)
    {
        string text = string.Empty;
        try
        {
            if (Clipboard.ContainsText()) text = Clipboard.GetText().Trim();
        }
        catch { }

        if (string.IsNullOrEmpty(text)) text = WindowsTextInput.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            ShowToast("剪贴板和输入框均无文字内容");
            return;
        }

        string pin = PeerPinBox.Text.Trim();
        var (ok, msg) = await PeerTransferClient.SendTextToPeerAsync(targetBaseUrl, pin, text, _settings.DeviceName);
        ShowToast(msg);
    }

    // ---------- Shared Library Tab Actions ----------

    private void AddLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "选择要授权给 iPhone 反向浏览的只读资料库文件夹",
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            var added = _hub.AddLibraryRoot(dialog.SelectedPath);
            if (added != null)
            {
                _settingsService.Save(_settings);
                RefreshLibraryList();
                ShowToast($"已授权资料库目录「{added.Name}」，iPhone 端已可浏览");
            }
            else
            {
                ShowToast("无法授权该目录，请确认文件夹有效");
            }
        }
    }

    private void OpenLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string path && Directory.Exists(path))
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowToast($"无法打开目录：{ex.Message}");
            }
        }
    }

    private void RemoveLibraryFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string rootId)
        {
            if (_hub.RemoveLibraryRoot(rootId))
            {
                _settingsService.Save(_settings);
                RefreshLibraryList();
                ShowToast("已移除该资料库目录授权");
            }
        }
    }

    // ---------- Live Windows Clipboard Guard (Feature 2) ----------

    private void AttachClipboardMonitorIfReady()
    {
        try
        {
            var helper = new WindowInteropHelper(this);
            if (helper.Handle == IntPtr.Zero)
            {
                helper.EnsureHandle();
            }
            _clipboardMonitor.AttachToWindow(this);
            _clipboardMonitor.IsEnabled = _settings.AutoSyncClipboardToPhone;
            if (_clipboardMonitor.IsEnabled)
            {
                _clipboardMonitor.SeedCurrentClipboardState();
            }
        }
        catch
        {
            // Non-fatal if OS rejects clipboard listener
        }
    }

    private void AutoSyncClipboardOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        bool enabled = AutoSyncClipboardCheckBox.IsChecked == true;
        _settings.AutoSyncClipboardToPhone = enabled;
        _settingsService.Save(_settings);
        ClipboardLiveBadge.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

        AttachClipboardMonitorIfReady();
        _clipboardMonitor.IsEnabled = enabled;
        if (enabled)
        {
            _clipboardMonitor.SeedCurrentClipboardState();
            ShowToast("已开启双向实时剪贴板守护：Ctrl+C 复制文字/截图将自动同步到 iPhone");
        }
        else
        {
            ShowToast("已暂停实时剪贴板自动同步");
        }
        _hub.BroadcastEventFireAndForget("text_updated");
    }

    private void OnLiveClipboardTextCaptured(string text)
    {
        _hub.AddTextMessage(text, "Windows");
        if (IsVisible)
        {
            ShowToast("本机剪贴板文字已自动同步到 iPhone");
        }
    }

    private void OnLiveClipboardImageCaptured(BitmapSource frozenBitmap)
    {
        _ = Task.Run(() =>
        {
            try
            {
                string clipDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "AirBridge",
                    "ClipboardImages");
                Directory.CreateDirectory(clipDir);

                try
                {
                    var oldFiles = new DirectoryInfo(clipDir)
                        .GetFiles("*.png")
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Skip(40);
                    foreach (var old in oldFiles) old.Delete();
                }
                catch { }

                string filePath = MimeTypeHelper.GetUniqueFilePath(clipDir, $"剪贴板截图_{DateTime.Now:yyyyMMdd_HHmmss}.png");
                using (var ms = new MemoryStream())
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(frozenBitmap));
                    encoder.Save(ms);
                    if (ms.Length == 0 || ms.Length > 15 * 1024 * 1024) return;
                    File.WriteAllBytes(filePath, ms.ToArray());
                }

                var added = _hub.AddSharedPaths(new[] { filePath });
                if (added.Count > 0)
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (IsVisible)
                        {
                            ShowToast($"剪贴板截图已自动同步到 iPhone ({SharedItem.FormatBytes(added[0].SizeBytes)})");
                        }
                    });
                }
            }
            catch
            {
                // Non-fatal clipboard image encode error
            }
        });
    }

    // ---------- Text / Clipboard Tab Actions ----------

    private void WindowsTextInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SendCurrentInputText();
            e.Handled = true;
        }
    }

    private void SendText_Click(object sender, RoutedEventArgs e) => SendCurrentInputText();

    private void SendCurrentInputText()
    {
        string text = WindowsTextInput.Text.Trim();
        if (string.IsNullOrEmpty(text))
        {
            ShowToast("请先输入要发送的文字");
            return;
        }
        _hub.AddTextMessage(text, "Windows");
        WindowsTextInput.Clear();
        ShowToast("已发送文字到手机");
    }

    private void SendClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsImage())
            {
                if (TryShareClipboardImage()) return;
            }
            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText().Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    _hub.AddTextMessage(text, "Windows");
                    ShowToast("已将 Windows 剪贴板文字发送到手机");
                    return;
                }
            }
            if (Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList().Cast<string>().ToList();
                if (files.Count > 0)
                {
                    AddPathsToShare(files);
                    return;
                }
            }
            ShowToast("剪贴板里当前没有截图、文字或文件");
        }
        catch (Exception ex)
        {
            ShowToast($"读取剪贴板失败：{ex.Message}");
        }
    }

    private void AutoCopyOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializingUi) return;
        _settings.AutoCopyIncomingText = AutoCopyTextCheckBox.IsChecked == true;
        _settingsService.Save(_settings);
    }

    private void CopyTextMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string text)
        {
            TrySetClipboard(text);
            ShowToast("已复制到 Windows 剪贴板");
        }
    }

    private void DeleteTextMessage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            _hub.RemoveTextMessage(id);
        }
    }

    // ---------- Window Lifecycle / System Tray ----------

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_forceExit && _settings.MinimizeToTray && _trayIcon != null)
        {
            e.Cancel = true;
            Hide();
            _trayIcon.ShowBalloonTip(
                2000,
                "AirBridge 已在后台运行",
                "iPhone 扫码与快捷指令仍可随时传输，双击托盘图标可重新打开窗口。",
                WinForms.ToolTipIcon.Info);
            return;
        }

        ShutdownServices();
        Application.Current.Shutdown();
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApplication()
    {
        _forceExit = true;
        ShutdownServices();
        Close();
        Application.Current.Shutdown();
    }

    private void ShutdownServices()
    {
        _telemetryTimer.Stop();
        _clipboardMonitor.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        try
        {
            _mdns.Dispose();
            _server.StopAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Ignore shutdown issues
        }
        _hub.Dispose();
    }

    private void TrySetClipboard(string text)
    {
        try
        {
            _clipboardMonitor.MarkSelfWriteText(text);
            Clipboard.SetText(text);
        }
        catch
        {
            // Clipboard may briefly be locked
        }
    }

    private static (string Label, Brush Bg, Brush Fg) GetTypeBadgeVisual(string name, bool isDir)
    {
        if (isDir)
        {
            return ("DIR", MakeBrush("#24F59E0B"), MakeBrush("#F59E0B"));
        }

        string ext = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        if (string.IsNullOrEmpty(ext)) ext = "FILE";
        if (ext.Length > 4) ext = ext[..4];

        return ext switch
        {
            "JPG" or "JPEG" or "PNG" or "WEBP" or "GIF" or "HEIC" or "HEIF" or "BMP" or "DNG"
                => (ext == "JPEG" ? "JPG" : ext, MakeBrush("#240A84FF"), MakeBrush("#389BFF")),
            "MP4" or "MOV" or "M4V" or "MKV" or "AVI" or "WEBM"
                => (ext, MakeBrush("#24A855F7"), MakeBrush("#C084FC")),
            "MP3" or "M4A" or "WAV" or "FLAC" or "AAC" or "OGG"
                => (ext, MakeBrush("#2414B8A6"), MakeBrush("#2DD4BF")),
            "PDF"
                => ("PDF", MakeBrush("#24EF4444"), MakeBrush("#F87171")),
            "ZIP" or "RAR" or "7Z" or "TAR" or "GZ"
                => (ext, MakeBrush("#24F97316"), MakeBrush("#FB923C")),
            _ => (ext, MakeBrush("#246366F1"), MakeBrush("#818CF8"))
        };
    }

    private static SolidColorBrush MakeBrush(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private sealed class SharedRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string FullPath { get; init; } = string.Empty;
        public BitmapSource? Thumbnail { get; init; }
        public Visibility ThumbnailVisibility { get; init; }
        public Visibility VectorBadgeVisibility { get; init; }
        public Visibility PreviewButtonVisibility { get; init; } = Visibility.Collapsed;
        public string TypeShortLabel { get; init; } = "FILE";
        public Brush BadgeBgBrush { get; init; } = Brushes.SteelBlue;
        public Brush BadgeFgBrush { get; init; } = Brushes.White;
        public string Subtitle { get; init; } = string.Empty;
    }

    private sealed class ReceivedRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public string SavedPath { get; init; } = string.Empty;
        public BitmapSource? Thumbnail { get; init; }
        public Visibility ThumbnailVisibility { get; init; }
        public Visibility VectorBadgeVisibility { get; init; }
        public Visibility PreviewButtonVisibility { get; init; } = Visibility.Collapsed;
        public string TypeShortLabel { get; init; } = "FILE";
        public Brush BadgeBgBrush { get; init; } = Brushes.SteelBlue;
        public Brush BadgeFgBrush { get; init; } = Brushes.White;
        public string StatusSubtitle { get; init; } = string.Empty;
        public double ProgressPercent { get; init; }
        public string SpeedText { get; init; } = string.Empty;
        public Visibility SpeedBadgeVisibility { get; init; }
        public Visibility ProgressVisibility { get; init; }
        public Visibility CompletedActionsVisibility { get; init; }
        public string Sha256Hex { get; init; } = string.Empty;
        public string HashBadgeText { get; init; } = string.Empty;
        public Visibility HashBadgeVisibility { get; init; } = Visibility.Collapsed;
    }

    private sealed class TextRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string Content { get; init; } = string.Empty;
        public string Header { get; init; } = string.Empty;
        public Brush CardBgBrush { get; init; } = Brushes.Transparent;
    }

    private sealed class DeviceRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string DeviceLabel { get; init; } = string.Empty;
        public string RemoteIp { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
        public Visibility TrustedBadgeVisibility { get; init; }
        public string TrustToggleLabel { get; init; } = "设为信任";
    }

    private sealed class LibraryRootRowVm
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string FullPath { get; init; } = string.Empty;
        public string StatusLabel { get; init; } = string.Empty;
        public Brush StatusBgBrush { get; init; } = Brushes.Transparent;
        public Brush StatusFgBrush { get; init; } = Brushes.White;
    }

    private sealed class DiagnosticRowVm
    {
        public string Title { get; init; } = string.Empty;
        public string Detail { get; init; } = string.Empty;
        public string Suggestion { get; init; } = string.Empty;
        public string BadgeLabel { get; init; } = string.Empty;
        public Brush BadgeBgBrush { get; init; } = Brushes.Transparent;
        public Brush BadgeFgBrush { get; init; } = Brushes.White;
        public Visibility FixFirewallVisibility { get; init; } = Visibility.Collapsed;
    }

    private sealed class PeerRowVm
    {
        public string InstanceId { get; init; } = string.Empty;
        public string DeviceName { get; init; } = string.Empty;
        public string BaseUrl { get; init; } = string.Empty;
        public string Subtitle { get; init; } = string.Empty;
    }
}
