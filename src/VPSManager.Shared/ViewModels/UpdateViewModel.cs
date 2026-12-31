using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VPSManager.Updates;
using VPSManager.Utilities;

namespace VPSManager.ViewModels;

/// <summary>Trạng thái của ô thông báo cập nhật ở cuối menu, xem UpdateBanner.axaml.</summary>
public partial class UpdateViewModel : ViewModelBase
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);

    private readonly UpdateService _service;
    private readonly Func<bool> _isAppBusy;
    private readonly Action _restart;
    private UpdateManifest? _manifest;

    [ObservableProperty] private bool _isAvailable;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _notes = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private bool _isInstalling;
    [ObservableProperty] private double _progress;

    /// <param name="isAppBusy">Đang có việc không nên ngắt giữa chừng; cập nhật sẽ chờ xong mới khởi động lại.</param>
    /// <param name="restart">Chỉ thay đổi khi kiểm thử.</param>
    public UpdateViewModel(UpdateService service, Func<bool> isAppBusy, Action? restart = null)
    {
        _service = service;
        _isAppBusy = isAppBusy;
        _restart = restart ?? RestartApp;
        _ = WatchAsync();
    }

    private async Task WatchAsync()
    {
        await Task.Run(_service.CleanUp);
        while (true)
        {
            await CheckAsync();
            await Task.Delay(CheckInterval);
        }
    }

    public async Task CheckAsync()
    {
        if (IsInstalling || await _service.CheckAsync() is not { } manifest || IsInstalling) return;

        _manifest = manifest;
        Title = $"Có bản mới {manifest.Version}";
        Notes = manifest.Notes;
        IsAvailable = true;
    }

    private bool CanInstall => !IsInstalling;

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (_manifest is not { } manifest) return;

        IsInstalling = true;
        Progress = 0;
        Notes = manifest.Notes; // Bỏ thông báo lỗi của lần thử trước
        StatusText = "Đang tải";
        var progress = new Progress<double>(value => Progress = value);

        try
        {
            await Task.Run(() => _service.InstallAsync(manifest, progress,
                () => Dispatcher.UIThread.InvokeAsync(WaitUntilIdleAsync)));
        }
        catch (Exception ex)
        {
            Logger.Error("Cập nhật thất bại", ex);
            Notes = DescribeError(ex);
            IsInstalling = false;
            return;
        }

        try
        {
            _restart();
        }
        catch (Exception ex)
        {
            // File đã thay xong, chỉ là không tự mở lại được
            Logger.Error("Không tự mở lại được ứng dụng sau khi cập nhật", ex);
            StatusText = "Xong, hãy tự mở lại ứng dụng";
        }
    }

    private async Task WaitUntilIdleAsync()
    {
        while (_isAppBusy())
        {
            StatusText = "Chờ việc đang chạy xong";
            await Task.Delay(500);
        }
        StatusText = "Đang cài đặt";
    }

    private void RestartApp()
    {
        _service.StartNewVersion();
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    private static string DescribeError(Exception ex) => ex switch
    {
        HttpRequestException => "Không tải được, hãy kiểm tra mạng.",
        UnauthorizedAccessException => "Không có quyền ghi vào thư mục ứng dụng.",
        InvalidDataException or IOException => ex.Message,
        _ => "Cập nhật thất bại, bản cũ vẫn dùng được."
    };
}
