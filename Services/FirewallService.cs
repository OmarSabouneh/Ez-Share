using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace EzShare.Services;

public class FirewallStatusInfo
{
    [JsonPropertyName("isConfigured")]
    public bool IsConfigured { get; set; }

    [JsonPropertyName("discoveryRuleActive")]
    public bool DiscoveryRuleActive { get; set; }

    [JsonPropertyName("transferRuleActive")]
    public bool TransferRuleActive { get; set; }

    [JsonPropertyName("hasBlockingRule")]
    public bool HasBlockingRule { get; set; }

    [JsonPropertyName("isElevated")]
    public bool IsElevated { get; set; }

    [JsonPropertyName("executablePath")]
    public string ExecutablePath { get; set; } = "";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

public static class FirewallService
{
    public const string DiscoveryRuleName = "EzShare - LAN Discovery (UDP 53317)";
    public const string TransferRuleName = "EzShare - LAN File Transfer (TCP 53318-53327)";
    public const string ConfigureFirewallArg = "--configure-firewall";

    private const int NetFwIpProtocolTcp = 6;
    private const int NetFwIpProtocolUdp = 17;
    private const int NetFwRuleDirIn = 1;
    private const int NetFwActionBlock = 0;
    private const int NetFwActionAllow = 1;
    // Domain (1) | Private (2) | Public (4) — scoped strictly to LocalSubnet via RemoteAddresses
    private const int NetFwProfilesAllLan = 1 | 2 | 4;

    public static string GetCurrentExecutablePath()
    {
        var exePath = "";
        try
        {
            exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";
        }
        catch { }

        if (string.IsNullOrWhiteSpace(exePath))
        {
            exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
        }
        return NormalizePath(exePath);
    }

    public static bool IsRunningAsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static FirewallStatusInfo GetFirewallStatus()
    {
        var exePath = GetCurrentExecutablePath();
        var status = new FirewallStatusInfo
        {
            ExecutablePath = exePath,
            IsElevated = IsRunningAsAdministrator()
        };

        if (string.IsNullOrWhiteSpace(exePath))
        {
            status.Message = "Could not resolve executable path.";
            return status;
        }

        try
        {
            var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (policyType != null)
            {
                dynamic? policy = Activator.CreateInstance(policyType);
                if (policy != null)
                {
                    foreach (dynamic rule in policy.Rules)
                    {
                        try
                        {
                            string ruleName = rule.Name ?? "";
                            bool enabled = rule.Enabled;
                            int direction = rule.Direction;
                            int action = rule.Action;
                            string appName = NormalizePath(rule.ApplicationName ?? "");

                            if (!enabled || direction != NetFwRuleDirIn)
                                continue;

                            bool sameExe = !string.IsNullOrEmpty(appName) &&
                                           string.Equals(appName, exePath, StringComparison.OrdinalIgnoreCase);

                            bool isPortWideOrSameExe = string.IsNullOrEmpty(appName) || sameExe;

                            if (sameExe && action == NetFwActionBlock)
                            {
                                status.HasBlockingRule = true;
                            }

                            if (action == NetFwActionAllow && isPortWideOrSameExe)
                            {
                                if (string.Equals(ruleName, DiscoveryRuleName, StringComparison.OrdinalIgnoreCase))
                                {
                                    status.DiscoveryRuleActive = true;
                                }
                                else if (string.Equals(ruleName, TransferRuleName, StringComparison.OrdinalIgnoreCase))
                                {
                                    status.TransferRuleActive = true;
                                }
                            }
                        }
                        catch { }
                    }

                    status.IsConfigured = status.DiscoveryRuleActive && status.TransferRuleActive && !status.HasBlockingRule;
                    status.Message = BuildStatusMessage(status);
                    return status;
                }
            }
        }
        catch { }

        // Fallback check using netsh if COM query was unavailable
        try
        {
            bool hasDisc = CheckRuleWithNetsh(DiscoveryRuleName, exePath);
            bool hasTrans = CheckRuleWithNetsh(TransferRuleName, exePath);
            status.DiscoveryRuleActive = hasDisc;
            status.TransferRuleActive = hasTrans;
            status.IsConfigured = hasDisc && hasTrans;
            status.Message = BuildStatusMessage(status);
        }
        catch
        {
            status.Message = "Unable to inspect Windows Firewall status.";
        }

        return status;
    }

    public static bool ConfigureFirewallRules(string? targetExePath = null)
    {
        var exePath = NormalizePath(string.IsNullOrWhiteSpace(targetExePath) ? GetCurrentExecutablePath() : targetExePath!);
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        // Try COM API first (fastest, cleanly removes conflicting Windows Defender block rules for this exe)
        if (TryConfigureViaCom(exePath))
            return true;

        // Fallback to netsh advfirewall
        return TryConfigureViaNetsh(exePath);
    }

    public static async Task<(bool Success, FirewallStatusInfo Status, string Error)> EnsureFirewallRulesAsync()
    {
        var current = GetFirewallStatus();
        if (current.IsConfigured)
        {
            return (true, current, "");
        }

        // If already elevated, apply directly with zero prompts
        if (IsRunningAsAdministrator())
        {
            var ok = ConfigureFirewallRules(current.ExecutablePath);
            var updated = GetFirewallStatus();
            return (ok && updated.IsConfigured, updated, ok ? "" : "Failed to apply Windows Firewall rules.");
        }

        // Otherwise invoke a short-lived elevated instance of EzShare.exe --configure-firewall
        try
        {
            var exePath = GetCurrentExecutablePath();
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                return (false, current, "Executable path not found.");
            }

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = ConfigureFirewallArg,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return (false, current, "Failed to launch firewall configuration helper.");
            }

