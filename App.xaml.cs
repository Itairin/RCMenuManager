using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using RCMenuManager.Core.Discovery;
using RCMenuManager.Core.Management;
using RCMenuManager.Infrastructure.Platform;
using RCMenuManager.Infrastructure.Registry;
using RCMenuManager.Infrastructure.Shell;
using RCMenuManager.Infrastructure.Storage;
using RCMenuManager.UI.ViewModels;
using RCMenuManager.UI.Views;

namespace RCMenuManager;

public partial class App : Application
{
    private SingleInstanceGuard? _singleInstance;
    public IServiceProvider Services { get; private set; } = default!;

    private static readonly string CrashLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RCMenuManager", "crash.log");

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ReportCrash(e.ExceptionObject as Exception, showDialog: false);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        _singleInstance = new SingleInstanceGuard();
        if (!_singleInstance.TryAcquire(e.Args))
        {
            Shutdown();
            return;
        }

        base.OnStartup(e);

        var services = new ServiceCollection();
        // Infrastructure
        services.AddSingleton<IRegistryStore>(_ => new Win32RegistryStore(UacService.IsAdministrator));
        services.AddSingleton<IBackupManager>(sp => new BackupManager(sp.GetRequiredService<IRegistryStore>()));
        services.AddSingleton<IAuditLogStore>(_ => new AuditLogStore());
        services.AddSingleton<ISettingsStore>(_ => new SettingsStore());
        services.AddSingleton<PendingElevationStore>();
        services.AddSingleton<IShellMenuInspector>(_ => ShellMenuInspector.Instance);
        services.AddSingleton<IconExtractor>();
        services.AddSingleton<FileDropAnalyzer>();
        services.AddSingleton<WinVersionDetector>();

        // Core
        services.AddSingleton<ClassicVerbScanner>();
        services.AddSingleton<ShellExtensionScanner>();
        services.AddSingleton<PackagedAppScanner>();
        services.AddSingleton<ShellNewScanner>();
        services.AddSingleton<SendToScanner>();
        services.AddSingleton<WriteTransactionService>(sp => new WriteTransactionService(
            sp.GetRequiredService<IRegistryStore>(),
            sp.GetRequiredService<IBackupManager>(),
            sp.GetRequiredService<IAuditLogStore>(),
            UacService.IsAdministrator));
        services.AddSingleton<MenuMutationService>();
        services.AddSingleton<Win11MenuManager>();
        services.AddSingleton<PresetManager>();
        services.AddSingleton<EntryOriginClassifier>(sp => new EntryOriginClassifier(
            sp.GetRequiredService<IRegistryStore>(),
            sp.GetRequiredService<IAuditLogStore>(),
            () => sp.GetRequiredService<PresetManager>().Load().Presets));
        services.AddSingleton<MenuReconciler>();

        // UI
        services.AddSingleton<MainShellViewModel>();
        services.AddSingleton<MainWindow>();

        Services = services.BuildServiceProvider();

        var vm = Services.GetRequiredService<MainShellViewModel>();
        var scopeArg = e.Args.FirstOrDefault(a => a.StartsWith("--scope=", StringComparison.OrdinalIgnoreCase));
        if (scopeArg is not null)
            vm.ApplyStartupScope(scopeArg["--scope=".Length..]);

        var window = Services.GetRequiredService<MainWindow>();
        window.DataContext = vm;
        window.Show();

        if (e.Args.Any(a => string.Equals(a, "--resume", StringComparison.OrdinalIgnoreCase)))
        {
            window.Dispatcher.BeginInvoke(new Action(() => _ = vm.RunPendingActionAsync()));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ReportCrash(e.Exception, showDialog: true);
        e.Handled = true;
    }

    private static void ReportCrash(Exception? ex, bool showDialog)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CrashLogPath)!);
            File.AppendAllText(CrashLogPath,
                $"[{DateTime.Now:O}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Ignore crash-log I/O errors.
        }

        if (showDialog && ex is not null)
        {
            MessageBox.Show(
                $"发生未处理异常：{ex.Message}\n\n详细信息已写入：\n{CrashLogPath}",
                "RCMenuManager 错误",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
