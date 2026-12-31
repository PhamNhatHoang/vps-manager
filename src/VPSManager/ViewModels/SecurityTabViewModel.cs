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

public partial class SecurityTabViewModel : ViewModelBase, IDisposable
{
    private readonly Timer _autoBlockTimer;
    private readonly bool _isLoaded;

    /// <summary>Khác rỗng nghĩa là các IP trong danh sách chưa thật sự bị chặn.</summary>
    [ObservableProperty] private string _protectionError = string.Empty;

    // 1. Tự động Chặn IP
    [ObservableProperty] private bool _autoBlockEnabled = true;
    [ObservableProperty] private string _thresholdText = "10";
    [ObservableProperty] private ObservableCollection<BlockedIpItem> _blockedIps = new();
    [ObservableProperty] private string _blockedCountText = "Chưa chặn IP nào";
    [ObservableProperty] private string _manualIpToBlock = string.Empty;
    [ObservableProperty] private bool _hasBlockedIps;
    [ObservableProperty] private bool _hasNoBlockedIps = true;

    // 2. Giới Hạn IP (Whitelist)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WhitelistStatusSummary))]
    private bool _isWhitelistActive;
    
    [ObservableProperty] private string _whitelistIpText = string.Empty;
    public string WhitelistStatusSummary => IsWhitelistActive ? "Đang giới hạn" : "Mở mọi IP";

    public SecurityTabViewModel()
    {
        // Tải cấu hình từ Settings
        var settings = SettingsService.Instance.Settings;
        AutoBlockEnabled = settings.AutoBlockIpEnabled;
        
        int savedThreshold = settings.MaxFailedAttemptsBeforeBlock;
        if (savedThreshold < 5 || savedThreshold > 50)
        {
            savedThreshold = 10;
        }
        ThresholdText = savedThreshold.ToString();

        IsWhitelistActive = settings.WhitelistOnlyEnabled;
        WhitelistIpText = settings.WhitelistIps;

        _isLoaded = true;

        // Tải trạng thái ban đầu
        RefreshData();

        _ = ApplyProtectionAsync();

        // Timer kiểm tra và tự động block IP mỗi 10 giây
        _autoBlockTimer = new Timer(AutoBlockTimerCallback, null, 5000, 10000);
    }

    private async Task ApplyProtectionAsync()
    {
        await Task.Run(SecurityService.Instance.EnsureApplied);
        Dispatcher.UIThread.Post(() =>
        {
            IsWhitelistActive = SettingsService.Instance.Settings.WhitelistOnlyEnabled;
            RefreshData();
        });
    }

    [RelayCommand]
    public void RefreshData()
    {
        try
        {
            ProtectionError = SecurityService.Instance.ProtectionError;

            // 1. Danh sách IP bị chặn
            var ips = SecurityService.Instance.GetBlockedIps();
            BlockedIps.Clear();
            foreach (var ip in ips)
            {
                BlockedIps.Add(ip);
            }
            HasBlockedIps = BlockedIps.Count > 0;
            HasNoBlockedIps = BlockedIps.Count == 0;
            BlockedCountText = BlockedIps.Count > 0 ? $"Đã chặn {BlockedIps.Count} IP" : "Chưa chặn IP nào";
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi làm mới dữ liệu SecurityTab", ex);
        }
    }

    private int GetValidatedThreshold()
    {
        if (int.TryParse(ThresholdText, out int val))
        {
            return Math.Clamp(val, 5, 50);
        }
        return 10;
    }

