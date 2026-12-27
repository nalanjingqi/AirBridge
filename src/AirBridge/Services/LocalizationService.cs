using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace AirBridge.Services;

/// <summary>
/// Unified zero-dependency live localization engine supporting Simplified Chinese (zh),
/// English (en), and Japanese (ja). Injects a live WPF ResourceDictionary so every
/// {DynamicResource L.*} binding updates instantaneously without restarting the app.
/// </summary>
public static class LocalizationService
{
    public const string LangZh = "zh";
    public const string LangEn = "en";
    public const string LangJa = "ja";

    private const string MarkerKey = "__AirBridgeLangMarker";
    private static string _currentLang = LangZh;

    public static string CurrentLanguage => _currentLang;

    public static event Action<string>? LanguageChanged;

    public static string NormalizeLanguage(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return LangZh;
        string s = raw.Trim().ToLowerInvariant();
        if (s.StartsWith("en", StringComparison.Ordinal)) return LangEn;
        if (s.StartsWith("ja", StringComparison.Ordinal) || s.StartsWith("jp", StringComparison.Ordinal)) return LangJa;
        return LangZh;
    }

    public static string GetNextLanguage(string current) => NormalizeLanguage(current) switch
    {
        LangZh => LangEn,
        LangEn => LangJa,
        _ => LangZh
    };

    public static string GetShortDisplayLabel(string lang) => NormalizeLanguage(lang) switch
    {
        LangEn => "EN",
        LangJa => "日本語",
        _ => "中文"
    };

    public static string GetFullDisplayName(string lang) => NormalizeLanguage(lang) switch
    {
        LangEn => "English",
        LangJa => "日本語",
        _ => "简体中文"
    };

    public static IReadOnlyDictionary<string, string> GetDictionary(string lang) => NormalizeLanguage(lang) switch
    {
        LangEn => En,
        LangJa => Ja,
        _ => Zh
    };

    public static string T(string key, params object[] args)
    {
        var dict = GetDictionary(_currentLang);
        if (!dict.TryGetValue(key, out string? value) && !Zh.TryGetValue(key, out value))
        {
            value = key;
        }
        return args.Length > 0 ? string.Format(value, args) : value;
    }

    public static void ApplyLanguage(string langCode, bool notify = true)
    {
        string normalized = NormalizeLanguage(langCode);
        _currentLang = normalized;

        if (Application.Current?.Resources?.MergedDictionaries is { } dicts)
        {
            var newDict = new ResourceDictionary { [MarkerKey] = normalized };
            foreach (var kv in GetDictionary(normalized))
            {
                newDict["L." + kv.Key] = kv.Value;
            }

            int existingIdx = -1;
            for (int i = 0; i < dicts.Count; i++)
            {
                if (dicts[i].Contains(MarkerKey))
                {
                    existingIdx = i;
                    break;
                }
            }

            if (existingIdx >= 0) dicts[existingIdx] = newDict;
            else dicts.Add(newDict);
        }

        if (notify)
        {
            LanguageChanged?.Invoke(normalized);
        }
    }

    public static IReadOnlyList<string> AllKeys => Zh.Keys.ToList();

