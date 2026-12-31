using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VPSManager.Models;
using VPSManager.Services;
using VPSManager.Utilities;

namespace VPSManager.ViewModels;

public class RamIntervalItem
{
    public double Value { get; set; }
    public string Display { get; set; } = string.Empty;
}

public partial class VpsTabViewModel : ViewModelBase, IDisposable
{
    // Cấu hình Polling tài nguyên CPU/RAM
    private readonly Timer _resourceTimer;
    
    // Cấu hình Tự động dọn RAM
    private Timer? _clearRamTimer;
    private DateTime _nextClearTime;
    private readonly Timer _clearRamStatusTimer;

    // Từ mức này trở lên thì vòng tròn chuyển đỏ và hiện nhãn "Cao"
    private const double HighUsage = 85;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCpuHigh))]
    private double _cpuUsage;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRamHigh))]
    private double _ramUsagePercentage;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDiskHigh))]
    private double _diskUsagePercentage;
    public bool IsCpuHigh => CpuUsage >= HighUsage;
    public bool IsRamHigh => RamUsagePercentage >= HighUsage;
    public bool IsDiskHigh => DiskUsagePercentage >= HighUsage;

    [ObservableProperty] private string _ramText = string.Empty;
    [ObservableProperty] private string _diskText = string.Empty;
    [ObservableProperty] private int _rdpPort;
    [ObservableProperty] private string _uptimeText = string.Empty;
    [ObservableProperty] private string _systemTimeText = string.Empty;
    [ObservableProperty] private bool _isOnline = true;

    public string CpuText { get; } = $"{Environment.ProcessorCount} nhân";
    public string DiskTitle { get; } = $"Ổ đĩa {SystemInfoService.SystemDriveName}";
    public string HostName { get; } = Environment.MachineName;
    public string UserName { get; } = Environment.UserName;
    public string TimeZoneText { get; } = FormatTimeZone(TimeZoneInfo.Local);
    public string OsName { get; } = SystemInfoService.OsDisplayName;

    public CleanupViewModel Cleanup { get; init; } = new();
    public BackgroundViewModel Background { get; } = new();
    public ObservableCollection<ActivityItem> Activities => ActivityService.Instance.Items;

    // Các thuộc tính thay đổi thông tin
    [ObservableProperty] private string _newRdpPortText = string.Empty;
    [ObservableProperty] private string _newUsername = string.Empty;
    [ObservableProperty] private string _newPassword = string.Empty;

    // Danh sách tài khoản local phục vụ các Combobox riêng biệt
    [ObservableProperty] private ObservableCollection<string> _usernames = new();
    [ObservableProperty] private string _selectedRenameUsername = string.Empty;
    [ObservableProperty] private string _selectedPasswordUsername = string.Empty;

    // Cấu hình Tự động dọn RAM
    public ObservableCollection<RamIntervalItem> ClearRamIntervals { get; } = new()
    {
        new() { Value = 0, Display = "Tắt" },
        new() { Value = 0.5, Display = "30 giây" },
        new() { Value = 1.0, Display = "1 phút" },
        new() { Value = 5.0, Display = "5 phút" },
        new() { Value = 15.0, Display = "15 phút" },
        new() { Value = 30.0, Display = "30 phút" },
        new() { Value = 60.0, Display = "60 phút" }
    };

    [ObservableProperty] private RamIntervalItem? _selectedIntervalItem;
    [ObservableProperty] private string _clearRamStatus = "Đang tắt";
    private readonly bool _isLoaded;

    public VpsTabViewModel()
    {
        // 1. Polling tài nguyên hệ thống mỗi 1 giây (khớp nhịp với Task Manager)
        _resourceTimer = new Timer(PollSystemResources, null, 0, 1000);

        // 2. Timer cập nhật text countdown cho Clear RAM mỗi giây để đếm giây chính xác hơn cho 30s
        _clearRamStatusTimer = new Timer(UpdateClearRamCountdown, null, 1000, 1000);

        // 3. Tải danh sách user local lên các combobox
        RefreshUsernames();

        // Tải cấu hình từ Settings
        var settings = SettingsService.Instance.Settings;
        if (!settings.ClearRamEnabled)
        {
            SelectedIntervalItem = ClearRamIntervals.FirstOrDefault(x => x.Value == 0) ?? ClearRamIntervals[0];
        }
        else
        {
            double savedInterval = settings.ClearRamIntervalMinutes;
            SelectedIntervalItem = ClearRamIntervals.FirstOrDefault(x => x.Value > 0 && Math.Abs(x.Value - savedInterval) < 0.01) ?? ClearRamIntervals[4];
        }
        _isLoaded = true;
    }

    /// <summary>Khi cửa sổ ẩn thì ngừng đo CPU/RAM và đếm ngược để không tốn CPU. Tự dọn RAM vẫn chạy.</summary>
    public void SetWindowVisible(bool visible)
    {
        int period = visible ? 1000 : Timeout.Infinite;
        _resourceTimer.Change(visible ? 0 : Timeout.Infinite, period);
        _clearRamStatusTimer.Change(visible ? 0 : Timeout.Infinite, period);
    }

    [RelayCommand]
    public void RefreshUsernames()
    {
        try
        {
            var users = UserAccountService.Instance.GetLocalUsers();
            
            // Sao lưu các lựa chọn hiện tại trước khi làm mới
            string currentRenameSel = SelectedRenameUsername;
            string currentPasswordSel = SelectedPasswordUsername;

            Usernames.Clear();
            foreach (var u in users)
            {
                Usernames.Add(u);
            }

            if (Usernames.Count > 0)
            {
                // Khôi phục lựa chọn cho Rename
                if (!string.IsNullOrEmpty(currentRenameSel) && Usernames.Contains(currentRenameSel))
                {
                    SelectedRenameUsername = currentRenameSel;
                }
                else
                {
                    SelectedRenameUsername = GetDefaultUser();
                }

                // Khôi phục lựa chọn cho Password
                if (!string.IsNullOrEmpty(currentPasswordSel) && Usernames.Contains(currentPasswordSel))
                {
                    SelectedPasswordUsername = currentPasswordSel;
                }
                else
                {
                    SelectedPasswordUsername = GetDefaultUser();
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi khi tải danh sách local users", ex);
        }
    }

    private string GetDefaultUser()
    {
        if (Usernames.Contains("Administrator"))
        {
            return "Administrator";
        }
        if (Usernames.Contains(Environment.UserName))
        {
            return Environment.UserName;
        }
        return Usernames.Count > 0 ? Usernames[0] : string.Empty;
    }

    private void PollSystemResources(object? state)
    {
        try
        {
            var info = SystemInfoService.Instance.GetCurrentVpsInfo();
            Dispatcher.UIThread.Post(() =>
            {
                CpuUsage = info.CpuUsagePercentage;
                RamUsagePercentage = info.RamUsagePercentage;
                RamText = $"Trống {info.RamFreeGb:0.0} / {info.RamTotalGb:0.0} GB";
                DiskUsagePercentage = info.DiskUsagePercentage;
                DiskText = $"Trống {info.DiskFreeGb:0} GB";
                RdpPort = info.RdpPort;
                UptimeText = FormatUptime(info.Uptime);
                SystemTimeText = DateTime.Now.ToString("HH:mm:ss");
                IsOnline = info.IsOnline;
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi polling tài nguyên hệ thống", ex);
        }
    }

    private static string FormatTimeZone(TimeZoneInfo zone)
    {
        var offset = zone.GetUtcOffset(DateTime.Now);
        return $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset:hh\\:mm} · {zone.Id}";
    }

    private static string FormatUptime(TimeSpan uptime) => uptime.TotalDays >= 1
        ? $"{(int)uptime.TotalDays} ngày {uptime.Hours} giờ"
        : $"{uptime.Hours} giờ {uptime.Minutes} phút";

    // --- NHÓM CHỨC NĂNG: ĐỔI PORT RDP ---
    [RelayCommand]
    private async Task ChangeRdpPortAsync()
    {
        if (string.IsNullOrWhiteSpace(NewRdpPortText))
        {
            await ShowMessageDialogAsync("Thiếu cổng", "Hãy nhập cổng mới, từ 1025 đến 65535.");
            return;
        }

        if (!int.TryParse(NewRdpPortText, out int port))
        {
            await ShowMessageDialogAsync("Cổng không hợp lệ", "Cổng phải là số từ 1025 đến 65535.");
            return;
        }

        if (!SafePath.IsValidPort(port, out string valError))
        {
            await ShowMessageDialogAsync("Cổng không hợp lệ", valError);
            return;
        }

        bool? confirm = await ShowConfirmDialogAsync("Đổi cổng RDP", $"Đổi cổng RDP sang {port}?\nVPS sẽ khởi động lại ngay sau đó.");
        if (confirm != true) return;

        bool success = RdpService.Instance.SetRdpPort(port, out string error);
        if (success)
        {
            RdpPort = port;
            NewRdpPortText = string.Empty;
            ActivityService.Instance.Add(ActivityService.Account, $"Đổi cổng RDP sang {port}");
            
            // Hiển thị thông báo và tự động restart VPS
            await ShowMessageDialogAsync("Đã đổi cổng RDP", $"Cổng mới: {port}. VPS sẽ khởi động lại ngay bây giờ.");
            
            RestartService.Instance.RestartVps(out _);
        }
        else
        {
            ActivityService.Instance.Add(ActivityService.Account, $"Đổi cổng RDP thất bại: {error}", false);
            await ShowMessageDialogAsync("Chưa đổi được cổng", error);
        }
    }

    // --- NHÓM CHỨC NĂNG: ĐỔI USERNAME ---
    [RelayCommand]
    private async Task ChangeUsernameAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedRenameUsername))
        {
            await ShowMessageDialogAsync("Chưa chọn tài khoản", "Hãy chọn tài khoản cần đổi tên.");
            return;
        }

        if (string.IsNullOrWhiteSpace(NewUsername))
        {
            await ShowMessageDialogAsync("Thiếu tên mới", "Hãy nhập tên đăng nhập mới.");
            return;
        }

        string oldUser = SelectedRenameUsername;
        string targetUser = NewUsername.Trim();

        if (string.Equals(oldUser, targetUser, StringComparison.OrdinalIgnoreCase))
        {
            await ShowMessageDialogAsync("Tên không hợp lệ", "Tên mới trùng với tên hiện tại.");
            return;
        }

        if (!SafePath.IsValidUsername(targetUser, out string valError))
        {
            await ShowMessageDialogAsync("Tên không hợp lệ", valError);
            return;
        }

        bool? confirm = await ShowConfirmDialogAsync("Đổi tên đăng nhập", $"Đổi '{oldUser}' thành '{targetUser}'?");
        if (confirm != true) return;

        bool success = UserAccountService.Instance.ChangeUsername(oldUser, targetUser, out string error);
        if (success)
        {
            NewUsername = string.Empty;
            
            // Làm mới danh sách user
            RefreshUsernames();
            if (Usernames.Contains(targetUser))
            {
                SelectedRenameUsername = targetUser;
            }
            
            ActivityService.Instance.Add(ActivityService.Account, $"Đổi tên '{oldUser}' thành '{targetUser}'");

            // Hiển thị thông báo thành công
            await ShowMessageDialogAsync("Đã đổi tên", $"Lần sau hãy đăng nhập bằng '{targetUser}'.");
        }
        else
        {
            ActivityService.Instance.Add(ActivityService.Account, $"Đổi tên tài khoản thất bại: {error}", false);
            await ShowMessageDialogAsync("Chưa đổi được tên", error);
        }
    }

    // --- NHÓM CHỨC NĂNG: ĐỔI PASSWORD ---
    [RelayCommand]
    private async Task ChangePasswordAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedPasswordUsername))
        {
            await ShowMessageDialogAsync("Chưa chọn tài khoản", "Hãy chọn tài khoản cần đổi mật khẩu.");
            return;
        }

        if (string.IsNullOrWhiteSpace(NewPassword))
        {
            await ShowMessageDialogAsync("Thiếu mật khẩu", "Hãy nhập mật khẩu mới.");
            return;
        }

        string user = SelectedPasswordUsername;
        string pass = NewPassword;

        if (!SafePath.IsValidPassword(pass, user, out string valError))
        {
            await ShowMessageDialogAsync("Mật khẩu chưa đạt", valError);
            return;
        }

        bool? confirm = await ShowConfirmDialogAsync("Đổi mật khẩu", $"Đổi mật khẩu của '{user}'?");
        if (confirm != true) return;

        bool success = UserAccountService.Instance.ChangePassword(user, pass, out string error);
        if (success)
        {
            // In file changepass.txt ra desktop
            try
            {
                string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                string filePath = System.IO.Path.Combine(desktopPath, "changepass.txt");
                string content = $"- Username: {user}\r\n- Password: {pass}\r\n- Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}";
                System.IO.File.WriteAllText(filePath, content);
                
                ActivityService.Instance.Add(ActivityService.Account, $"Đổi mật khẩu tài khoản '{user}'");

                // Hiển thị thông báo thành công
                await ShowMessageDialogAsync("Đã đổi mật khẩu", $"Mật khẩu mới đã lưu tại:\n{filePath}");
            }
            catch (Exception ex)
            {
                ActivityService.Instance.Add(ActivityService.Account, $"Đổi mật khẩu tài khoản '{user}'");
                await ShowMessageDialogAsync("Đã đổi mật khẩu", $"Hãy tự ghi lại mật khẩu, vì không lưu được ra Desktop.\n{ex.Message}");
            }
            
            NewPassword = string.Empty;
        }
        else
        {
            ActivityService.Instance.Add(ActivityService.Account, $"Đổi mật khẩu thất bại: {error}", false);
            await ShowMessageDialogAsync("Chưa đổi được mật khẩu", error);
        }
    }

    // --- NHÓM CHỨC NĂNG: CLEAR RAM ---
 
    partial void OnSelectedIntervalItemChanged(RamIntervalItem? value)
    {
        bool enable = value != null && value.Value > 0;
        UpdateClearRamTimerState(enable);
    }
 
    private void UpdateClearRamTimerState(bool enable)
    {
        try
        {
            double intervalVal = SelectedIntervalItem?.Value ?? 0;
 
            // Lưu cấu hình vào file Settings
            var settings = SettingsService.Instance.Settings;
            settings.ClearRamEnabled = enable;
            if (enable)
            {
                settings.ClearRamIntervalMinutes = intervalVal;
            }
            SettingsService.Instance.SaveSettings();
 
            // Giải phóng timer cũ nếu đang chạy
            _clearRamTimer?.Dispose();
            _clearRamTimer = null;
 
            if (enable && intervalVal > 0)
            {
                _nextClearTime = DateTime.Now.AddMinutes(intervalVal);
                var dueTime = TimeSpan.FromSeconds(intervalVal * 60);
                _clearRamTimer = new Timer(ExecuteAutoClearRam, null, dueTime, dueTime);
                
                ClearRamStatus = $"Chờ dọn: {FormatInterval(intervalVal)}";
                if (_isLoaded) ActivityService.Instance.Add(ActivityService.System, $"Tự dọn RAM mỗi {SelectedIntervalItem!.Display}");
            }
            else
            {
                ClearRamStatus = "Đang tắt";
                if (_isLoaded) ActivityService.Instance.Add(ActivityService.System, "Tắt tự dọn RAM");
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi cấu hình Timer Clear RAM", ex);
        }
    }
 
    private string FormatInterval(double minutes)
    {
        if (minutes < 1.0)
        {
            return $"{(int)(minutes * 60)}s";
        }
        return $"{minutes}m";
    }
 
    private void ExecuteAutoClearRam(object? state)
    {
        Dispatcher.UIThread.Post(() => ClearRamStatus = "Đang dọn...");
        
        bool success = MemoryService.Instance.ClearRam(out string msg);
        
        Dispatcher.UIThread.Post(() =>
        {
            double intervalVal = SelectedIntervalItem?.Value ?? 15.0;
            _nextClearTime = DateTime.Now.AddMinutes(intervalVal);
            ClearRamStatus = success ? $"Chờ dọn: {FormatInterval(intervalVal)}" : "Lỗi dọn RAM";
            // Không ghi vào Hoạt động gần đây: chu kỳ 30 giây sẽ đẩy hết các dòng khác
        });
    }
 
    private void UpdateClearRamCountdown(object? state)
    {
        if (SelectedIntervalItem == null || SelectedIntervalItem.Value == 0) return;
        
        var diff = _nextClearTime - DateTime.Now;
        if (diff.TotalSeconds > 0)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (diff.TotalMinutes < 1.0)
                {
                    ClearRamStatus = $"Chờ dọn: {(int)diff.TotalSeconds}s";
                }
                else
                {
                    ClearRamStatus = $"Chờ dọn: {Math.Ceiling(diff.TotalMinutes)}m";
                }
            });
        }
    }

    // --- THAO TÁC NHANH (kết quả hiện ở Hoạt động gần đây) ---
    [RelayCommand]
    private async Task ClearRamNowAsync()
    {
        string message = string.Empty;
        bool success = await Task.Run(() => MemoryService.Instance.ClearRam(out message));
        ActivityService.Instance.Add(ActivityService.System, success ? "Tối ưu RAM" : $"Tối ưu RAM thất bại: {message}", success);
    }

    [RelayCommand]
    private async Task OptimizeCpuAsync() => Report(await SystemToolsService.OptimizeCpuAsync());

    [RelayCommand]
    private Task CleanTempAsync() => Cleanup.OpenAsync();

    [RelayCommand]
    private async Task SyncTimeAsync() => Report(await SystemToolsService.SyncTimeAsync());

    [RelayCommand]
    private void OpenTaskManager() => Report(SystemToolsService.OpenTaskManager());

    private static void Report(ToolResult result)
        => ActivityService.Instance.Add(ActivityService.System, result.Message, result.Success);

    [RelayCommand]
    private async Task RestartVpsAsync()
    {
        bool? confirm = await ShowConfirmDialogAsync("Khởi động lại VPS", "Khởi động lại ngay bây giờ?\nMọi chương trình đang mở sẽ bị đóng.");
        if (confirm != true) return;

        // Ghi trước vì máy có thể tắt ngay sau khi phát lệnh
        ActivityService.Instance.Add(ActivityService.System, "Khởi động lại VPS");
        string error = string.Empty;
        bool success = await Task.Run(() => RestartService.Instance.RestartVps(out error));
        if (!success)
        {
            ActivityService.Instance.Add(ActivityService.System, $"Khởi động lại thất bại: {error}", false);
            await ShowMessageDialogAsync("Khởi động lại thất bại", error);
        }
    }

    // Helper tạo hộp thoại confirm
    private async Task<bool?> ShowConfirmDialogAsync(string title, string content)
    {
        var lifetime = Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        if (lifetime?.MainWindow is Views.MainWindow mainWin)
        {
            return await mainWin.ShowConfirmDialog(title, content);
        }
        return false;
    }

    // Helper hiển thị thông báo
    private async Task ShowMessageDialogAsync(string title, string content)
    {
        var lifetime = Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        if (lifetime?.MainWindow is Views.MainWindow mainWin)
        {
            await mainWin.ShowMessageDialog(title, content);
        }
    }

    public void Dispose()
    {
        _resourceTimer.Dispose();
        _clearRamTimer?.Dispose();
        _clearRamStatusTimer.Dispose();
        GC.SuppressFinalize(this);
    }
}