            await Task.Run(() => proc.WaitForExit());
            var updated = GetFirewallStatus();
            bool ok = proc.ExitCode == 0 && updated.IsConfigured;
            return (ok, updated, ok ? "" : "Windows Firewall rules could not be verified.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: user clicked "No" on UAC prompt
            return (false, GetFirewallStatus(), "Administrator permission was cancelled.");
        }
        catch (Exception ex)
        {
            return (false, GetFirewallStatus(), ex.Message);
        }
    }

    private static bool TryConfigureViaCom(string exePath)
    {
        try
        {
            var policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            var ruleType = Type.GetTypeFromProgID("HNetCfg.FWRule");
            if (policyType == null || ruleType == null)
                return false;

            dynamic? policy = Activator.CreateInstance(policyType);
            if (policy == null)
                return false;

            // 1. Collect stale EzShare rules and any conflicting inbound Block rules for this exe
            var rulesToRemove = new List<string>();
            foreach (dynamic rule in policy.Rules)
            {
                try
                {
                    string name = rule.Name ?? "";
                    int direction = rule.Direction;
                    int action = rule.Action;
                    string appName = NormalizePath(rule.ApplicationName ?? "");

                    bool isOurNamedRule =
                        string.Equals(name, DiscoveryRuleName, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(name, TransferRuleName, StringComparison.OrdinalIgnoreCase);

                    bool isBlockingOurExe =
                        direction == NetFwRuleDirIn &&
                        action == NetFwActionBlock &&
                        !string.IsNullOrEmpty(appName) &&
                        (string.Equals(appName, exePath, StringComparison.OrdinalIgnoreCase) ||
                         appName.EndsWith("\\EzShare.exe", StringComparison.OrdinalIgnoreCase));

                    if (isOurNamedRule || isBlockingOurExe)
                    {
                        if (!string.IsNullOrEmpty(name))
                            rulesToRemove.Add(name);
                    }
                }
                catch { }
            }

            foreach (var name in rulesToRemove)
            {
                try { policy.Rules.Remove(name); } catch { }
            }

            // 2. Add LAN Discovery Rule (UDP 53317, LocalSubnet only — path-independent so updates never re-prompt)
            dynamic discoveryRule = Activator.CreateInstance(ruleType)!;
            discoveryRule.Name = DiscoveryRuleName;
            discoveryRule.Description = "Allows EzShare local network peer discovery on UDP port 53317 (local subnet only).";
            discoveryRule.Protocol = NetFwIpProtocolUdp;
            discoveryRule.LocalPorts = DiscoveryService.DiscoveryPort.ToString();
            discoveryRule.RemoteAddresses = "LocalSubnet";
            discoveryRule.Direction = NetFwRuleDirIn;
            discoveryRule.Action = NetFwActionAllow;
            discoveryRule.Profiles = NetFwProfilesAllLan;
            discoveryRule.Enabled = true;
            policy.Rules.Add(discoveryRule);

            // 3. Add LAN File Transfer Rule (TCP 53318-53327, LocalSubnet only — path-independent so updates never re-prompt)
            dynamic transferRule = Activator.CreateInstance(ruleType)!;
            transferRule.Name = TransferRuleName;
            transferRule.Description = "Allows EzShare direct local network file transfers on TCP ports 53318-53327 (local subnet only).";
            transferRule.Protocol = NetFwIpProtocolTcp;
            transferRule.LocalPorts = $"{TransferServer.DefaultPort}-{TransferServer.DefaultPort + 9}";
            transferRule.RemoteAddresses = "LocalSubnet";
            transferRule.Direction = NetFwRuleDirIn;
            transferRule.Action = NetFwActionAllow;
            transferRule.Profiles = NetFwProfilesAllLan;
            transferRule.Enabled = true;
            policy.Rules.Add(transferRule);

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryConfigureViaNetsh(string exePath)
    {
        try
        {
            RunNetsh($"advfirewall firewall delete rule name=\"{DiscoveryRuleName}\"");
            RunNetsh($"advfirewall firewall delete rule name=\"{TransferRuleName}\"");

            bool r1 = RunNetsh(
                $"advfirewall firewall add rule name=\"{DiscoveryRuleName}\" dir=in action=allow " +
                $"protocol=UDP localport={DiscoveryService.DiscoveryPort} remoteip=localsubnet " +
                $"profile=domain,private,public enable=yes");

            bool r2 = RunNetsh(
                $"advfirewall firewall add rule name=\"{TransferRuleName}\" dir=in action=allow " +
                $"protocol=TCP localport={TransferServer.DefaultPort}-{TransferServer.DefaultPort + 9} remoteip=localsubnet " +
                $"profile=domain,private,public enable=yes");

            return r1 && r2;
        }
        catch
        {
            return false;
        }
    }

    private static bool CheckRuleWithNetsh(string ruleName, string exePath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = $"advfirewall firewall show rule name=\"{ruleName}\" verbose",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);

            return proc.ExitCode == 0 &&
                   output.IndexOf("Allow", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool RunNetsh(string arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "netsh",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var proc = Process.Start(psi);
        if (proc == null) return false;
        proc.WaitForExit(5000);
        return proc.ExitCode == 0;
    }

    private static string BuildStatusMessage(FirewallStatusInfo status)
    {
        if (status.IsConfigured)
            return "Local subnet firewall exceptions active (UDP 53317 & TCP 53318-53327).";
        if (status.HasBlockingRule)
            return "Windows Firewall has a rule blocking EzShare. Click Allow Firewall to repair.";
        return "Local transfer firewall exception is not configured yet.";
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            return Path.GetFullPath(expanded);
        }
        catch
        {
            return path.Trim().Trim('"');
        }
    }
}