    private static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
    {
        // Window & Title Bar
        ["WindowTitle"] = "AirBridge · iOS 与 Windows 局域网极速互传",
        ["StatusStarting"] = "正在启动...",
        ["StatusStartFailed"] = "服务启动失败",
        ["StatusRestarting"] = "正在重启服务...",
        ["StatusRunning"] = "{0}端口 {1} 运行中",
        ["StatusHttpsTag"] = "HTTPS 加密 · ",
        ["WaitingIphone"] = "等待 iPhone 扫码",
        ["ConnectedSingle"] = "已连接 · {0}",
        ["ConnectedMulti"] = "已连接 {0} 台设备",
        ["BtnRadar"] = "雷达",
        ["BtnRadarCount"] = "雷达 · {0}",
        ["BtnDiagnostics"] = "体检",
        ["BtnShortcuts"] = "快捷指令",
        ["TipDevices"] = "查看已连接设备与管理信任状态",
        ["TipRadar"] = "局域网多电脑雷达发现与点对点互传",
        ["TipDiagnostics"] = "一键连接体检诊断（网卡、防火墙、Wi-Fi 频段、mDNS、磁盘）",
        ["TipShortcuts"] = "查看 iOS 快捷指令一键分享配置",
        ["TipSettings"] = "偏好设置（端口、语言、开机自启、HEIC、HTTPS、确认接收）",
        ["TipLanguage"] = "切换界面语言（简体中文 / English / 日本語）",
        ["TipTheme"] = "切换深色 / 浅色外观",
        ["TipMinimize"] = "最小化",
        ["TipMaximize"] = "最大化 / 还原",
        ["TipClose"] = "关闭",

        // Sidebar
        ["QrHint"] = "用 iPhone 相机扫码，免装 App 极速直连",
        ["TipCopyUrl"] = "复制访问网址",
        ["TipOpenBrowser"] = "在本机浏览器中预览网页",
        ["PinCardTitle"] = "连接安全码 · 点击数字可复制",
        ["TipCopyPin"] = "点击立即复制 6 位连接安全码",
        ["BtnCopy"] = "复制",
        ["BtnRefresh"] = "刷新",
        ["AdapterLabel"] = "局域网网卡（Wi-Fi / 热点）",
        ["BtnRefreshAdapters"] = "刷新网卡",
        ["ChunkModeLabel"] = "大文件传输分片模式（无单文件上限）",
        ["ChunkModeAuto"] = "智能自适应 (4–16 MB · 3路并发)",
        ["ChunkModeTurbo"] = "极速大文件 (32 MB 分片 · 10GB+)",
        ["ChunkModeStable"] = "稳健模式 (8 MB 分片 · 弱网优先)",
        ["ToggleMdns"] = "固定域名 airbridge.local",
        ["ToggleContextMenu"] = "集成右键「发送到 iPhone」",
        ["ToggleRequirePin"] = "开启连接码安全保护",
        ["ToggleFixedPin"] = "固定连接码（快捷指令免改）",
        ["ToggleTray"] = "关闭窗口时驻留系统托盘",
        ["FirewallAllowed"] = "Windows 防火墙已放行 ✓",
        ["FirewallAllowBtn"] = "一键放行 Windows 防火墙",
        ["SecondaryIp"] = "局域网 IP: {0}",
        ["SecondaryMdns"] = "固定域名: {0}",
        ["SecondaryMdnsOff"] = "mDNS 未启用（直接使用 IP 连接）",

        // Nav Tabs
        ["SidebarTools"] = "工具",
        ["QrScanShort"] = "iPhone 扫码直连",
        ["SettingsSecQuick"] = "连接与系统选项",
        ["NavSend"] = "发给手机",
        ["NavReceive"] = "手机发来",
        ["NavReceiving"] = "接收中",
        ["NavLibrary"] = "资料库",
        ["NavClipboard"] = "剪贴板",

        // Panel 1: Send
        ["HeroSendTitle"] = "拖入文件、右键菜单或 Ctrl+V 贴截图秒发 iPhone",
        ["HeroSendSub"] = "零拷贝直传 · 支持文件夹浏览/打包 · Win+Shift+S 截屏后按 Ctrl+V 即发",
        ["BtnPickFiles"] = "选择文件",
        ["BtnPickFolder"] = "文件夹",
        ["BtnPasteShot"] = "贴截图",
        ["BtnClear"] = "清空",
        ["SendEmptyTitle"] = "还没有待发送的文件",
        ["SendEmptySub"] = "把文件或文件夹直接拖进窗口，或右键菜单「发送到 iPhone」，手机秒级同步",
        ["BtnLightbox"] = "大图",
        ["BtnLocate"] = "定位",
        ["BtnRemove"] = "移除",
        ["SharedItemSub"] = "{0} · {1} · 已下载 {2} 次",

        // Panel 2: Receive
        ["SaveDirLabel"] = "接收文件保存路径（历史自动持久化）",
        ["BtnChangeDir"] = "更改目录",
        ["BtnOpenFolder"] = "打开文件夹",
        ["BtnClearRecords"] = "清除记录",
        ["ReceivedSearchHint"] = "搜索文件名、来源设备或 SHA-256 哈希...",
        ["CatAll"] = "全部类型",
        ["CatPhoto"] = "照片",
        ["CatVideo"] = "视频",
        ["CatAudio"] = "音频",
        ["CatDoc"] = "文档",
        ["CatArchive"] = "压缩包",
        ["CatOther"] = "其他",
        ["ReceiveEmptyTitle"] = "等待接收手机发来的文件",
        ["ReceiveEmptyFiltered"] = "没有匹配当前筛选条件的文件",
        ["ReceiveEmptySub"] = "无单文件大小上限，支持 3 路并发直写、SHA-256 完整性校验与跨重启历史保存",
        ["BtnOpen"] = "打开",
        ["TipCopySha"] = "点击复制完整 SHA-256 校验值",
        ["TipViewFullImage"] = "点击查看大图",
        ["TipCloseEsc"] = "关闭 (Esc)",
        ["TipClearSearch"] = "清空搜索",
        ["KbdDropHint"] = "拖入文件 / 文件夹",
        ["KbdShotHint"] = "Ctrl+V 贴截图",
        ["DiskNoLimit"] = "无单文件大小限制",
        ["DiskFat32"] = "可用 {0} · FAT32 (单文件上限 4GB)",
        ["DiskLow"] = "可用 {0} · 空间偏低",
        ["DiskOk"] = "可用 {0} · {1} · 无上限",

        // Panel 3: Library
        ["LibraryTitle"] = "随身影音 / 资料库（iPhone 反向浏览）",
        ["LibrarySub"] = "只读授权指定文件夹 · 手机可直接搜索、在线串流播视频、预览 PDF 与打包下载",
        ["BtnAddLibrary"] = "+ 授权共享目录",
        ["LibraryEmptyTitle"] = "暂未授权任何随身资料库目录",
        ["LibraryEmptySub"] = "点击右上角「+ 授权共享目录」添加电影、文档或相册文件夹，仅限已授权目录只读访问",
        ["LibraryStatusOk"] = "只读共享中",
        ["LibraryStatusMissing"] = "目录不可访问",
        ["BtnRevokeLibrary"] = "移除授权",

        // Panel 4: Clipboard
        ["LiveSyncToggle"] = "实时监听本机剪贴板（Ctrl+C 文字/截图自动同步到 iPhone）",
        ["LiveSyncBadge"] = "守护中 · 屏蔽密码器",
        ["TextInputHint"] = "输入链接、验证码或笔记（Ctrl+Enter 快速发送，Ctrl+V 可直接贴截图）...",
        ["AutoCopyToggle"] = "收到手机文字/截图时自动写入 Windows 剪贴板",
        ["BtnSendClipboard"] = "发送剪贴板 (文/图/文件)",
        ["BtnSendText"] = "发送到手机",
        ["TextSearchHint"] = "搜索历史文字、网址或验证码...",
        ["TextEmptyTitle"] = "暂无文字 / 剪贴板同步记录",
        ["TextEmptySub"] = "支持链接、验证码、笔记和截图在 Windows 与 iPhone 之间双向秒级同步",
        ["BtnDelete"] = "删除",
        ["TextFromWindows"] = "Windows 本机发出 · {0}",
        ["TextFromRemote"] = "来自 {0} · {1}",

        // Sparkline Footer
        ["PeakSpeedFmt"] = "峰值 {0:0.0} MB/s",
        ["SessionTotalFmt"] = "本次累计 {0}{1}",
        ["BandSlowHint"] = " · 速率偏低，建议确认连接 5GHz Wi-Fi",
        ["BandNormalHint"] = " · 实时局域网吞吐",

        // Modals: Shortcuts
        ["ShortcutsModalTitle"] = "iOS 快捷指令配置（类 AirDrop 一键发送）",
        ["ShortcutsModalSub"] = "配置一次即可在 iPhone 相册 / 文件共享菜单中一键传回本机",
        ["ShortcutsFileLabel"] = "文件直传地址（POST 表单，字段名 file）",
        ["ShortcutsTextLabel"] = "文字 / 剪贴板直传地址（POST 文本）",
        ["ShortcutsSteps"] = "1. 打开 iPhone 自带「快捷指令」App，点右上角 + 新建「传到 Windows」\n2. 点底部 ⓘ 图标，开启「在共享表单中显示」\n3. 添加操作「获取 URL 内容」→ URL 填上方文件地址，方法选 POST，请求体选表单，添加文件字段（键名 file，值选快捷指令输入）\n4. 以后在相册或文件里点分享，即可一键无损飞传到电脑！",
        ["BtnGotIt"] = "知道了",

        // Modals: Settings
        ["SettingsTitle"] = "偏好设置与高级安全",
        ["SettingsSub"] = "自定义语言/设备名/端口、开机自启、相册智能处理与局域网 HTTPS 加密",
        ["SettingsSecNetwork"] = "语言、网络与设备身份",
        ["SettingsLangLabel"] = "界面语言",
        ["SettingsDeviceLabel"] = "设备名称",
        ["SettingsMdnsLabel"] = "mDNS 域名前缀 (.local)",
        ["SettingsPortLabel"] = "服务端口",
        ["SettingsSecMedia"] = "相册处理与电脑端效率",
        ["SettingsAutoStart"] = "开机静默自启动（后台托盘常驻，随时响应快捷指令）",
        ["SettingsHeic"] = "收到 HEIC 照片自动另存兼容 JPG（同时保留原图）",
        ["SettingsOrganize"] = "按年月 + 类型自动归档（如 2026-12\\照片、视频、文档）",
        ["SettingsAutoOpen"] = "接收完成后自动打开文件",
        ["SettingsClearCache"] = "清理未完成缓存",
        ["SettingsPendingCache"] = "当前未完成断点缓存：{0} 项",
        ["SettingsSecSecurity"] = "公共 Wi-Fi 安全与 TLS 加密",
        ["SettingsConfirm"] = "接收文件前电脑弹窗确认（支持允许本次 / 信任设备 / 拒绝）",
        ["SettingsHttps"] = "开启局域网 HTTPS 加密传输（使用本地自签根证书）",
        ["SettingsHttpsDesc"] = "开启 HTTPS 后 iPhone 首次需信任一次本地根证书（安装后支持加密与完整剪贴板 API）：",
        ["SettingsCertUrlFmt"] = "iPhone Safari 打开安装引导：{0}",
        ["BtnCopyCertGuide"] = "复制图文安装引导网址",
        ["BtnLocateCert"] = "定位根证书 (.cer)",
        ["BtnCancel"] = "取消",
        ["BtnSaveApply"] = "保存并应用",

        // Modals: Devices
        ["DevicesTitle"] = "已连接设备管理",
        ["DevicesSub"] = "查看当前局域网内在线的设备，可管理信任状态或强制断开",
        ["DevicesEmpty"] = "当前没有在线连接的设备\n请使用 iPhone 扫描二维码连接",
        ["BadgeTrusted"] = "已信任",
        ["BtnUntrust"] = "取消信任",
        ["BtnTrust"] = "设为信任",
        ["BtnKick"] = "断开",
        ["BtnClose"] = "关闭",

        // Modals: Approval
        ["ApprovalTitle"] = "收到文件传输请求",
        ["ApprovalFromFmt"] = "来自 {0} ({1})",
        ["ApprovalSizeFmt"] = "文件大小：{0}",
        ["ApprovalSizeStream"] = "文件大小：流式传输",
        ["BtnDeny"] = "拒绝",
        ["BtnAllowOnce"] = "仅允许本次",
        ["BtnTrustAllow"] = "信任设备并允许",

        // Modals: Diagnostics
        ["DiagTitle"] = "一键连接体检诊断",
        ["DiagRunning"] = "正在全面检测网卡、服务端口、防火墙、Wi-Fi 频段与存储健康度...",
        ["DiagSummaryErr"] = "发现 {0} 项异常、{1} 项建议优化，请按下方指引修复",
        ["DiagSummaryWarn"] = "基础连接正常，有 {0} 项可进一步优化提速",
        ["DiagSummaryOk"] = "全部 {0} 项检测通过，当前局域网状态极佳",
        ["DiagBadgeOk"] = "通过",
        ["DiagBadgeWarn"] = "建议优化",
        ["DiagBadgeErr"] = "异常",
        ["BtnQuickFix"] = "一键放行",
        ["BtnRerunDiag"] = "重新体检",
        ["BtnDone"] = "完成",

        // Modals: Peer Radar
        ["RadarTitle"] = "局域网多电脑雷达（PC ↔ PC 隔空投送）",
        ["RadarSub"] = "自动发现同局域网运行 AirBridge 的其他电脑，点选即可直传文件与文字",
        ["BtnScanLan"] = "扫描局域网",
        ["RadarManualLabel"] = "手动目标地址（路由器屏蔽组播时备用）",
        ["RadarManualHint"] = "如 http://192.168.1.50:9527",
        ["RadarPinLabel"] = "对方 6 位 PIN (可选)",
        ["RadarPinHint"] = "输入安全码",
        ["BtnSendFile"] = "发文件",
        ["BtnSendTxt"] = "发文字",
        ["BtnSendClip"] = "发剪贴板",
        ["RadarEmpty"] = "雷达正在搜索附近的 AirBridge 电脑...\n在另一台 Windows 上打开 AirBridge 即可自动浮现，也可在上方直接输入 IP:端口",

        // Modals: Lightbox
        ["LightboxPrev"] = "← 上一张",
        ["LightboxNext"] = "下一张 →",
        ["LightboxCopyImg"] = "复制图片",
        ["LightboxLocate"] = "定位文件",
        ["LightboxOpenSys"] = "系统打开",
        ["LightboxLoading"] = "正在加载高清原图...",

        // Drag Portal & Tray
        ["DropTitle"] = "松手即可极速分享给 iPhone",
        ["DropSub"] = "支持同时拖入多个文件与整个文件夹，手机端秒级出现",
        ["TrayOpen"] = "打开 AirBridge",
        ["TrayOpenDir"] = "打开接收文件夹",
        ["TrayExit"] = "退出 AirBridge",
        ["ToastLangSwitched"] = "界面语言已切换为：{0}",
        ["ToastThemeDark"] = "已切换为深色模式",
        ["ToastThemeLight"] = "已切换为浅色模式",
        ["ToastUrlCopied"] = "已复制局域网访问网址",
        ["ToastPinCopied"] = "已复制连接安全码：{0}",
        ["ToastPinRegenerated"] = "已刷新 6 位安全码，请用手机重新扫码",
        ["ToastSettingsSaved"] = "偏好设置已保存生效"
    };

    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        // Window & Title Bar
        ["WindowTitle"] = "AirBridge · Fast iOS & Windows LAN Transfer",
        ["StatusStarting"] = "Starting...",
        ["StatusStartFailed"] = "Start Failed",
        ["StatusRestarting"] = "Restarting...",
        ["StatusRunning"] = "{0}Port {1} Active",
        ["StatusHttpsTag"] = "HTTPS · ",
        ["WaitingIphone"] = "Waiting for iPhone",
        ["ConnectedSingle"] = "Connected · {0}",
        ["ConnectedMulti"] = "{0} Devices Connected",
        ["BtnRadar"] = "Radar",
        ["BtnRadarCount"] = "Radar · {0}",
        ["BtnDiagnostics"] = "Health",
        ["BtnShortcuts"] = "Shortcuts",
        ["TipDevices"] = "Manage connected devices & trust state",
        ["TipRadar"] = "LAN multi-PC radar discovery & direct transfer",
        ["TipDiagnostics"] = "Run connection health check (NIC, Firewall, Wi-Fi band, mDNS, Disk)",
        ["TipShortcuts"] = "Configure iOS Shortcuts one-tap sharing",
        ["TipSettings"] = "Preferences (Port, Language, Auto-start, HEIC, HTTPS, Confirm)",
        ["TipLanguage"] = "Switch Language (简体中文 / English / 日本語)",
        ["TipTheme"] = "Toggle Dark / Light Appearance",
        ["TipMinimize"] = "Minimize",
        ["TipMaximize"] = "Maximize / Restore",
        ["TipClose"] = "Close",

