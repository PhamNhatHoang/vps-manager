using System;
using Avalonia;
using VPSManager.Utilities;

namespace VPSManager;

sealed class Program
{
    private const string AppMutexName = @"Local\VPSManager_SingleInstance_Mutex_98a72b";

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called.
    [STAThread]
    public static void Main(string[] args)
        => SingleInstance.Run(AppMutexName, "VPS Manager", args,
            () => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args));

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
