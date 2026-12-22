using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace EzShare.Services;

public class UpdateStatusInfo
{
    [JsonPropertyName("state")]
    public string State { get; set; } = "idle"; // idle | checking | available | downloading | ready | up_to_date | error

    [JsonPropertyName("currentVersion")]
    public string CurrentVersion { get; set; } = "";

    [JsonPropertyName("latestVersion")]
    public string LatestVersion { get; set; } = "";

    [JsonPropertyName("releaseName")]
    public string ReleaseName { get; set; } = "";

    [JsonPropertyName("releaseNotes")]
    public string ReleaseNotes { get; set; } = "";

    [JsonPropertyName("releaseUrl")]
    public string ReleaseUrl { get; set; } = "";

    [JsonPropertyName("downloadUrl")]
    public string DownloadUrl { get; set; } = "";

    [JsonPropertyName("assetName")]
    public string AssetName { get; set; } = "";

    [JsonPropertyName("assetSize")]
    public long AssetSize { get; set; }

    [JsonPropertyName("downloadPercent")]
    public int DownloadPercent { get; set; }

    [JsonPropertyName("autoUpdateEnabled")]
    public bool AutoUpdateEnabled { get; set; } = true;

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

public class UpdateService : IDisposable
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/OmarSabouneh/Ez-Share/releases/latest";

    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _opLock = new(1, 1);
    private string? _stagedExtractDir;
    private UpdateStatusInfo _currentStatus;

    public event Action<UpdateStatusInfo>? StatusChanged;

    public bool AutoUpdateEnabled
    {
        get => _currentStatus.AutoUpdateEnabled;
        set
        {
            _currentStatus.AutoUpdateEnabled = value;
            EmitStatus();
        }
    }