        // Sidebar
        ["QrHint"] = "Scan with iPhone Camera — zero install required",
        ["TipCopyUrl"] = "Copy LAN URL",
        ["TipOpenBrowser"] = "Preview in local browser",
        ["PinCardTitle"] = "Security PIN · Click digits to copy",
        ["TipCopyPin"] = "Click to copy 6-digit PIN",
        ["BtnCopy"] = "Copy",
        ["BtnRefresh"] = "New",
        ["AdapterLabel"] = "LAN Adapter (Wi-Fi / Hotspot)",
        ["BtnRefreshAdapters"] = "Refresh",
        ["ChunkModeLabel"] = "Large File Chunk Mode (Unlimited Size)",
        ["ChunkModeAuto"] = "Smart Adaptive (4–16 MB · 3x Parallel)",
        ["ChunkModeTurbo"] = "Turbo Large Files (32 MB · 10GB+)",
        ["ChunkModeStable"] = "Stable Mode (8 MB · Weak Wi-Fi)",
        ["ToggleMdns"] = "Fixed domain airbridge.local",
        ["ToggleContextMenu"] = "Explorer right-click \"Send to iPhone\"",
        ["ToggleRequirePin"] = "Require 6-digit PIN protection",
        ["ToggleFixedPin"] = "Keep fixed PIN (Shortcuts friendly)",
        ["ToggleTray"] = "Minimize to system tray on close",
        ["FirewallAllowed"] = "Windows Firewall Allowed ✓",
        ["FirewallAllowBtn"] = "Allow in Windows Firewall",
        ["SecondaryIp"] = "LAN IP: {0}",
        ["SecondaryMdns"] = "mDNS: {0}",
        ["SecondaryMdnsOff"] = "mDNS inactive (using direct IP)",

