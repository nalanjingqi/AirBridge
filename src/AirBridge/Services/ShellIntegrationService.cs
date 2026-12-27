using System;
using System.IO;
using Microsoft.Win32;

namespace AirBridge.Services;

/// <summary>
/// Registers / unregisters Windows Explorer context menu entries under HKCU\Software\Classes
/// (no UAC / administrator rights required).
/// </summary>
public static class ShellIntegrationService
{
    private const string MenuKeyName = "AirBridgeSend";
    private const string MenuLabel = "通过 AirBridge 发送到 iPhone";
    private const string FileShellPath = @"Software\Classes\*\shell\" + MenuKeyName;
    private const string DirShellPath = @"Software\Classes\Directory\shell\" + MenuKeyName;
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "AirBridge";

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath);
            string? val = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) SetAutoStart(bool enable, string? customExePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key == null) return (false, "无法访问当前用户启动项注册表");

            if (enable)
            {
                string? exePath = customExePath ?? Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                {
                    return (false, "无法获取当前可执行文件路径");
                }
                key.SetValue(RunValueName, $"\"{exePath}\" --minimized", RegistryValueKind.String);
                return (true, "已开启开机静默自启动（后台托盘驻留）");
            }
            else
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
                return (true, "已关闭开机自启动");
            }
        }
        catch (Exception ex)
        {
            return (false, $"设置开机自启失败：{ex.Message}");
        }
    }

    public static bool IsContextMenuInstalled()
    {
        try
        {
            using var k1 = Registry.CurrentUser.OpenSubKey(FileShellPath);
            using var k2 = Registry.CurrentUser.OpenSubKey(DirShellPath);
            return k1 != null && k2 != null;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) InstallContextMenu(string? customExePath = null)
    {
        try
        {
            string? exePath = customExePath ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return (false, "无法获取当前可执行文件路径");
            }

            RegisterVerb(FileShellPath, exePath);
            RegisterVerb(DirShellPath, exePath);
            return (true, "已添加右键菜单「通过 AirBridge 发送到 iPhone」");
        }
        catch (Exception ex)
        {
            return (false, $"注册右键菜单失败：{ex.Message}");
        }
    }

    public static (bool Success, string Message) UninstallContextMenu()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(FileShellPath, throwOnMissingSubKey: false);
            Registry.CurrentUser.DeleteSubKeyTree(DirShellPath, throwOnMissingSubKey: false);
            return (true, "已移除资源管理器右键菜单");
        }
        catch (Exception ex)
        {
            return (false, $"移除右键菜单失败：{ex.Message}");
        }
    }

    private static void RegisterVerb(string subKeyPath, string exePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true)
                        ?? throw new InvalidOperationException($"无法创建注册表项 {subKeyPath}");
        key.SetValue(string.Empty, MenuLabel, RegistryValueKind.String);
        key.SetValue("Icon", $"\"{exePath}\",0", RegistryValueKind.String);

        using var cmdKey = key.CreateSubKey("command", writable: true)
                           ?? throw new InvalidOperationException($"无法创建注册表项 {subKeyPath}\\command");
        cmdKey.SetValue(string.Empty, $"\"{exePath}\" --send \"%1\"", RegistryValueKind.String);
    }
}
