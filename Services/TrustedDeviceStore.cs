using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EzShare.Services;

public class TrustedDevice
{
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = "";

    [JsonPropertyName("deviceName")]
    public string DeviceName { get; set; } = "";

    [JsonPropertyName("os")]
    public string Os { get; set; } = "windows";

    [JsonPropertyName("trustToken")]
    public string TrustToken { get; set; } = "";

    [JsonPropertyName("pairedAtUtc")]
    public string PairedAtUtc { get; set; } = "";

    [JsonPropertyName("lastUsedUtc")]
    public string LastUsedUtc { get; set; } = "";
}

public class TrustedDevicePublicInfo
{
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = "";

    [JsonPropertyName("deviceName")]
    public string DeviceName { get; set; } = "";

    [JsonPropertyName("os")]
    public string Os { get; set; } = "windows";

    [JsonPropertyName("pairedAtUtc")]
    public string PairedAtUtc { get; set; } = "";

    [JsonPropertyName("lastUsedUtc")]
    public string LastUsedUtc { get; set; } = "";
}

public class TrustedDeviceStore
{
    private readonly object _lock = new();
    private readonly string _storePath;
    private List<TrustedDevice> _devices = new();

    public event Action<List<TrustedDevicePublicInfo>>? DevicesChanged;

    public TrustedDeviceStore()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShare");
        if (!Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }
        _storePath = Path.Combine(dir, "trusted_devices.json");
        Load();
    }

    public static string GenerateTrustToken()
    {
        var bytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(bytes);
        }
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            sb.Append(b.ToString("x2"));
        }
        return sb.ToString();
    }

    public List<TrustedDevicePublicInfo> GetAllPublic()
    {
        lock (_lock)
        {
            return _devices
                .OrderByDescending(d => d.LastUsedUtc, StringComparer.Ordinal)
                .Select(ToPublic)
                .ToList();
        }
    }

    public TrustedDevice? GetById(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;
        lock (_lock)
        {
            return _devices.FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        }
    }

    public bool IsTrusted(string? deviceId)
    {
        return GetById(deviceId) != null;
    }

    public bool ValidateToken(string? deviceId, string? token, string? updatedName = null, string? updatedOs = null)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(token))
            return false;

        List<TrustedDevicePublicInfo>? snapshot = null;
        bool valid = false;

        lock (_lock)
        {
            var dev = _devices.FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            if (dev != null && ConstantTimeEquals(dev.TrustToken, token!.Trim()))
            {
                valid = true;
                dev.LastUsedUtc = DateTime.UtcNow.ToString("o");
                if (!string.IsNullOrWhiteSpace(updatedName))
                    dev.DeviceName = updatedName!;
                if (!string.IsNullOrWhiteSpace(updatedOs))
                    dev.Os = updatedOs!;
                SaveLocked();
                snapshot = _devices.OrderByDescending(d => d.LastUsedUtc, StringComparer.Ordinal).Select(ToPublic).ToList();
            }
        }

        if (snapshot != null)
        {
            DevicesChanged?.Invoke(snapshot);
        }

        return valid;
    }

    public void AddOrUpdate(string deviceId, string deviceName, string os, string trustToken)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(trustToken))
            return;

        List<TrustedDevicePublicInfo> snapshot;
        var now = DateTime.UtcNow.ToString("o");

        lock (_lock)
        {
            var existing = _devices.FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.DeviceName = string.IsNullOrWhiteSpace(deviceName) ? existing.DeviceName : deviceName;
                existing.Os = string.IsNullOrWhiteSpace(os) ? existing.Os : os;
                existing.TrustToken = trustToken;
                existing.LastUsedUtc = now;
            }
            else
            {
                _devices.Add(new TrustedDevice
                {
                    DeviceId = deviceId,
                    DeviceName = string.IsNullOrWhiteSpace(deviceName) ? "Device" : deviceName,
                    Os = string.IsNullOrWhiteSpace(os) ? "windows" : os,
                    TrustToken = trustToken,
                    PairedAtUtc = now,
                    LastUsedUtc = now
                });
            }

            SaveLocked();
            snapshot = _devices.OrderByDescending(d => d.LastUsedUtc, StringComparer.Ordinal).Select(ToPublic).ToList();
        }

        DevicesChanged?.Invoke(snapshot);
    }

    public void TouchLastUsed(string? deviceId, string? updatedName = null)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;

        List<TrustedDevicePublicInfo>? snapshot = null;
        lock (_lock)
        {
            var existing = _devices.FirstOrDefault(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.LastUsedUtc = DateTime.UtcNow.ToString("o");
                if (!string.IsNullOrWhiteSpace(updatedName))
                    existing.DeviceName = updatedName!;
                SaveLocked();
                snapshot = _devices.OrderByDescending(d => d.LastUsedUtc, StringComparer.Ordinal).Select(ToPublic).ToList();
            }
        }

        if (snapshot != null)
        {
            DevicesChanged?.Invoke(snapshot);
        }
    }

    public bool Remove(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;

        List<TrustedDevicePublicInfo>? snapshot = null;
        bool removed;

        lock (_lock)
        {
            int count = _devices.RemoveAll(d => string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            removed = count > 0;
            if (removed)
            {
                SaveLocked();
                snapshot = _devices.OrderByDescending(d => d.LastUsedUtc, StringComparer.Ordinal).Select(ToPublic).ToList();
            }
        }

        if (snapshot != null)
        {
            DevicesChanged?.Invoke(snapshot);
        }

        return removed;
    }

    public void ClearAll()
    {
        lock (_lock)
        {
            _devices.Clear();
            SaveLocked();
        }
        DevicesChanged?.Invoke(new List<TrustedDevicePublicInfo>());
    }

    private void Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(_storePath))
                {
                    var json = File.ReadAllText(_storePath);
                    var loaded = JsonSerializer.Deserialize<List<TrustedDevice>>(json);
                    if (loaded != null)
                    {
                        _devices = loaded
                            .Where(d => !string.IsNullOrWhiteSpace(d.DeviceId) && !string.IsNullOrWhiteSpace(d.TrustToken))
                            .ToList();
                    }
                }
            }
            catch
            {
                _devices = new List<TrustedDevice>();
            }
        }
    }

    private void SaveLocked()
    {
        try
        {
            var json = JsonSerializer.Serialize(_devices, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(_storePath, json);
        }
        catch { }
    }

    private static TrustedDevicePublicInfo ToPublic(TrustedDevice d) => new()
    {
        DeviceId = d.DeviceId,
        DeviceName = d.DeviceName,
        Os = d.Os,
        PairedAtUtc = d.PairedAtUtc,
        LastUsedUtc = d.LastUsedUtc
    };

    private static bool ConstantTimeEquals(string a, string b)
    {
        if (a == null || b == null || a.Length != b.Length)
            return false;

        int diff = 0;
        for (int i = 0; i < a.Length; i++)
        {
            diff |= a[i] ^ b[i];
        }
        return diff == 0;
    }
}