        // Nav Tabs
        ["SidebarTools"] = "TOOLS",
        ["QrScanShort"] = "Scan with iPhone",
        ["SettingsSecQuick"] = "Connection & System",
        ["NavSend"] = "Send",
        ["NavReceive"] = "Received",
        ["NavReceiving"] = "Receiving",
        ["NavLibrary"] = "Library",
        ["NavClipboard"] = "Clipboard",

        // Panel 1: Send
        ["HeroSendTitle"] = "Drop files, right-click, or press Ctrl+V to send screenshots",
        ["HeroSendSub"] = "Zero-copy streaming · Browse/ZIP folders · Instant Ctrl+V screenshot share",
        ["BtnPickFiles"] = "Files",
        ["BtnPickFolder"] = "Folder",
        ["BtnPasteShot"] = "Screenshot",
        ["BtnClear"] = "Clear",
        ["SendEmptyTitle"] = "No files shared yet",
        ["SendEmptySub"] = "Drag files or folders here, or use Explorer right-click to appear instantly on iPhone",
        ["BtnLightbox"] = "View",
        ["BtnLocate"] = "Show",
        ["BtnRemove"] = "Remove",
        ["SharedItemSub"] = "{0} · {1} · {2} downloads",

        // Panel 2: Receive
        ["SaveDirLabel"] = "Save Directory (History Auto-Persisted)",
        ["BtnChangeDir"] = "Change",
        ["BtnOpenFolder"] = "Open Folder",
        ["BtnClearRecords"] = "Clear Log",
        ["ReceivedSearchHint"] = "Search filename, source device, or SHA-256...",
        ["CatAll"] = "All Types",
        ["CatPhoto"] = "Photos",
        ["CatVideo"] = "Videos",
        ["CatAudio"] = "Audio",
        ["CatDoc"] = "Docs",
        ["CatArchive"] = "Archives",
        ["CatOther"] = "Other",
        ["ReceiveEmptyTitle"] = "Waiting for files from iPhone",
        ["ReceiveEmptyFiltered"] = "No files match your filter",
        ["ReceiveEmptySub"] = "Unlimited file size · 3x parallel write, SHA-256 verification & cross-restart history",
        ["BtnOpen"] = "Open",
        ["TipCopySha"] = "Click to copy full SHA-256 hash",
        ["TipViewFullImage"] = "Click to view full image",
        ["TipCloseEsc"] = "Close (Esc)",
        ["TipClearSearch"] = "Clear search",
        ["KbdDropHint"] = "Drag & Drop Files",
        ["KbdShotHint"] = "Ctrl+V Screenshot",
        ["DiskNoLimit"] = "No file size limit",
        ["DiskFat32"] = "Free {0} · FAT32 (4GB max file)",
        ["DiskLow"] = "Free {0} · Low space",
        ["DiskOk"] = "Free {0} · {1} · Unlimited",