    private void AutoBlockTimerCallback(object? state)
    {
        if (!AutoBlockEnabled) return;

        try
        {
            int threshold = GetValidatedThreshold();
            int newBlocked = SecurityService.Instance.CheckAndAutoBlockBruteForceIps(threshold);
            if (newBlocked > 0)
            {
                ActivityService.Instance.Add(ActivityService.Security, $"Tự động chặn {newBlocked} IP");
                Dispatcher.UIThread.Post(() => RefreshData());
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi AutoBlockTimerCallback", ex);
        }
    }

    partial void OnAutoBlockEnabledChanged(bool value)
    {
        var settings = SettingsService.Instance.Settings;
        settings.AutoBlockIpEnabled = value;
        SettingsService.Instance.SaveSettings();
        if (_isLoaded) ActivityService.Instance.Add(ActivityService.Security, value ? "Bật tự động chặn IP" : "Tắt tự động chặn IP");
    }

    partial void OnThresholdTextChanged(string value)
    {
        if (int.TryParse(value, out int val))
        {
            int clamped = Math.Clamp(val, 5, 50);
            var settings = SettingsService.Instance.Settings;
            settings.MaxFailedAttemptsBeforeBlock = clamped;
            SettingsService.Instance.SaveSettings();
        }
    }

    // --- CÁC COMMAND THAO TÁC ---

    [RelayCommand]
    private async Task ManualBlockIpAsync()
    {
        if (string.IsNullOrWhiteSpace(ManualIpToBlock))
        {
            await ShowMessageDialogAsync("Thiếu IP", "Hãy nhập IP cần chặn.");
            return;
        }

        string ip = ManualIpToBlock.Trim();
        if (IpRange.TryParse(ip) is not { } range)
        {
            await ShowMessageDialogAsync("IP không hợp lệ", $"'{ip}' không đúng.\nVD: 14.241.12.34 hoặc 1.2.3.0/24");
            return;
        }

        var sessions = await Task.Run(SecurityService.GetConnectedLoginIps);
        if (sessions.Any(range.Contains))
        {
            await ShowMessageDialogAsync("Không chặn được", $"'{ip}' đang đăng nhập VPS này.\nChặn thì bạn sẽ mất kết nối.");
            return;
        }

        string error = string.Empty;
        bool success = await Task.Run(() => SecurityService.Instance.BlockIp(ip, "Chặn thủ công", 0, out error));
        if (success)
        {
            ManualIpToBlock = string.Empty;
            ActivityService.Instance.Add(ActivityService.Security, $"Chặn IP {ip}");
            RefreshData();
            await ShowMessageDialogAsync("Đã chặn IP", $"{ip} không vào được VPS này nữa.");
        }
        else
        {
            await ShowMessageDialogAsync("Chưa chặn được IP", error);
        }
    }

    [RelayCommand]
    private async Task UnblockIpAsync(BlockedIpItem? item)
    {
        if (item == null) return;

        string error = string.Empty;
        bool success = await Task.Run(() => SecurityService.Instance.UnblockIp(item.IpAddress, out error));
        if (success)
        {
            RefreshData();
            ActivityService.Instance.Add(ActivityService.Security, $"Gỡ chặn IP {item.IpAddress}");
            await ShowMessageDialogAsync("Đã gỡ chặn", $"{item.IpAddress} vào lại được VPS này.");
        }
        else
        {
            await ShowMessageDialogAsync("Chưa gỡ chặn được", error);
        }
    }

    [RelayCommand]
    private async Task UnblockAllIpsAsync()
    {
        if (BlockedIps.Count == 0) return;

        bool? confirm = await ShowConfirmDialogAsync("Gỡ chặn tất cả", $"Gỡ chặn cả {BlockedIps.Count} IP?");
        if (confirm != true) return;

        string error = string.Empty;
        bool success = await Task.Run(() => SecurityService.Instance.UnblockAllIps(out error));
        if (success)
        {
            RefreshData();
            ActivityService.Instance.Add(ActivityService.Security, "Gỡ chặn tất cả IP");
            await ShowMessageDialogAsync("Đã gỡ chặn", "Đã gỡ chặn tất cả IP.");
        }
        else
        {
            RefreshData();
            await ShowMessageDialogAsync("Chưa gỡ chặn được", error);
        }
    }

    [RelayCommand]
    private async Task ApplyWhitelistAsync()
    {
        if (string.IsNullOrWhiteSpace(WhitelistIpText))
        {
            await ShowMessageDialogAsync("Thiếu IP", "Hãy nhập IP được phép vào RDP.");
            return;
        }

        string rawIps = WhitelistIpText.Trim();
        var ipList = rawIps.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var ipItem in ipList)
        {
            if (IpRange.TryParse(ipItem) == null)
            {
                await ShowMessageDialogAsync("IP không hợp lệ", $"'{ipItem}' không đúng.\nVD: 14.241.12.34 hoặc 14.241.0.0/16");
                return;
            }
        }

        string normalizedIps = string.Join(",", ipList);

        var allowed = SecurityService.ParseList(normalizedIps);
        var uncovered = SecurityService.FindUncovered(allowed, await Task.Run(SecurityService.GetConnectedLoginIps));
        if (uncovered.Count > 0)
        {
            await ShowMessageDialogAsync("Thiếu IP của bạn", $"Hãy thêm {string.Join(", ", uncovered)} vào danh sách.\nIP này đang đăng nhập, thiếu nó bạn sẽ mất kết nối.");
            return;
        }

        bool? confirm = await ShowConfirmDialogAsync("Giới hạn IP", $"Chỉ cho {normalizedIps} vào RDP?\nNếu IP của bạn đổi, bạn phải vào lại bằng VNC/console.");
        if (confirm != true) return;

        string error = string.Empty;
        bool success = await Task.Run(() => SecurityService.Instance.SetAllowedRdpIps(allowed, out error));
        if (success)
        {
            IsWhitelistActive = true;
            var settings = SettingsService.Instance.Settings;
            settings.WhitelistOnlyEnabled = true;
            settings.WhitelistIps = normalizedIps;
            SettingsService.Instance.SaveSettings();

            ActivityService.Instance.Add(ActivityService.Security, $"Chỉ cho phép RDP từ {normalizedIps}");
            await ShowMessageDialogAsync("Đã giới hạn IP", $"Chỉ {normalizedIps} vào được RDP.");
        }
        else
        {
            await ShowMessageDialogAsync("Chưa giới hạn được IP", error);
        }
    }

    [RelayCommand]
    private async Task ResetWhitelistAsync()
    {
        bool? confirm = await ShowConfirmDialogAsync("Mở mọi IP", "Cho mọi IP vào RDP?");
        if (confirm != true) return;

        string error = string.Empty;
        bool success = await Task.Run(() => SecurityService.Instance.SetAllowedRdpIps([], out error));
        if (success)
        {
            IsWhitelistActive = false;
            WhitelistIpText = string.Empty;
            var settings = SettingsService.Instance.Settings;
            settings.WhitelistOnlyEnabled = false;
            settings.WhitelistIps = string.Empty;
            SettingsService.Instance.SaveSettings();

            ActivityService.Instance.Add(ActivityService.Security, "Mở RDP cho mọi IP");
            await ShowMessageDialogAsync("Đã mở mọi IP", "Mọi IP đều vào được RDP.");
        }
        else
        {
            await ShowMessageDialogAsync("Chưa mở được", error);
        }
    }

    private async Task<bool?> ShowConfirmDialogAsync(string title, string content)
    {
        var lifetime = Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime;
        if (lifetime?.MainWindow is Views.MainWindow mainWin)
        {
            return await mainWin.ShowConfirmDialog(title, content);
        }
        return false;
    }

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
        _autoBlockTimer.Dispose();
        GC.SuppressFinalize(this);
    }
}
