<div align="center">
  <img src="assets/icon.png" alt="AirBridge アイコン" width="112" height="112" />
  <h1>AirBridge</h1>
  <p><strong>Apple ミニマルデザイン · 外部依存ゼロ · iOS と Windows 間の超高速 LAN ファイル転送</strong></p>

  <p>
    <a href="README.md">English</a> ·
    <a href="README.zh-CN.md">简体中文</a> ·
    <strong>日本語</strong>
  </p>

  <p>
    <img src="https://img.shields.io/badge/対応環境-Windows%20%2B%20iOS%20Safari%2FPWA-007AFF?style=flat-square" alt="Platform" />
    <img src="https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square" alt=".NET 11.0" />
    <img src="https://img.shields.io/badge/外部依存-0-34C759?style=flat-square" alt="Zero Dependencies" />
    <img src="https://img.shields.io/badge/言語-日本語%20%7C%20EN%20%7C%20中文-0A84FF?style=flat-square" alt="Languages" />
    <img src="https://img.shields.io/badge/ライセンス-MIT-blue?style=flat-square" alt="MIT License" />
  </p>
</div>

---

**AirBridge** はクラウド不要・Mac 不要・iPhone アプリインストール不要の LAN ファイル転送ツールです。Windows 上で単一ファイル `AirBridge.exe`（約 1.4 MB）を起動し、iPhone のカメラで QR コードを読み取るだけで、オリジナル画質の写真・100 GB 超の 4K 動画・フォルダ一式・スクリーンショット・クリップボードを LAN 最高速度で双方向転送できます。

## 主な機能

- **Apple スタイルの極簡 UI ＆ ジェスチャー体験**：macOS Sequoia 風サイドバーと iOS 18 風 4 タブ Dock を採用。左右スワイプ切替、PWA プル更新、ボトムシート引き下げ閉じ、ライトボックスでのスワイプ＆ダブルタップ拡大に対応。
- **日 / 英 / 中 リアルタイム言語切替**：再起動なしで瞬時に言語を切り替え、Windows 側の設定を接続中の iPhone へも自動同期。
- **サイズ無制限・3並列高速化・再起動レジューム**：3並列チャンク転送と `.part.meta.json` による永続レジューム、エンドツーエンド SHA-256 完全性検証（破損時 HTTP 422 拒否）。
- **`airbridge.local` 固定ドメイン ＆ iOS ショートカット対応**：純 C# mDNS により IP 変更後も URL が無効にならず、iPhone の共有シートからワンタップ送信可能。
- **共有ライブラリ・リアルタイムクリップボード・PC 間レーダー転送**：PC フォルダの読み取り専用ストリーミング閲覧、パスワードマネージャー除外付き自動クリップボード同期、LAN 内マルチ PC 直接転送、ローカル自己署名 CA による HTTPS 暗号化（`/cert-guide` 図解ガイド付き）。

## クイックスタート

1. [Releases](../../releases) から `AirBridge.exe` をダウンロードして起動します。
2. 初回はサイドバー下部の **「Windows ファイアウォールを許可」** をクリックします。
3. 同じ Wi-Fi に接続した iPhone のカメラで QR コードを読み取るだけで、PIN 入力なしですぐに転送を始められます。

## ソースからのビルド ＆ テスト

必要環境：Windows 10/11 + [.NET 11.0 SDK](https://dotnet.microsoft.com/)（外部 NuGet パッケージ不要）。

```powershell
dotnet build AirBridge.sln -c Release
dotnet run --project tests\AirBridge.Tests\AirBridge.Tests.csproj -c Release --no-build
.\scripts\build-release.ps1
```

## ライセンス

[MIT License](LICENSE) の下で公開されています。