        // Panel 3: Library
        ["LibraryTitle"] = "Shared Media & Doc Library (iPhone Remote Browse)",
        ["LibrarySub"] = "Read-only folders · Search, stream 4K videos, preview PDFs & ZIP directly from iPhone",
        ["BtnAddLibrary"] = "+ Add Folder",
        ["LibraryEmptyTitle"] = "No shared library folders yet",
        ["LibraryEmptySub"] = "Click \"+ Add Folder\" to authorize read-only Movies, Docs, or Photo directories",
        ["LibraryStatusOk"] = "Read-Only",
        ["LibraryStatusMissing"] = "Unavailable",
        ["BtnRevokeLibrary"] = "Revoke",

        // Panel 4: Clipboard
        ["LiveSyncToggle"] = "Auto-watch Windows clipboard (Ctrl+C text/screenshots sync to iPhone)",
        ["LiveSyncBadge"] = "Live · Vault Safe",
        ["TextInputHint"] = "Paste link, code, or note (Ctrl+Enter to send, Ctrl+V for screenshot)...",
        ["AutoCopyToggle"] = "Auto-copy incoming phone text/screenshots to Windows",
        ["BtnSendClipboard"] = "Send Clipboard",
        ["BtnSendText"] = "Send Text",
        ["TextSearchHint"] = "Search clipboard history, links, or codes...",
        ["TextEmptyTitle"] = "No clipboard history yet",
        ["TextEmptySub"] = "Real-time bidirectional sync for links, OTPs, notes, and screenshots",
        ["BtnDelete"] = "Delete",
        ["TextFromWindows"] = "Sent from Windows · {0}",
        ["TextFromRemote"] = "From {0} · {1}",

        // Sparkline Footer
        ["PeakSpeedFmt"] = "Peak {0:0.0} MB/s",
        ["SessionTotalFmt"] = "Session {0}{1}",
        ["BandSlowHint"] = " · Slow speed — check 5GHz Wi-Fi",
        ["BandNormalHint"] = " · Live LAN Throughput",

        // Modals: Shortcuts
        ["ShortcutsModalTitle"] = "iOS Shortcuts (AirDrop-Style One-Tap Send)",
        ["ShortcutsModalSub"] = "Set up once to send directly from iPhone Photos & Files Share Sheet",
        ["ShortcutsFileLabel"] = "Direct File Endpoint (POST Form, field: file)",
        ["ShortcutsTextLabel"] = "Direct Text / Clipboard Endpoint (POST Text)",
        ["ShortcutsSteps"] = "1. Open Apple Shortcuts on iPhone, tap + and name it \"Send to Windows\"\n2. Tap ⓘ at the bottom and enable \"Show in Share Sheet\"\n3. Add \"Get Contents of URL\" → paste File URL, Method: POST, Body: Form, add File field (Key: file, Value: Shortcut Input)\n4. Share from Photos or Files anytime for lossless LAN transfer!",
        ["BtnGotIt"] = "Got It",

        // Modals: Settings
        ["SettingsTitle"] = "Preferences & Security",
        ["SettingsSub"] = "Customize language, device name, port, auto-start, HEIC conversion & LAN HTTPS",
        ["SettingsSecNetwork"] = "Language, Network & Identity",
        ["SettingsLangLabel"] = "Language",
        ["SettingsDeviceLabel"] = "Device Name",
        ["SettingsMdnsLabel"] = "mDNS Prefix (.local)",
        ["SettingsPortLabel"] = "Port",
        ["SettingsSecMedia"] = "Media & Productivity",
        ["SettingsAutoStart"] = "Start silently with Windows (tray resident for instant Shortcuts)",
        ["SettingsHeic"] = "Save compatible JPG copy alongside incoming HEIC photos",
        ["SettingsOrganize"] = "Auto-organize by Month & Category (e.g. 2026-12\\Photos, Videos)",
        ["SettingsAutoOpen"] = "Auto-open received file upon completion",
        ["SettingsClearCache"] = "Clear Resume Cache",
        ["SettingsPendingCache"] = "Incomplete resume cache: {0} item(s)",
        ["SettingsSecSecurity"] = "Public Wi-Fi Safety & TLS Encryption",
        ["SettingsConfirm"] = "Ask confirmation on PC before receiving files (Allow / Trust / Deny)",
        ["SettingsHttps"] = "Enable LAN HTTPS encryption (local self-signed Root CA)",
        ["SettingsHttpsDesc"] = "Trust the local Root CA once on iPhone to enable TLS & full Clipboard API:",
        ["SettingsCertUrlFmt"] = "Open install guide in iPhone Safari: {0}",
        ["BtnCopyCertGuide"] = "Copy Setup Guide URL",
        ["BtnLocateCert"] = "Locate Root CA (.cer)",
        ["BtnCancel"] = "Cancel",
        ["BtnSaveApply"] = "Save & Apply",

        // Modals: Devices
        ["DevicesTitle"] = "Connected Devices",
        ["DevicesSub"] = "View online LAN devices, manage trust permissions, or disconnect",
        ["DevicesEmpty"] = "No devices currently connected\nScan the QR code with iPhone to connect",
        ["BadgeTrusted"] = "Trusted",
        ["BtnUntrust"] = "Untrust",
        ["BtnTrust"] = "Trust",
        ["BtnKick"] = "Kick",
        ["BtnClose"] = "Close",

        // Modals: Approval
        ["ApprovalTitle"] = "Incoming File Transfer",
        ["ApprovalFromFmt"] = "From {0} ({1})",
        ["ApprovalSizeFmt"] = "File size: {0}",
        ["ApprovalSizeStream"] = "File size: Streaming",
        ["BtnDeny"] = "Deny",
        ["BtnAllowOnce"] = "Allow Once",
        ["BtnTrustAllow"] = "Trust & Allow",

