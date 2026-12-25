using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace EzShare.Services;

public static class ShellIntegrationService
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "EzShare";

    private const string FileShellRoot = @"Software\Classes\*\shell\EzShare";
    private const string DirShellRoot = @"Software\Classes\Directory\shell\EzShare";
    private const int EcfSeparatorBefore = 0x20;

    public static bool IsStartWithWindowsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, false);
            var val = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetStartWithWindows(bool enabled, string? exePath = null)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, true)
                            ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, true);
            if (key == null) return false;

            if (enabled)
            {
                var target = string.IsNullOrWhiteSpace(exePath) ? FirewallService.GetCurrentExecutablePath() : exePath!;
                if (string.IsNullOrWhiteSpace(target)) return false;
                key.SetValue(RunValueName, $"\"{target}\" --background", RegistryValueKind.String);
            }
            else
            {
                if (key.GetValue(RunValueName) != null)
                {
                    key.DeleteValue(RunValueName, false);
                }
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsContextMenuEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(FileShellRoot, false);
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    public static bool SyncExplorerContextMenu(
        bool enabled,
        IEnumerable<TrustedDevicePublicInfo>? savedDevices,
        string? exePath = null,
        string? iconPath = null)
    {
        if (!enabled)
        {
            RemoveExplorerContextMenu();
            return true;
        }

        try
        {
            var targetExe = string.IsNullOrWhiteSpace(exePath) ? FirewallService.GetCurrentExecutablePath() : exePath!;
            if (string.IsNullOrWhiteSpace(targetExe)) return false;

            var resolvedIcon = ResolveIconPath(iconPath, targetExe);
            var devices = (savedDevices ?? Enumerable.Empty<TrustedDevicePublicInfo>())
                .Where(d => !string.IsNullOrWhiteSpace(d.DeviceId))
                .Take(14) // Windows cascading menu supports up to 16 entries cleanly
                .ToList();

            WriteCascadingMenu(FileShellRoot, targetExe, resolvedIcon, devices);
            WriteCascadingMenu(DirShellRoot, targetExe, resolvedIcon, devices);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void RemoveExplorerContextMenu()
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(FileShellRoot, false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(DirShellRoot, false); } catch { }
    }

    private static void WriteCascadingMenu(
        string rootPath,
        string exePath,
        string iconLocation,
        List<TrustedDevicePublicInfo> devices)
    {
        // Clear stale subkeys so removed devices disappear immediately
        try { Registry.CurrentUser.DeleteSubKeyTree(rootPath, false); } catch { }

        using var rootKey = Registry.CurrentUser.CreateSubKey(rootPath, true);
        if (rootKey == null) return;

        rootKey.SetValue("MUIVerb", "Share with EzShare", RegistryValueKind.String);
        rootKey.SetValue("Icon", iconLocation, RegistryValueKind.String);
        // Empty SubCommands tells Windows Explorer to enumerate our nested "shell" subkey as a cascading submenu
        rootKey.SetValue("SubCommands", "", RegistryValueKind.String);

        using var shellKey = rootKey.CreateSubKey("shell", true);
        if (shellKey == null) return;

        int index = 0;
        foreach (var dev in devices)
        {
            string safeKeyName = $"{index:D2}_{SanitizeKeyName(dev.DeviceId)}";
            string osLabel = string.Equals(dev.Os, "android", StringComparison.OrdinalIgnoreCase) ? "Android" : "Windows";
            string displayName = $"{dev.DeviceName} ({osLabel})";

            using var itemKey = shellKey.CreateSubKey(safeKeyName, true);
            if (itemKey == null) continue;

            itemKey.SetValue("MUIVerb", displayName, RegistryValueKind.String);
            itemKey.SetValue("Icon", iconLocation, RegistryValueKind.String);

            using var cmdKey = itemKey.CreateSubKey("command", true);
            cmdKey?.SetValue("", $"\"{exePath}\" --quick-send \"{EscapeArg(dev.DeviceId)}\" \"%1\"", RegistryValueKind.String);

            index++;
        }

        // Always include a fallback action to open EzShare and pick any nearby device
        using var chooseKey = shellKey.CreateSubKey("99_choose_device", true);
        if (chooseKey != null)
        {
            chooseKey.SetValue("MUIVerb", devices.Count > 0 ? "Choose Another Device..." : "Open EzShare to Send...", RegistryValueKind.String);
            chooseKey.SetValue("Icon", iconLocation, RegistryValueKind.String);
            if (devices.Count > 0)
            {
                chooseKey.SetValue("CommandFlags", EcfSeparatorBefore, RegistryValueKind.DWord);
            }
            using var cmdKey = chooseKey.CreateSubKey("command", true);
            cmdKey?.SetValue("", $"\"{exePath}\" --quick-send \"\" \"%1\"", RegistryValueKind.String);
        }
    }

    private static string ResolveIconPath(string? iconPath, string exePath)
    {
        if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
        {
            return $"{iconPath},0";
        }
        var besideExe = Path.Combine(Path.GetDirectoryName(exePath) ?? "", "icon.ico");
        if (File.Exists(besideExe))
        {
            return $"{besideExe},0";
        }
        return $"{exePath},0";
    }

    private static string SanitizeKeyName(string raw)
    {
        var chars = raw.Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').Take(32).ToArray();
        return chars.Length > 0 ? new string(chars) : "device";
    }

    private static string EscapeArg(string raw)
    {
        return (raw ?? "").Replace("\"", "");
    }
}
