using System;
using Avalonia;
using VPSManager.Utilities;

namespace DownloadTools;

sealed class Program
{
    private const string AppMutexName = @"Local\DownloadTools_SingleInstance_Mutex_5f31c8";

    [STAThread]
    public static void Main(string[] args)
    {
        Logger.FileName = "download-tools.log";
        SingleInstance.Run(AppMutexName, "Download Tools", args,
            () => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args));
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