        // Modals: Diagnostics
        ["DiagTitle"] = "Connection Health Diagnostics",
        ["DiagRunning"] = "Checking LAN adapters, port, firewall, Wi-Fi band, mDNS, and disk...",
        ["DiagSummaryErr"] = "Found {0} error(s) and {1} optimization tip(s)",
        ["DiagSummaryWarn"] = "Core link healthy, {0} speed/firewall tip(s) available",
        ["DiagSummaryOk"] = "All {0} checks passed — your LAN link is optimal",
        ["DiagBadgeOk"] = "Pass",
        ["DiagBadgeWarn"] = "Tip",
        ["DiagBadgeErr"] = "Issue",
        ["BtnQuickFix"] = "Fix Now",
        ["BtnRerunDiag"] = "Re-run Check",
        ["BtnDone"] = "Done",

        // Modals: Peer Radar
        ["RadarTitle"] = "LAN Multi-PC Radar (PC ↔ PC AirDrop)",
        ["RadarSub"] = "Auto-discover nearby AirBridge PCs on LAN for direct SHA-256 verified transfer",
        ["BtnScanLan"] = "Scan LAN",
        ["RadarManualLabel"] = "Manual Target URL (fallback if multicast is blocked)",
        ["RadarManualHint"] = "e.g. http://192.168.1.50:9527",
        ["RadarPinLabel"] = "Peer 6-digit PIN",
        ["RadarPinHint"] = "Optional PIN",
        ["BtnSendFile"] = "Send Files",
        ["BtnSendTxt"] = "Send Text",
        ["BtnSendClip"] = "Send Clip",
        ["RadarEmpty"] = "Scanning for nearby AirBridge PCs...\nLaunch AirBridge on another Windows PC or enter its IP:Port above",

        // Modals: Lightbox
        ["LightboxPrev"] = "← Prev",
        ["LightboxNext"] = "Next →",
        ["LightboxCopyImg"] = "Copy Image",
        ["LightboxLocate"] = "Show in Folder",
        ["LightboxOpenSys"] = "Open Default",
        ["LightboxLoading"] = "Loading full resolution...",

