using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using VPSManager.Services;

namespace VPSManager.ViewModels;

/// <summary>Hai tùy chọn chạy ngầm và khởi động cùng Windows ở trang Tổng quan.</summary>
public partial class BackgroundViewModel : ViewModelBase
{
    private readonly bool _isLoaded;
    private bool _isReverting;

    [ObservableProperty] private bool _runInBackground;
    [ObservableProperty] private bool _startWithWindows;
    [ObservableProperty] private bool _isChanging;

    public BackgroundViewModel()
    {
        var settings = SettingsService.Instance.Settings;
        RunInBackground = settings.RunInBackground;
        StartWithWindows = settings.StartWithWindows;
        _isLoaded = true;
    }

    /// <summary>Gọi mỗi lần mở ứng dụng: tạo lại tác vụ phòng khi thư mục ứng dụng đã bị chuyển chỗ.</summary>
    public async Task RefreshStartupTaskAsync()
    {
        if (StartWithWindows && AdminService.Instance.IsRunningAsAdmin()) await StartupService.EnableAsync();
    }

    partial void OnRunInBackgroundChanged(bool value)
    {
        if (!_isLoaded) return;
        SettingsService.Instance.Settings.RunInBackground = value;
        SettingsService.Instance.SaveSettings();
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_isLoaded && !_isReverting) _ = ApplyStartupAsync(value);
    }

    private async Task ApplyStartupAsync(bool enable)
    {
        IsChanging = true;
        bool success = enable ? await StartupService.EnableAsync() : await StartupService.DisableAsync();
        IsChanging = false;

        ActivityService.Instance.Add(ActivityService.System, (enable, success) switch
        {
            (true, true) => "Đã bật khởi động cùng Windows",
            (false, true) => "Đã tắt khởi động cùng Windows",
            _ => "Khởi động cùng Windows: cần quyền Admin"
        }, success);

        if (success)
        {
            SettingsService.Instance.Settings.StartWithWindows = enable;
            SettingsService.Instance.SaveSettings();
            return;
        }
        _isReverting = true;
        StartWithWindows = !enable;
        _isReverting = false;
    }
}
