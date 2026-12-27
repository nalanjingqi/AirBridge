using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AirBridge.Services;

/// <summary>
/// Event-driven Win32 clipboard listener (AddClipboardFormatListener / WM_CLIPBOARDUPDATE).
/// Zero polling overhead, anti-loop suppression for self-writes, SHA-256 deduplication,
/// and automatic respect for Windows password-manager exclusion formats.
/// </summary>
public sealed class ClipboardMonitorService : IDisposable
{
    private const int WmClipboardUpdate = 0x031D;
    private const int MaxSyncTextChars = 100_000;
    private const int MaxSyncImagePixels = 36_000_000; // Guard against massive uncompressed bitmaps

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _isHooked;
    private bool _disposed;

    private readonly DispatcherTimer _debounceTimer;
    private string _lastSyncedTextHash = string.Empty;
    private string _lastSyncedImageHash = string.Empty;
    private string _suppressedTextHash = string.Empty;
    private long _suppressUntilTick;

    public bool IsEnabled { get; set; }

    public event Action<string>? ClipboardTextCaptured;
    public event Action<BitmapSource>? ClipboardImageCaptured;

    public ClipboardMonitorService(Dispatcher dispatcher)
    {
        _debounceTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(220)
        };
        _debounceTimer.Tick += (_, _) =>
        {
            _debounceTimer.Stop();
            ProcessClipboardChange();
        };
    }

    public void AttachToWindow(Window window)
    {
        if (_disposed || _isHooked) return;
        var helper = new WindowInteropHelper(window);
        IntPtr hwnd = helper.Handle;
        if (hwnd == IntPtr.Zero) return;

        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        if (_hwndSource != null)
        {
            _hwndSource.AddHook(WndProc);
            if (AddClipboardFormatListener(_hwnd))
            {
                _isHooked = true;
            }
        }
    }

    /// <summary>
    /// Marks clipboard text that AirBridge itself just wrote (e.g. received from iPhone)
    /// so WM_CLIPBOARDUPDATE does not echo it back to the phone.
    /// </summary>
    public void MarkSelfWriteText(string text)
    {
        string normalized = (text ?? string.Empty).Trim();
        string hash = ComputeSha256Hex(normalized);
        _suppressedTextHash = hash;
        _lastSyncedTextHash = hash;
        _suppressUntilTick = Environment.TickCount64 + 2000;
    }

    /// <summary>
    /// Suppresses immediate clipboard echo after AirBridge writes an incoming iPhone screenshot to Windows clipboard.
    /// </summary>
    public void MarkSelfWriteImage()
    {
        _suppressUntilTick = Environment.TickCount64 + 2500;
    }

    /// <summary>
    /// Captures current clipboard hashes when the user enables live monitoring so existing stale clipboard content isn't re-sent immediately.
    /// </summary>
    public void SeedCurrentClipboardState()
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                string t = Clipboard.GetText().Trim();
                if (!string.IsNullOrEmpty(t))
                {
                    _lastSyncedTextHash = ComputeSha256Hex(t);
                }
            }
            if (Clipboard.ContainsImage())
            {
                BitmapSource? bmp = Clipboard.GetImage();
                if (bmp != null)
                {
                    _lastSyncedImageHash = ComputeBitmapQuickHash(bmp);
                }
            }
        }
        catch
        {
            // Ignore transient clipboard lock
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmClipboardUpdate && IsEnabled && !_disposed)
        {
            _debounceTimer.Stop();
            _debounceTimer.Start();
        }
        return IntPtr.Zero;
    }

    private void ProcessClipboardChange()
    {
        if (!IsEnabled || _disposed) return;

        try
        {
            // Respect official Windows Cloud Clipboard / Password Manager exclusion flags (1Password, Bitwarden, KeePass, etc.)
            if (IsSensitiveExcludedClipboard())
            {
                return;
            }

            bool inSelfSuppressWindow = Environment.TickCount64 < _suppressUntilTick;

            if (Clipboard.ContainsText())
            {
                string raw = Clipboard.GetText();
                string trimmed = raw.Trim();
                if (string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxSyncTextChars)
                {
                    return;
                }

                string hash = ComputeSha256Hex(trimmed);
                if (hash == _lastSyncedTextHash) return;
                if (inSelfSuppressWindow && hash == _suppressedTextHash) return;

                _lastSyncedTextHash = hash;
                ClipboardTextCaptured?.Invoke(trimmed);
                return;
            }

            if (Clipboard.ContainsImage())
            {
                if (inSelfSuppressWindow)
                {
                    BitmapSource? selfBmp = Clipboard.GetImage();
                    if (selfBmp != null) _lastSyncedImageHash = ComputeBitmapQuickHash(selfBmp);
                    return;
                }

                BitmapSource? bmp = Clipboard.GetImage();
                if (bmp == null) return;
                long pixels = (long)bmp.PixelWidth * bmp.PixelHeight;
                if (pixels <= 0 || pixels > MaxSyncImagePixels) return;

                string imgHash = ComputeBitmapQuickHash(bmp);
                if (imgHash == _lastSyncedImageHash) return;

                _lastSyncedImageHash = imgHash;
                if (bmp.CanFreeze && !bmp.IsFrozen)
                {
                    bmp.Freeze();
                }
                ClipboardImageCaptured?.Invoke(bmp);
            }
        }
        catch
        {
            // Clipboard may momentarily be locked by another Windows process; ignore safely
        }
    }

    private static bool IsSensitiveExcludedClipboard()
    {
        try
        {
            IDataObject? data = Clipboard.GetDataObject();
            if (data == null) return false;

            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"))
            {
                return true;
            }

            if (data.GetDataPresent("CanIncludeInClipboardHistory"))
            {
                object? val = data.GetData("CanIncludeInClipboardHistory");
                if (val is System.IO.MemoryStream ms && ms.Length >= 4)
                {
                    byte[] bytes = ms.ToArray();
                    if (BitConverter.ToInt32(bytes, 0) == 0) return true;
                }
                else if (val is int intVal && intVal == 0)
                {
                    return true;
                }
            }
        }
        catch
        {
            // Ignore inspection errors
        }
        return false;
    }

    private static string ComputeSha256Hex(string input)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(hash);
    }

    private static string ComputeBitmapQuickHash(BitmapSource bmp)
    {
        int w = bmp.PixelWidth;
        int h = bmp.PixelHeight;
        int sampleRows = Math.Min(h, 64);
        int stride = (w * bmp.Format.BitsPerPixel + 7) / 8;
        if (stride <= 0 || sampleRows <= 0) return $"{w}x{h}";

        byte[] sampleBuf = new byte[stride * sampleRows];
        bmp.CopyPixels(new Int32Rect(0, 0, w, sampleRows), sampleBuf, stride, 0);
        byte[] hash = SHA256.HashData(sampleBuf);
        return $"{w}x{h}:{Convert.ToHexString(hash)}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounceTimer.Stop();
        if (_isHooked && _hwnd != IntPtr.Zero)
        {
            try { RemoveClipboardFormatListener(_hwnd); } catch { }
            _isHooked = false;
        }
        if (_hwndSource != null)
        {
            try { _hwndSource.RemoveHook(WndProc); } catch { }
            _hwndSource = null;
        }
    }
}