        // Drag Portal & Tray
        ["DropTitle"] = "Drop to Share Instantly to iPhone",
        ["DropSub"] = "Multiple files & entire folders appear immediately on your phone",
        ["TrayOpen"] = "Open AirBridge",
        ["TrayOpenDir"] = "Open Save Folder",
        ["TrayExit"] = "Exit AirBridge",
        ["ToastLangSwitched"] = "Language switched to: {0}",
        ["ToastThemeDark"] = "Switched to Dark Mode",
        ["ToastThemeLight"] = "Switched to Light Mode",
        ["ToastUrlCopied"] = "LAN URL copied to clipboard",
        ["ToastPinCopied"] = "Security PIN copied: {0}",
        ["ToastPinRegenerated"] = "New 6-digit PIN generated",
        ["ToastSettingsSaved"] = "Preferences saved"
    };

    private static readonly Dictionary<string, string> Ja = new(StringComparer.Ordinal)
    {
        // Window & Title Bar
        ["WindowTitle"] = "AirBridge · iOS ＆ Windows 高速 LAN 転送",
        ["StatusStarting"] = "起動中...",
        ["StatusStartFailed"] = "起動失敗",
        ["StatusRestarting"] = "再起動中...",
        ["StatusRunning"] = "{0}ポート {1} 稼働中",
        ["StatusHttpsTag"] = "HTTPS 暗号化 · ",
        ["WaitingIphone"] = "iPhone の接続待ち",
        ["ConnectedSingle"] = "接続中 · {0}",
        ["ConnectedMulti"] = "{0} 台のデバイスが接続中",
        ["BtnRadar"] = "レーダー",
        ["BtnRadarCount"] = "レーダー · {0}",
        ["BtnDiagnostics"] = "診断",
        ["BtnShortcuts"] = "ショートカット",
        ["TipDevices"] = "接続中のデバイスと信頼状態を管理",
        ["TipRadar"] = "LAN 内の他 PC を自動検出して直接転送",
        ["TipDiagnostics"] = "接続診断（NIC・ファイアウォール・Wi-Fi 帯域・mDNS・ディスク）",
        ["TipShortcuts"] = "iOS ショートカットのワンタップ送信設定を表示",
        ["TipSettings"] = "環境設定（ポート・言語・自動起動・HEIC・HTTPS・受信確認）",
        ["TipLanguage"] = "表示言語を切替（简体中文 / English / 日本語）",
        ["TipTheme"] = "ダーク / ライト外観を切替",
        ["TipMinimize"] = "最小化",
        ["TipMaximize"] = "最大化 / 元に戻す",
        ["TipClose"] = "閉じる",

        // Sidebar
        ["QrHint"] = "iPhone カメラで読み取るだけで即接続（アプリ不要）",
        ["TipCopyUrl"] = "URL をコピー",
        ["TipOpenBrowser"] = "ローカルブラウザでプレビュー",
        ["PinCardTitle"] = "セキュリティコード · 数字クリックでコピー",
        ["TipCopyPin"] = "クリックして 6 桁の PIN をコピー",
        ["BtnCopy"] = "コピー",
        ["BtnRefresh"] = "更新",
        ["AdapterLabel"] = "LAN アダプター（Wi-Fi / テザリング）",
        ["BtnRefreshAdapters"] = "再取得",
        ["ChunkModeLabel"] = "大容量分割モード（ファイルサイズ無制限）",
        ["ChunkModeAuto"] = "自動最適化 (4–16 MB · 3並列)",
        ["ChunkModeTurbo"] = "超高速大容量 (32 MB · 10GB+)",
        ["ChunkModeStable"] = "安定優先 (8 MB · 弱電波向け)",
        ["ToggleMdns"] = "固定ドメイン airbridge.local を優先",
        ["ToggleContextMenu"] = "右クリックメニュー「iPhone に送信」",
        ["ToggleRequirePin"] = "6 桁 PIN 認証を有効化",
        ["ToggleFixedPin"] = "PIN を固定（ショートカット向け）",
        ["ToggleTray"] = "閉じた時にタスクトレイへ常駐",
        ["FirewallAllowed"] = "Windows ファイアウォール許可済み ✓",
        ["FirewallAllowBtn"] = "Windows ファイアウォールを許可",
        ["SecondaryIp"] = "LAN IP: {0}",
        ["SecondaryMdns"] = "固定ドメイン: {0}",
        ["SecondaryMdnsOff"] = "mDNS 無効（IP で直接接続）",

        // Nav Tabs
        ["SidebarTools"] = "ツール",
        ["QrScanShort"] = "iPhone でスキャン",
        ["SettingsSecQuick"] = "接続とシステム設定",
        ["NavSend"] = "送信",
        ["NavReceive"] = "受信",
        ["NavReceiving"] = "受信中",
        ["NavLibrary"] = "ライブラリ",
        ["NavClipboard"] = "クリップ",

        // Panel 1: Send
        ["HeroSendTitle"] = "ファイルをドロップ、右クリック、または Ctrl+V でスクショ即送信",
        ["HeroSendSub"] = "ゼロコピー直伝 · フォルダ閲覧/ZIP対応 · スクショ後に Ctrl+V で即共有",
        ["BtnPickFiles"] = "ファイル",
        ["BtnPickFolder"] = "フォルダ",
        ["BtnPasteShot"] = "スクショ",
        ["BtnClear"] = "クリア",
        ["SendEmptyTitle"] = "共有中のファイルはまだありません",
        ["SendEmptySub"] = "ファイルやフォルダをここにドロップすると iPhone 側へ即座に表示されます",
        ["BtnLightbox"] = "拡大",
        ["BtnLocate"] = "場所",
        ["BtnRemove"] = "削除",
        ["SharedItemSub"] = "{0} · {1} · {2} 回DL",

        // Panel 2: Receive
        ["SaveDirLabel"] = "受信ファイル保存先（履歴を自動永続化）",
        ["BtnChangeDir"] = "変更",
        ["BtnOpenFolder"] = "フォルダを開く",
        ["BtnClearRecords"] = "履歴消去",
        ["ReceivedSearchHint"] = "ファイル名・送信元・SHA-256 で検索...",
        ["CatAll"] = "すべて",
        ["CatPhoto"] = "写真",
        ["CatVideo"] = "動画",
        ["CatAudio"] = "音声",
        ["CatDoc"] = "書類",
        ["CatArchive"] = "圧縮",
        ["CatOther"] = "その他",
        ["ReceiveEmptyTitle"] = "iPhone からのファイル受信待ち",
        ["ReceiveEmptyFiltered"] = "条件に一致するファイルがありません",
        ["ReceiveEmptySub"] = "容量無制限 · 3 並列書込・SHA-256 検証・再起動後も履歴とレジュームを保持",
        ["BtnOpen"] = "開く",
        ["TipCopySha"] = "クリックして SHA-256 ハッシュをコピー",
        ["TipViewFullImage"] = "クリックして高画質表示",
        ["TipCloseEsc"] = "閉じる (Esc)",
        ["TipClearSearch"] = "検索をクリア",
        ["KbdDropHint"] = "ドラッグ＆ドロップ",
        ["KbdShotHint"] = "Ctrl+V スクショ貼付",
        ["DiskNoLimit"] = "サイズ制限なし",
        ["DiskFat32"] = "空き {0} · FAT32 (上限 4GB)",
        ["DiskLow"] = "空き {0} · 容量低下",
        ["DiskOk"] = "空き {0} · {1} · 無制限",

        // Panel 3: Library
        ["LibraryTitle"] = "共有メディア / 資料ライブラリ（iPhone から閲覧）",
        ["LibrarySub"] = "読み取り専用フォルダを許可 · スマホから検索・4K 動画再生・PDF 閲覧・ZIP 保存",
        ["BtnAddLibrary"] = "+ フォルダを追加",
        ["LibraryEmptyTitle"] = "許可されたライブラリフォルダはありません",
        ["LibraryEmptySub"] = "右上の「+ フォルダを追加」から動画・書類・写真フォルダを読み取り専用で共有できます",
        ["LibraryStatusOk"] = "共有中",
        ["LibraryStatusMissing"] = "参照不可",
        ["BtnRevokeLibrary"] = "解除",

        // Panel 4: Clipboard
        ["LiveSyncToggle"] = "PC クリップボード自動監視（Ctrl+C のテキスト/画像を iPhone へ自動同期）",
        ["LiveSyncBadge"] = "監視中 · パスワード保護",
        ["TextInputHint"] = "URL・認証コード・メモを入力（Ctrl+Enter で送信、Ctrl+V で画像送信）...",
        ["AutoCopyToggle"] = "スマホから届いたテキスト/画像を PC クリップボードへ自動コピー",
        ["BtnSendClipboard"] = "クリップ送信",
        ["BtnSendText"] = "スマホへ送信",
        ["TextSearchHint"] = "履歴テキスト・URL・コードを検索...",
        ["TextEmptyTitle"] = "クリップボード履歴はまだありません",
        ["TextEmptySub"] = "URL・認証コード・メモ・スクリーンショットをリアルタイム双方向同期",
        ["BtnDelete"] = "削除",
        ["TextFromWindows"] = "Windows から送信 · {0}",
        ["TextFromRemote"] = "{0} より · {1}",

        // Sparkline Footer
        ["PeakSpeedFmt"] = "最大 {0:0.0} MB/s",
        ["SessionTotalFmt"] = "累計 {0}{1}",
        ["BandSlowHint"] = " · 低速です（5GHz Wi-Fi を推奨）",
        ["BandNormalHint"] = " · リアルタイム LAN 速度",

        // Modals: Shortcuts
        ["ShortcutsModalTitle"] = "iOS ショートカット設定（AirDrop 風ワンタップ送信）",
        ["ShortcutsModalSub"] = "一度設定すれば写真やファイルの共有メニューから PC へ直接送信できます",
        ["ShortcutsFileLabel"] = "ファイル送信 URL（POST フォーム、キー名: file）",
        ["ShortcutsTextLabel"] = "テキスト送信 URL（POST テキスト）",
        ["ShortcutsSteps"] = "1. iPhone の「ショートカット」アプリで右上の + から「Windowsへ送信」を作成\n2. 下部の ⓘ を開き「共有シートに表示」をオン\n3.「URLの内容を取得」を追加 → 上記ファイルURL、方法: POST、本文: フォーム、ファイル項目（キー: file、値: ショートカットの入力）\n4. 写真やファイルの共有メニューからいつでも無劣化で高速転送できます！",
        ["BtnGotIt"] = "閉じる",

        // Modals: Settings
        ["SettingsTitle"] = "環境設定 ＆ セキュリティ",
        ["SettingsSub"] = "言語・デバイス名・ポート・自動起動・HEIC 変換・LAN HTTPS 暗号化を設定",
        ["SettingsSecNetwork"] = "言語・ネットワーク・デバイス名",
        ["SettingsLangLabel"] = "表示言語",
        ["SettingsDeviceLabel"] = "デバイス名",
        ["SettingsMdnsLabel"] = "mDNS ホスト名 (.local)",
        ["SettingsPortLabel"] = "ポート",
        ["SettingsSecMedia"] = "メディア処理 ＆ 効率化",
        ["SettingsAutoStart"] = "Windows 起動時にトレイへ静かに自動起動",
        ["SettingsHeic"] = "受信した HEIC 写真の互換 JPG コピーを自動保存（原本も保持）",
        ["SettingsOrganize"] = "年月＋種類別に自動整理（例: 2026-12\\写真・動画・書類）",
        ["SettingsAutoOpen"] = "受信完了後にファイルを自動で開く",
        ["SettingsClearCache"] = "未完了キャッシュを削除",
        ["SettingsPendingCache"] = "未完了レジュームキャッシュ：{0} 件",
        ["SettingsSecSecurity"] = "公衆 Wi-Fi 保護 ＆ TLS 暗号化",
        ["SettingsConfirm"] = "受信前に PC で確認ダイアログを表示（許可 / 信頼 / 拒否）",
        ["SettingsHttps"] = "LAN HTTPS 暗号化を有効化（ローカル自己署名ルート CA）",
        ["SettingsHttpsDesc"] = "初回のみ iPhone でルート証明書を信頼すると TLS 暗号化とクリップボード API が使えます：",
        ["SettingsCertUrlFmt"] = "iPhone Safari でインストールガイドを開く：{0}",
        ["BtnCopyCertGuide"] = "ガイド URL をコピー",
        ["BtnLocateCert"] = "証明書 (.cer) を表示",
        ["BtnCancel"] = "キャンセル",
        ["BtnSaveApply"] = "保存して適用",

        // Modals: Devices
        ["DevicesTitle"] = "接続中のデバイス管理",
        ["DevicesSub"] = "オンラインのデバイス一覧を確認し、信頼設定や切断が行えます",
        ["DevicesEmpty"] = "現在接続中のデバイスはありません\niPhone で QR コードを読み取って接続してください",
        ["BadgeTrusted"] = "信頼済み",
        ["BtnUntrust"] = "信頼解除",
        ["BtnTrust"] = "信頼する",
        ["BtnKick"] = "切断",
        ["BtnClose"] = "閉じる",

        // Modals: Approval
        ["ApprovalTitle"] = "ファイル受信リクエスト",
        ["ApprovalFromFmt"] = "送信元：{0} ({1})",
        ["ApprovalSizeFmt"] = "ファイルサイズ：{0}",
        ["ApprovalSizeStream"] = "ファイルサイズ：ストリーム受信",
        ["BtnDeny"] = "拒否",
        ["BtnAllowOnce"] = "今回のみ許可",
        ["BtnTrustAllow"] = "信頼して許可",

        // Modals: Diagnostics
        ["DiagTitle"] = "ワンクリック接続診断",
        ["DiagRunning"] = "NIC・ポート・ファイアウォール・Wi-Fi 帯域・mDNS・ディスクを確認中...",
        ["DiagSummaryErr"] = "{0} 件の異常と {1} 件の改善提案があります",
        ["DiagSummaryWarn"] = "基本接続は正常です（{0} 件の高速化提案あり）",
        ["DiagSummaryOk"] = "全 {0} 項目クリア — LAN 接続状態は最適です",
        ["DiagBadgeOk"] = "正常",
        ["DiagBadgeWarn"] = "提案",
        ["DiagBadgeErr"] = "異常",
        ["BtnQuickFix"] = "今すぐ許可",
        ["BtnRerunDiag"] = "再診断",
        ["BtnDone"] = "完了",

        // Modals: Peer Radar
        ["RadarTitle"] = "LAN マルチ PC レーダー（PC ↔ PC 直接転送）",
        ["RadarSub"] = "同じ LAN 内の他 AirBridge PC を自動検出し、SHA-256 検証付きで直接送信",
        ["BtnScanLan"] = "LAN をスキャン",
        ["RadarManualLabel"] = "手動宛先 URL（マルチキャスト制限環境向け）",
        ["RadarManualHint"] = "例: http://192.168.1.50:9527",
        ["RadarPinLabel"] = "相手の 6 桁 PIN",
        ["RadarPinHint"] = "任意入力",
        ["BtnSendFile"] = "ファイル送信",
        ["BtnSendTxt"] = "文字送信",
        ["BtnSendClip"] = "クリップ送信",
        ["RadarEmpty"] = "近くの AirBridge PC を検索中...\n別の Windows PC で AirBridge を起動するか、上の手動 URL へ送信できます",

        // Modals: Lightbox
        ["LightboxPrev"] = "← 前へ",
        ["LightboxNext"] = "次へ →",
        ["LightboxCopyImg"] = "画像をコピー",
        ["LightboxLocate"] = "フォルダ表示",
        ["LightboxOpenSys"] = "既定アプリで開く",
        ["LightboxLoading"] = "高解像度画像を読み込み中...",

        // Drag Portal & Tray
        ["DropTitle"] = "ドロップして iPhone へ高速共有",
        ["DropSub"] = "複数ファイルやフォルダごとドラッグすると即座にスマホへ反映されます",
        ["TrayOpen"] = "AirBridge を開く",
        ["TrayOpenDir"] = "保存先フォルダを開く",
        ["TrayExit"] = "AirBridge を終了",
        ["ToastLangSwitched"] = "言語を切り替えました：{0}",
        ["ToastThemeDark"] = "ダークモードに切り替えました",
        ["ToastThemeLight"] = "ライトモードに切り替えました",
        ["ToastUrlCopied"] = "LAN URL をコピーしました",
        ["ToastPinCopied"] = "セキュリティ PIN をコピーしました：{0}",
        ["ToastPinRegenerated"] = "新しい 6 桁の PIN を発行しました",
        ["ToastSettingsSaved"] = "環境設定を保存しました"
    };
}
