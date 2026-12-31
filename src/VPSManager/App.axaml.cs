using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using VPSManager.Services;
using VPSManager.Utilities;
using VPSManager.ViewModels;
using VPSManager.Views;

namespace VPSManager;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindowViewModel? _viewModel;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            // Đóng cửa sổ không có nghĩa là thoát, xem OnWindowClosing
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            CleanupService.EnsureSessionTempExists();
            _viewModel = new MainWindowViewModel();

            CreateTrayIcon();
            SingleInstance.ShowRequested += () => Dispatcher.UIThread.Post(ShowMainWindow);

            if (desktop.Args?.Contains(StartupService.BackgroundArgument) == true) _viewModel.VpsTab.SetWindowVisible(false);
            else ShowMainWindow();

            _ = _viewModel.VpsTab.Background.RefreshStartupTaskAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void CreateTrayIcon()
    {
        var open = new NativeMenuItem("Mở VPS Manager");
        open.Click += (_, _) => ShowMainWindow();
        var exit = new NativeMenuItem("Thoát hẳn");
        exit.Click += (_, _) => _desktop?.Shutdown();

        using var iconStream = AssetLoader.Open(new Uri("avares://VPSManager/Assets/app-logo.ico"));
        var tray = new TrayIcon
        {
            Icon = new WindowIcon(iconStream),
            ToolTipText = "VPS Manager đang bảo vệ VPS",
            Menu = new NativeMenu { open, new NativeMenuItemSeparator(), exit }
        };
        tray.Clicked += (_, _) => ShowMainWindow();
        TrayIcon.SetIcons(this, [tray]);
    }

    private void ShowMainWindow()
    {
        if (_desktop == null || _viewModel == null) return;

        // Chạy ngầm từ lúc khởi động thì chưa tạo cửa sổ, nhờ vậy đỡ tốn RAM
        if (_desktop.MainWindow is not { } window)
        {
            window = new MainWindow { DataContext = _viewModel };
            window.Closing += OnWindowClosing;
            _desktop.MainWindow = window;
        }

        _viewModel.VpsTab.SetWindowVisible(true);
        window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        // Windows đang tắt máy hoặc ứng dụng đang thoát thì không được cản
        if (e.CloseReason != WindowCloseReason.WindowClosing || sender is not MainWindow window) return;

        e.Cancel = true;
        if (!SettingsService.Instance.Settings.RunInBackground)
        {
            _desktop?.Shutdown();
            return;
        }

        window.Hide();
        _viewModel?.VpsTab.SetWindowVisible(false);
    }
}
