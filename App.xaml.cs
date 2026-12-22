using System;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using EzShare.Services;
using Microsoft.Web.WebView2.Core;

namespace EzShare;

public partial class App : Application
{
    public static Task<CoreWebView2Environment>? PrewarmedWebViewEnvTask { get; private set; }

    public App()
    {
        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Any(a => string.Equals(a, FirewallService.ConfigureFirewallArg, StringComparison.OrdinalIgnoreCase)))
        {
            bool ok = FirewallService.ConfigureFirewallRules();
            Environment.Exit(ok ? 0 : 1);
            return;
        }

        // 1. Enable .NET Multicore JIT profiling for faster subsequent cold launches
        try
        {
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EzShare");
            if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);
            ProfileOptimization.SetProfileRoot(dataDir);
            ProfileOptimization.StartProfile("ezshare_startup.profile");

            // 2. Start WebView2 browser environment initialization immediately in parallel with WPF window construction
            var webViewDir = Path.Combine(dataDir, "WebView2");
            var options = new CoreWebView2EnvironmentOptions(
                "--disable-features=msSmartScreenProtection --disable-background-networking --disable-sync --no-first-run --disable-default-apps");
            PrewarmedWebViewEnvTask = CoreWebView2Environment.CreateAsync(null, webViewDir, options);
        }
        catch { }

        base.OnStartup(e);
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError("DispatcherUnhandledException", e.Exception);
        MessageBox.Show($"An error occurred:\n\n{e.Exception.Message}\n\nStack:\n{e.Exception.StackTrace}", "EzShare Error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            LogError("UnhandledException", ex);
        }
    }

    private static void LogError(string title, Exception ex)
    {
        try
        {
            var logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ezshare_error.log");
            var inner = ex.InnerException != null ? $"\nInner: {ex.InnerException.Message}\n{ex.InnerException.StackTrace}" : "";
            File.AppendAllText(logPath, $"[{DateTime.UtcNow}] {title}: {ex.Message}{inner}\n{ex.StackTrace}\n\n");
        }
        catch { }
    }
}
