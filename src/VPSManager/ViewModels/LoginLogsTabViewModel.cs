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

public partial class LoginLogsTabViewModel : ViewModelBase, IDisposable
{
    private readonly Timer _logPollingTimer;
    private bool _isFirstLoad = true;

    [ObservableProperty] private ObservableCollection<LoginLogItem> _logs = new();
    
    [ObservableProperty] private bool _hasNoLogs = true;

    // Telegram Configuration
    [ObservableProperty] private bool _telegramEnabled;
    [ObservableProperty] private string _telegramLinkCode = string.Empty;
    [ObservableProperty] private string _telegramLinkInput = string.Empty;
    /// <summary>Đã bật cảnh báo ở bản cũ nhưng bot cũ không còn, cần liên kết lại.</summary>
    [ObservableProperty] private bool _telegramNeedsRelink;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEventLogWarning))]
    private string _eventLogWarning = string.Empty;

    public bool HasEventLogWarning => !string.IsNullOrEmpty(EventLogWarning);

    public LoginLogsTabViewModel()
    {
        // Tải cấu hình Telegram từ Settings
        var settings = SettingsService.Instance.Settings;
        TelegramLinkCode = settings.TelegramLinkCode;
        TelegramNeedsRelink = settings.TelegramEnabled && TelegramLinkCode.Length == 0;
        TelegramEnabled = settings.TelegramEnabled && !TelegramNeedsRelink;
        if (TelegramNeedsRelink) ActivityService.Instance.Add(ActivityService.Security, "Cảnh báo Telegram cần liên kết lại", false);

        // Tải logs lần đầu và bắt đầu Polling mỗi 10 giây
        RefreshLogs();
        _logPollingTimer = new Timer(PollLogsCallback, null, 10000, 10000);
    }

    private void PollLogsCallback(object? state)
    {
        RefreshLogs();
    }

    [RelayCommand]
    public void RefreshLogs()
    {
        try
        {
            var newLogs = EventLogService.Instance.GetRdpLogins(out string statusMsg);
            
            Dispatcher.UIThread.Post(() =>
            {
                EventLogWarning = statusMsg == "Thành công" ? string.Empty : statusMsg;
                
                // Cập nhật danh sách Logs bằng cách đồng bộ hóa thay vì Clear() để tránh reset thanh cuộn
                var targetLogs = newLogs.Take(200).ToList();
                if (targetLogs.Count == 0)
                {
                    if (Logs.Count > 0)
                    {
                        Logs.Clear();
                    }
                }
                else if (Logs.Count == 0)
                {
                    foreach (var log in targetLogs)
                    {
                        Logs.Add(log);
                    }
                }
                else
                {
                    var firstCurrentLog = Logs[0];
                    int matchIndex = targetLogs.FindIndex(l => l.RecordId == firstCurrentLog.RecordId 
                                                              && l.TimeCreated == firstCurrentLog.TimeCreated 
                                                              && l.Username == firstCurrentLog.Username 
                                                              && l.IpAddress == firstCurrentLog.IpAddress);
                    
                    if (matchIndex > 0)
                    {
                        for (int i = matchIndex - 1; i >= 0; i--)
                        {
                            Logs.Insert(0, targetLogs[i]);
                        }
                        
                        while (Logs.Count > 200)
                        {
                            Logs.RemoveAt(Logs.Count - 1);
                        }
                    }
                    else if (matchIndex == -1)
                    {
                        if (Logs.Count != targetLogs.Count || !Logs.SequenceEqual(targetLogs))
                        {
                            Logs.Clear();
                            foreach (var log in targetLogs)
                            {
                                Logs.Add(log);
                            }
                        }
                    }
                }

                HasNoLogs = targetLogs.Count == 0;

                // Xử lý gửi thông báo Telegram cho các sự kiện đăng nhập mới
                if (newLogs.Count > 0)
                {
                    ProcessNewLoginAlerts(newLogs);
                }
            });
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi trong quá trình làm mới logs", ex);
        }
    }

    private void ProcessNewLoginAlerts(System.Collections.Generic.List<LoginLogItem> allLogs)
    {
        var settings = SettingsService.Instance.Settings;
        long lastSuccessId = settings.LastProcessedSuccessRecordId;
        long lastFailureId = settings.LastProcessedFailureRecordId;

        // Tách biệt hai danh sách thành công và thất bại
        var successLogs = allLogs.Where(l => l.IsSuccess).ToList();
        var failureLogs = allLogs.Where(l => !l.IsSuccess).ToList();

        long maxSuccessId = successLogs.Count > 0 ? successLogs.Max(l => l.RecordId) : 0;
        long maxFailureId = failureLogs.Count > 0 ? failureLogs.Max(l => l.RecordId) : 0;

        if (_isFirstLoad)
        {
            // Lần chạy đầu tiên: Khởi tạo giá trị ID lớn nhất hiện tại để tránh spam thông báo lịch sử
            if (lastSuccessId == 0 && maxSuccessId > 0) settings.LastProcessedSuccessRecordId = maxSuccessId;
            if (lastFailureId == 0 && maxFailureId > 0) settings.LastProcessedFailureRecordId = maxFailureId;
            
            // Đồng bộ từ giá trị cũ nếu có
            if (settings.LastProcessedEventRecordId > 0)
            {
                if (settings.LastProcessedSuccessRecordId == 0) settings.LastProcessedSuccessRecordId = settings.LastProcessedEventRecordId;
                if (settings.LastProcessedFailureRecordId == 0) settings.LastProcessedFailureRecordId = settings.LastProcessedEventRecordId;
            }

            SettingsService.Instance.SaveSettings();
            _isFirstLoad = false;
            return;
        }

        var newEvents = new System.Collections.Generic.List<LoginLogItem>();

        // Lọc các bản ghi thành công mới
        if (successLogs.Count > 0 && lastSuccessId > 0)
        {
            var newSuccess = successLogs.Where(log => log.RecordId > lastSuccessId).ToList();
            newEvents.AddRange(newSuccess);
        }

        // Lọc các bản ghi thất bại mới
        if (failureLogs.Count > 0 && lastFailureId > 0)
        {
            var newFailure = failureLogs.Where(log => log.RecordId > lastFailureId).ToList();
            newEvents.AddRange(newFailure);
        }

        // Cập nhật ID mới nhất vào Settings
        bool settingsChanged = false;
        if (maxSuccessId > lastSuccessId)
        {
            settings.LastProcessedSuccessRecordId = maxSuccessId;
            settingsChanged = true;
        }
        if (maxFailureId > lastFailureId)
        {
            settings.LastProcessedFailureRecordId = maxFailureId;
            settingsChanged = true;
        }

        if (settingsChanged)
        {
            SettingsService.Instance.SaveSettings();
        }

        if (newEvents.Count > 0)
        {
            // Sắp xếp các sự kiện mới theo thời gian từ cũ đến mới để thông báo theo đúng trình tự
            var sortedEvents = newEvents.OrderBy(e => e.TimeCreated).ToList();

            if (TelegramEnabled)
            {
                // Chạy tác vụ gửi Telegram ngầm, không block luồng UI
                Task.Run(async () =>
                {
                    foreach (var evt in sortedEvents)
                    {
                        await TelegramService.Instance.SendLoginAsync(TelegramLinkCode, evt);
                        // Delay nhẹ giữa các thông báo tránh bị Telegram rate limit
                        await Task.Delay(500);
                    }
                });
            }
        }
    }

    [RelayCommand]
    private async Task LinkTelegramAsync()
    {
        string code = string.Concat(TelegramLinkInput.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
        if (code.Length == 0)
        {
            await ShowMessageDialogAsync("Thiếu mã liên kết", "Nhắn @vps_cloudsun_bot để lấy mã.");
            return;
        }

        var result = await TelegramService.Instance.LinkAsync(code);
        if (result != TelegramResult.Ok)
        {
            await ShowMessageDialogAsync("Chưa liên kết được", Describe(result));
            return;
        }

        SaveTelegramLink(code);
        TelegramLinkInput = string.Empty;
        ActivityService.Instance.Add(ActivityService.Security, "Đã bật cảnh báo Telegram");
        await ShowMessageDialogAsync("Đã liên kết", "Bot vừa gửi tin xác nhận cho bạn.");
    }

    [RelayCommand]
    private async Task TestTelegramAsync()
    {
        var result = await TelegramService.Instance.SendTestAsync(TelegramLinkCode);
        await ShowMessageDialogAsync(result == TelegramResult.Ok ? "Đã gửi tin test" : "Chưa gửi được tin test",
            result == TelegramResult.Ok ? "Hãy kiểm tra Telegram của bạn." : Describe(result));
    }

    [RelayCommand]
    private void UnlinkTelegram()
    {
        TelegramLinkInput = TelegramLinkCode; // Lỡ bấm nhầm thì liên kết lại được ngay
        SaveTelegramLink(string.Empty);
        ActivityService.Instance.Add(ActivityService.Security, "Đã tắt cảnh báo Telegram");
    }

    private void SaveTelegramLink(string code)
    {
        TelegramLinkCode = code;
        TelegramEnabled = code.Length > 0;
        TelegramNeedsRelink = false;

        var settings = SettingsService.Instance.Settings;
        settings.TelegramLinkCode = code;
        settings.TelegramEnabled = TelegramEnabled;
        SettingsService.Instance.SaveSettings();
    }

    private static string Describe(TelegramResult result) => result switch
    {
        TelegramResult.BadCode => "Mã không đúng. Nhắn /start cho @vps_cloudsun_bot để lấy lại.",
        TelegramResult.NotStarted => "Hãy mở @vps_cloudsun_bot, bỏ chặn nếu có, rồi bấm Start.",
        TelegramResult.Busy => "Quá nhiều tin, hãy thử lại sau một phút.",
        _ => "Không kết nối được máy chủ. Hãy kiểm tra mạng."
    };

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
        _logPollingTimer.Dispose();
        GC.SuppressFinalize(this);
    }
}