    public UpdateService(bool autoUpdateEnabled = true)
    {
        try
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }
        catch { }

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };
        _httpClient.DefaultRequestHeaders.Add("User-Agent", $"EzShare-Windows/{GetCurrentVersionString()}");
        _httpClient.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");

        _currentStatus = new UpdateStatusInfo
        {
            State = "idle",
            CurrentVersion = GetCurrentVersionString(),
            AutoUpdateEnabled = autoUpdateEnabled
        };
    }

    public static Version GetCurrentVersion()
    {
        var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(2, 1, 0, 0);
        return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    public static string GetCurrentVersionString()
    {
        var v = GetCurrentVersion();
        return $"{v.Major}.{v.Minor}.{v.Build}";
    }

    public UpdateStatusInfo GetStatus() => CloneStatus(_currentStatus);

    public async Task<UpdateStatusInfo> CheckForUpdatesAsync(bool autoDownloadIfAvailable = false)
    {
        await _opLock.WaitAsync();
        try
        {
            _currentStatus.CurrentVersion = GetCurrentVersionString();
            _currentStatus.State = "checking";
            _currentStatus.Message = "Checking GitHub for updates...";
            EmitStatus();

            using var resp = await _httpClient.GetAsync(LatestReleaseApiUrl);
            if (!resp.IsSuccessStatusCode)
            {
                _currentStatus.State = "error";
                _currentStatus.Message = $"GitHub update check failed (HTTP {(int)resp.StatusCode}).";
                EmitStatus();
                return GetStatus();
            }

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? "") : "";
            var releaseName = root.TryGetProperty("name", out var nameEl) ? (nameEl.GetString() ?? tagName) : tagName;
            var releaseNotes = root.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? "") : "";
            var releaseUrl = root.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? "") : "";

            var latestVersion = ParseVersion(tagName);
            var currentVersion = GetCurrentVersion();

            if (latestVersion == null)
            {
                _currentStatus.State = "up_to_date";
                _currentStatus.Message = "You are on the latest version.";
                EmitStatus();
                return GetStatus();
            }

            _currentStatus.LatestVersion = $"{latestVersion.Major}.{latestVersion.Minor}.{latestVersion.Build}";
            _currentStatus.ReleaseName = releaseName;
            _currentStatus.ReleaseNotes = releaseNotes;
            _currentStatus.ReleaseUrl = releaseUrl;

            if (latestVersion <= currentVersion)
            {
                _currentStatus.State = "up_to_date";
                _currentStatus.Message = $"EzShare v{GetCurrentVersionString()} is up to date.";
                EmitStatus();
                return GetStatus();
            }

            // Locate Windows x64 zip asset
            string downloadUrl = "";
            string assetName = "";
            long assetSize = 0;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                        name.IndexOf("windows", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        assetName = name;
                        downloadUrl = asset.TryGetProperty("browser_download_url", out var dEl) ? (dEl.GetString() ?? "") : "";
                        assetSize = asset.TryGetProperty("size", out var sEl) ? sEl.GetInt64() : 0;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(downloadUrl))
            {
                _currentStatus.State = "error";
                _currentStatus.Message = $"Version {_currentStatus.LatestVersion} found, but no Windows download package was attached.";
                EmitStatus();
                return GetStatus();
            }

            _currentStatus.DownloadUrl = downloadUrl;
            _currentStatus.AssetName = assetName;
            _currentStatus.AssetSize = assetSize;
            _currentStatus.State = "available";
            _currentStatus.Message = $"EzShare v{_currentStatus.LatestVersion} is available!";
            EmitStatus();

            if (autoDownloadIfAvailable && _currentStatus.AutoUpdateEnabled)
            {
                await DownloadAndStageLockedAsync();
            }

            return GetStatus();
        }
        catch (Exception ex)
        {
            _currentStatus.State = "error";
            _currentStatus.Message = $"Update check failed: {ex.Message}";
            EmitStatus();
            return GetStatus();
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<UpdateStatusInfo> DownloadUpdateAsync()
    {
        await _opLock.WaitAsync();
        try
        {
            await DownloadAndStageLockedAsync();
            return GetStatus();
        }
        finally
        {
            _opLock.Release();
        }
    }

    private async Task DownloadAndStageLockedAsync()
    {
        if (string.IsNullOrWhiteSpace(_currentStatus.DownloadUrl))
            return;

        try
        {
            _currentStatus.State = "downloading";
            _currentStatus.DownloadPercent = 0;
            _currentStatus.Message = $"Downloading EzShare v{_currentStatus.LatestVersion}...";
            EmitStatus();

            var updateRoot = Path.Combine(Path.GetTempPath(), "EzShareUpdate", _currentStatus.LatestVersion);
            if (Directory.Exists(updateRoot))
            {
                try { Directory.Delete(updateRoot, true); } catch { }
            }
            Directory.CreateDirectory(updateRoot);

            var zipPath = Path.Combine(updateRoot, "update.zip");
            var extractDir = Path.Combine(updateRoot, "extracted");

            using (var resp = await _httpClient.GetAsync(_currentStatus.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                var totalBytes = resp.Content.Headers.ContentLength ?? _currentStatus.AssetSize;

                using (var httpStream = await resp.Content.ReadAsStreamAsync())
                using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    long downloaded = 0;
                    int lastPct = -1;
                    int read;

                    while ((read = await httpStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await fs.WriteAsync(buffer, 0, read);
                        downloaded += read;

                        if (totalBytes > 0)
                        {
                            int pct = (int)Math.Min(100, (downloaded * 100) / totalBytes);
                            if (pct != lastPct && (pct == 100 || pct - lastPct >= 5))
                            {
                                lastPct = pct;
                                _currentStatus.DownloadPercent = pct;
                                EmitStatus();
                            }
                        }
                    }
                }
            }

            ZipFile.ExtractToDirectory(zipPath, extractDir);

            // Handle both flat zip layout and single nested folder zip layout
            var payloadDir = ResolveExtractedPayloadDir(extractDir);
            if (payloadDir == null || !File.Exists(Path.Combine(payloadDir, "EzShare.exe")))
            {
                _currentStatus.State = "error";
                _currentStatus.Message = "Downloaded update package is missing EzShare.exe.";
                EmitStatus();
                return;
            }

            _stagedExtractDir = payloadDir;
            _currentStatus.State = "ready";
            _currentStatus.DownloadPercent = 100;
            _currentStatus.Message = $"EzShare v{_currentStatus.LatestVersion} is ready to install.";
            EmitStatus();
        }
        catch (Exception ex)
        {
            _currentStatus.State = "error";
            _currentStatus.Message = $"Failed to download update: {ex.Message}";
            EmitStatus();
        }
    }

    public bool ApplyStagedUpdateAndRestart()
    {
        if (string.IsNullOrWhiteSpace(_stagedExtractDir) || !Directory.Exists(_stagedExtractDir))
            return false;

        try
        {
            var installDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            var exePath = Path.Combine(installDir, "EzShare.exe");
            var currentPid = Process.GetCurrentProcess().Id;
            var updateTempRoot = Path.Combine(Path.GetTempPath(), "EzShareUpdate");
            var scriptPath = Path.Combine(updateTempRoot, "apply_update.cmd");

            var script = new StringBuilder();
            script.AppendLine("@echo off");
            script.AppendLine("setlocal enabledelayedexpansion");
            script.AppendLine($"set \"PID={currentPid}\"");
            script.AppendLine($"set \"SRC={_stagedExtractDir}\"");
            script.AppendLine($"set \"DST={installDir}\"");
            script.AppendLine($"set \"EXE={exePath}\"");
            script.AppendLine(":waitloop");
            script.AppendLine("tasklist /FI \"PID eq %PID%\" 2>NUL | find /I \"%PID%\" >NUL");
            script.AppendLine("if \"%ERRORLEVEL%\"==\"0\" (");
            script.AppendLine("  ping 127.0.0.1 -n 2 >NUL");
            script.AppendLine("  goto waitloop");
            script.AppendLine(")");
            script.AppendLine("ping 127.0.0.1 -n 2 >NUL");
            script.AppendLine("xcopy \"%SRC%\\*\" \"%DST%\\\" /E /H /C /I /Y >NUL");
            script.AppendLine("start \"\" \"%EXE%\"");
            script.AppendLine($"rmdir /S /Q \"{Path.Combine(updateTempRoot, _currentStatus.LatestVersion)}\" 2>NUL");
            script.AppendLine("del \"%~f0\" 2>NUL");

            File.WriteAllText(scriptPath, script.ToString(), Encoding.ASCII);

            bool needsElevation = !HasWritePermission(installDir);
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{scriptPath}\"\"",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            if (needsElevation)
            {
                psi.Verb = "runas";
            }

            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveExtractedPayloadDir(string extractDir)
    {
        if (File.Exists(Path.Combine(extractDir, "EzShare.exe")))
            return extractDir;

        var subDirs = Directory.GetDirectories(extractDir);
        if (subDirs.Length == 1 && File.Exists(Path.Combine(subDirs[0], "EzShare.exe")))
            return subDirs[0];

        return null;
    }

    private static bool HasWritePermission(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".ezshare_write_test_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static Version? ParseVersion(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned.Substring(1);

        var dash = cleaned.IndexOf('-');
        if (dash > 0) cleaned = cleaned.Substring(0, dash);

        var parts = cleaned.Split('.');
        if (parts.Length < 2) return null;

        if (!int.TryParse(parts[0], out int major)) return null;
        if (!int.TryParse(parts[1], out int minor)) return null;
        int patch = 0;
        if (parts.Length >= 3)
            int.TryParse(parts[2], out patch);

        return new Version(major, minor, patch);
    }

    private void EmitStatus()
    {
        StatusChanged?.Invoke(CloneStatus(_currentStatus));
    }

    private static UpdateStatusInfo CloneStatus(UpdateStatusInfo s) => new()
    {
        State = s.State,
        CurrentVersion = s.CurrentVersion,
        LatestVersion = s.LatestVersion,
        ReleaseName = s.ReleaseName,
        ReleaseNotes = s.ReleaseNotes,
        ReleaseUrl = s.ReleaseUrl,
        DownloadUrl = s.DownloadUrl,
        AssetName = s.AssetName,
        AssetSize = s.AssetSize,
        DownloadPercent = s.DownloadPercent,
        AutoUpdateEnabled = s.AutoUpdateEnabled,
        Message = s.Message
    };

    public void Dispose()
    {
        _httpClient.Dispose();
        _opLock.Dispose();
    }
}
