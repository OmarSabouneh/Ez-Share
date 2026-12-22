using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EzShare.Services;

public class ThemePaletteIconSpec
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "obsidian-vermilion";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "Obsidian & Vermilion";

    [JsonPropertyName("bg")]
    public string Bg { get; set; } = "#141413";

    [JsonPropertyName("surface")]
    public string Surface { get; set; } = "#1E1E1C";

    [JsonPropertyName("border")]
    public string Border { get; set; } = "#2E2E2B";

    [JsonPropertyName("primary")]
    public string Primary { get; set; } = "#FF521B";

    [JsonPropertyName("text")]
    public string Text { get; set; } = "#F4F3EE";
}

public class ShortcutSyncResult
{
    [JsonPropertyName("iconPath")]
    public string IconPath { get; set; } = "";

    [JsonPropertyName("updatedShortcuts")]
    public int UpdatedShortcuts { get; set; }

    [JsonPropertyName("iconsDirectory")]
    public string IconsDirectory { get; set; } = "";
}

public static class ThemeIconService
{
    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    private static readonly int[] IconSizes = { 16, 32, 48, 64, 128, 256 };

    public static string GetIconsDirectory()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EzShare",
            "icons");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        return dir;
    }

    public static string GetIconPathForTheme(string themeId)
    {
        var safeId = SanitizeId(themeId);
        return Path.Combine(GetIconsDirectory(), $"{safeId}.ico");
    }

    public static string EnsureThemeIconFile(ThemePaletteIconSpec spec, bool forceRegenerate = false)
    {
        var path = GetIconPathForTheme(spec.Id);
        if (!forceRegenerate && File.Exists(path) && new FileInfo(path).Length > 512)
        {
            return path;
        }

        WriteMultiResIco(path, spec);
        return path;
    }

    public static void EnsureAllThemeIcons(IEnumerable<ThemePaletteIconSpec> palettes)
    {
        if (palettes == null) return;
        foreach (var p in palettes)
        {
            try
            {
                EnsureThemeIconFile(p, false);
            }
            catch { }
        }
    }

    public static ImageSource? RenderWindowImageSource(ThemePaletteIconSpec spec)
    {
        try
        {
            using var bmp = DrawEzShareBitmap(256, spec);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            ms.Position = 0;

            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = ms;
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch
        {
            return null;
        }
    }

    public static ShortcutSyncResult ApplyThemeIconToShortcuts(ThemePaletteIconSpec spec)
    {
        var iconPath = EnsureThemeIconFile(spec);
        var exePath = FirewallService.GetCurrentExecutablePath();
        int updated = 0;

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            updated = UpdateMatchingShortcuts(exePath, iconPath);
            if (updated > 0)
            {
                RefreshShellIcons();
            }
        }

        return new ShortcutSyncResult
        {
            IconPath = iconPath,
            UpdatedShortcuts = updated,
            IconsDirectory = GetIconsDirectory()
        };
    }

    public static ShortcutSyncResult CreateOrUpdateDesktopShortcut(ThemePaletteIconSpec spec)
    {
        var iconPath = EnsureThemeIconFile(spec);
        var exePath = FirewallService.GetCurrentExecutablePath();
        int updated = 0;

        try
        {
            var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrWhiteSpace(desktopDir) && Directory.Exists(desktopDir) && !string.IsNullOrWhiteSpace(exePath))
            {
                var lnkPath = Path.Combine(desktopDir, "EzShare.lnk");
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType != null)
                {
                    dynamic shell = Activator.CreateInstance(shellType)!;
                    dynamic shortcut = shell.CreateShortcut(lnkPath);
                    shortcut.TargetPath = exePath;
                    shortcut.WorkingDirectory = Path.GetDirectoryName(exePath) ?? "";
                    shortcut.Description = "EzShare — High-Speed Local LAN File Transfer";
                    shortcut.IconLocation = $"{iconPath},0";
                    shortcut.Save();
                    updated = 1;
                }
            }

            if (!string.IsNullOrWhiteSpace(exePath))
            {
                updated += UpdateMatchingShortcuts(exePath, iconPath, skipPath: Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "EzShare.lnk"));
            }

            RefreshShellIcons();
        }
        catch { }

        return new ShortcutSyncResult
        {
            IconPath = iconPath,
            UpdatedShortcuts = updated,
            IconsDirectory = GetIconsDirectory()
        };
    }

    private static int UpdateMatchingShortcuts(string exePath, string iconPath, string? skipPath = null)
    {
        int count = 0;
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return 0;

        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
        }
        catch
        {
            return 0;
        }

        if (shell == null) return 0;

        var searchDirs = new List<string>();
        void AddIfExists(string? dir)
        {
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                searchDirs.Add(dir!);
        }

        AddIfExists(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        AddIfExists(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
        AddIfExists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Microsoft", "Internet Explorer", "Quick Launch", "User Pinned", "TaskBar"));

        var normalizedExe = NormalizePathSafe(exePath);
        var normalizedSkip = string.IsNullOrWhiteSpace(skipPath) ? "" : NormalizePathSafe(skipPath!);

        foreach (var dir in searchDirs)
        {
            IEnumerable<string> lnkFiles;
            try
            {
                lnkFiles = Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var lnk in lnkFiles)
            {
                try
                {
                    if (!string.IsNullOrEmpty(normalizedSkip) &&
                        string.Equals(NormalizePathSafe(lnk), normalizedSkip, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    dynamic shortcut = shell.CreateShortcut(lnk);
                    string target = shortcut.TargetPath ?? "";
                    if (string.IsNullOrWhiteSpace(target)) continue;

                    var normTarget = NormalizePathSafe(target);
                    bool matches =
                        string.Equals(normTarget, normalizedExe, StringComparison.OrdinalIgnoreCase) ||
                        normTarget.EndsWith("\\EzShare.exe", StringComparison.OrdinalIgnoreCase);

                    if (matches)
                    {
                        var desiredIcon = $"{iconPath},0";
                        if (!string.Equals(shortcut.IconLocation ?? "", desiredIcon, StringComparison.OrdinalIgnoreCase))
                        {
                            shortcut.IconLocation = desiredIcon;
                            shortcut.Save();
                            count++;
                        }
                    }
                }
                catch { }
            }
        }

        return count;
    }

    private static void RefreshShellIcons()
    {
        try
        {
            SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    private static void WriteMultiResIco(string outputPath, ThemePaletteIconSpec spec)
    {
        var frames = new List<(int Size, byte[] PngBytes)>();
        foreach (var sz in IconSizes)
        {
            using var bmp = DrawEzShareBitmap(sz, spec);
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            frames.Add((sz, ms.ToArray()));
        }

        using var fs = File.Create(outputPath);
        using var bw = new BinaryWriter(fs);

        // ICONDIR header
        bw.Write((ushort)0);
        bw.Write((ushort)1);
        bw.Write((ushort)frames.Count);

        int offset = 6 + (16 * frames.Count);
        foreach (var f in frames)
        {
            byte dim = f.Size >= 256 ? (byte)0 : (byte)f.Size;
            bw.Write(dim);
            bw.Write(dim);
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((ushort)1);
            bw.Write((ushort)32);
            bw.Write((uint)f.PngBytes.Length);
            bw.Write((uint)offset);
            offset += f.PngBytes.Length;
        }

        foreach (var f in frames)
        {
            bw.Write(f.PngBytes);
        }
    }

    private static Bitmap DrawEzShareBitmap(int size, ThemePaletteIconSpec spec)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.Clear(System.Drawing.Color.Transparent);

        var bgColor = ParseHex(spec.Bg, "#141413");
        var surfaceColor = ParseHex(spec.Surface, "#1E1E1C");
        var borderColor = ParseHex(spec.Border, "#2E2E2B");
        var primaryColor = ParseHex(spec.Primary, "#FF521B");
        var textColor = ParseHex(spec.Text, "#F4F3EE");

        float s = size;
        float pad = s * 0.04f;
        float w = s - (pad * 2f);
        float radius = s * 0.22f;

        using var outerPath = CreateRoundedRect(pad, pad, w, w, radius);
        using var bgBrush = new SolidBrush(bgColor);
        g.FillPath(bgBrush, outerPath);

        float inPad = s * 0.085f;
        float inW = s - (inPad * 2f);
        float inRadius = s * 0.175f;
        using var innerPath = CreateRoundedRect(inPad, inPad, inW, inW, inRadius);
        using var surfaceBrush = new SolidBrush(surfaceColor);
        g.FillPath(surfaceBrush, innerPath);

        using var borderPen = new System.Drawing.Pen(borderColor, Math.Max(1.0f, s * 0.025f));
        g.DrawPath(borderPen, outerPath);

        float scale = s / 108.0f;
        float strokeW = Math.Max(1.6f, 8.2f * scale);

        // Lowercase geometric 'e' in theme primary accent
        using var ePen = new System.Drawing.Pen(primaryColor, strokeW)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        using var ePath = new GraphicsPath();
        float ex = 32.5f * scale;
        float ey = 56.5f * scale;
        float erx = 14.0f * scale;
        float ery = 15.0f * scale;
        ePath.AddLine(ex - erx, ey, ex + erx, ey);
        ePath.AddArc(ex - erx, ey - ery, erx * 2f, ery * 2f, 0f, -320f);
        g.DrawPath(ePen, ePath);

        // Uppercase geometric 'Z' in theme text color
        using var zPen = new System.Drawing.Pen(textColor, strokeW)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        var zPts = new[]
        {
            new PointF(56.0f * scale, 36.5f * scale),
            new PointF(83.5f * scale, 36.5f * scale),
            new PointF(56.0f * scale, 71.5f * scale),
            new PointF(84.0f * scale, 71.5f * scale)
        };
        g.DrawLines(zPen, zPts);

        return bmp;
    }

    private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        float d = r * 2f;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static System.Drawing.Color ParseHex(string? hex, string fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
                return ColorTranslator.FromHtml(hex!.Trim());
        }
        catch { }
        return ColorTranslator.FromHtml(fallback);
    }

    private static string SanitizeId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return "obsidian-vermilion";
        var clean = id!.Trim().ToLowerInvariant();
        foreach (var c in Path.GetInvalidFileNameChars())
        {
            clean = clean.Replace(c, '-');
        }
        return clean;
    }

    private static string NormalizePathSafe(string path)
    {
        try { return Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))); }
        catch { return path.Trim().Trim('"'); }
    }
}
