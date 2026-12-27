<div align="center">
  <img src="assets/icon.png" alt="AirBridge 图标" width="112" height="112" />
  <h1>AirBridge</h1>
  <p><strong>Apple 极简美学 · 零第三方依赖 · iOS 与 Windows 局域网满速互传</strong></p>

  <p>
    <a href="README.md">English</a> ·
    <strong>简体中文</strong> ·
    <a href="README.ja.md">日本語</a>
  </p>

  <p>
    <img src="https://img.shields.io/badge/平台-Windows%20%2B%20iOS%20Safari%2FPWA-007AFF?style=flat-square" alt="Platform" />
    <img src="https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square" alt=".NET 11.0" />
    <img src="https://img.shields.io/badge/第三方依赖-0-34C759?style=flat-square" alt="Zero Dependencies" />
    <img src="https://img.shields.io/badge/多语言-中文%20%7C%20EN%20%7C%20日本語-0A84FF?style=flat-square" alt="Languages" />
    <img src="https://img.shields.io/badge/协议-MIT-blue?style=flat-square" alt="MIT License" />
  </p>
</div>

---

**AirBridge** 无需 Mac、无需 Apple 开发者账号、不走任何外网云端服务器，在 Windows 上运行单个约 1.4 MB 的 `AirBridge.exe`，用 iPhone 相机扫码（或固定域名 `airbridge.local` / iOS 快捷指令）即可在局域网内满速双向互传原图、100 GB+ 4K 超大视频、整个文件夹、截图与实时剪贴板。

## 核心亮点

### Apple 极简设计与原生级交互
- **Windows 端 macOS Sequoia 极简工作区**：统一左侧导航栏 + 极简扫码配对卡、浅色珍珠灰 / 深色石墨黑双主题、自带高清图片灯箱、实时吞吐微波形与全窗口隔空投送拖拽门户。
- **iPhone 端 iOS 18 极简 4 标签体验**：黄金 4 标签悬浮毛玻璃 Dock（发电脑 / 收文件 / 资料库 / 剪贴板），支持左右滑屏切页、PWA 下拉刷新、底部抽屉真·下拉关闭、灯箱画廊滑动切图与双击 2× 缩放，以及渐进式可折叠传输选项。
- **中 / 英 / 日三语实时切换**：零重启一键切换，Windows 端切换后已连接的 iPhone 自动同步生效，同时支持手机端独立记忆。

### 满速传输与超大文件可靠性
- **无单文件大小上限**：1 MB 池化缓冲直写磁盘，自动预检目标盘可用空间与 FAT32 4 GB 限制，轻松直传 10 GB / 50 GB / 100 GB+ ProRes 视频与压缩包。
- **3 路并发加速引擎**：小/中等照片 3 文件并发上传；`≥ 32 MB` 超大文件自动启用 3 路并发分片流水线（服务端无锁随机落盘）。
- **跨重启持久化断点续传**：已完成分片实时落盘 `.part.meta.json`，暂停、Wi-Fi 闪断、关闭页面甚至重启电脑，重选原文件即可秒级断点续传。
- **端到端 SHA-256 比特校验**：自动核验文件哈希，数据损坏直接拒绝（HTTP 422），确保 100% 无损。

### 全场景跨端连续性
- **`airbridge.local` 永久局域网域名**：内置纯 C# RFC 6762/6763 mDNS 广播，电脑换 IP 后书签、主屏幕图标与 iOS 快捷指令依旧有效。
- **iOS 快捷指令（类 AirDrop 共享发送）**：配置一次即可从相册/文件「共享菜单」一键发往电脑。
- **资源管理器右键发送 & `Ctrl+V` 秒发截图**：免管理员开启右键「发送到 iPhone」，截屏后按 `Ctrl+V` 无损 PNG 直达手机。
- **相册增量防重 & 完整文件夹结构上传**：自动跳过已备份照片，支持整个目录树原样保存。
- **只读随身资料库**：在电脑授权电影、相册或文档目录，iPhone 反向浏览、递归搜索、在线 HTTP Range 串流播放 4K 视频与整目录 ZIP 打包下载。
- **实时双向剪贴板守护**：Win32 `WM_CLIPBOARDUPDATE` 实时同步文字与截图，自动避开密码管理器保护隐私。
- **局域网多 PC 雷达互传**：自动发现同网段其他 AirBridge 电脑（`_airbridge._tcp.local`），实现 PC ↔ PC 端到端 SHA-256 校验直传。
- **公共 Wi-Fi 安全与本地 HTTPS**：6 位安全码认证、接收确认弹窗（仅允许本次 / 信任设备 / 拒绝）、在线设备踢出、一键连接诊断，以及内置纯 C# 本地根证书 HTTPS 加密与图文 `/cert-guide` 安装引导页。

---

## 快速开始

1. 从 [Releases](../../releases) 下载 `AirBridge.exe`（或下方从源码编译）并双击启动。
2. 首次运行建议点击左下角 **允许 Windows 防火墙**（自动放行服务端口及 mDNS UDP 5353）。
3. 确保 iPhone 与 Windows 处于同一 Wi-Fi（或手机个人热点），用 iPhone 相机扫描左下角二维码即可免输安全码进入互传。

> **小技巧**：在 Safari 中点击 **分享 → 添加到主屏幕** 可获得原生 App 般的全屏体验；点击网页右上角 **⚡** 图标可快速配置 **iOS 快捷指令**。

---

## 从源码构建与测试

**环境依赖**：Windows 10/11 + [.NET 11.0 SDK](https://dotnet.microsoft.com/)（零第三方 NuGet 依赖）。

```powershell
# 编译 Release
dotnet build AirBridge.sln -c Release

# 运行全部 17 项自动化验证测试
dotnet run --project tests\AirBridge.Tests\AirBridge.Tests.csproj -c Release --no-build

# 一键打包轻量单文件程序（依赖本机 .NET 运行时，约 1.4 MB）
.\scripts\build-release.ps1

# 或打包独立自包含单文件程序（目标电脑无需安装 .NET）
.\scripts\build-release.ps1 -SelfContained
```

---

## 更多文档

- [系统架构与通信协议说明](docs/ARCHITECTURE.md)
- [版本更新日志](CHANGELOG.md)
- [参与贡献指南](CONTRIBUTING.md)
- [安全策略与漏洞反馈](SECURITY.md)

## 开源协议

本项目基于 [MIT License](LICENSE) 开源。
