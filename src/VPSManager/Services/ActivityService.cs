using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia.Threading;
using VPSManager.Models;
using VPSManager.Utilities;

namespace VPSManager.Services;

/// <summary>Lưu các thao tác gần đây để hiện ở trang Tổng quan, giữ lại qua các lần mở app.</summary>
public class ActivityService
{
    public const string System = "Hệ thống";
    public const string Security = "Bảo mật";
    public const string Account = "Tài khoản";

    private const int MaxItems = 100;

    private static readonly Lazy<ActivityService> LazyInstance = new(() => new ActivityService());
    public static ActivityService Instance => LazyInstance.Value;

    private readonly string _filePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VPSManager", "activity.json");

    /// <summary>Mới nhất ở đầu. Chỉ thay đổi trên luồng giao diện.</summary>
    public ObservableCollection<ActivityItem> Items { get; } = new();

    private ActivityService()
    {
        try
        {
            if (!File.Exists(_filePath)) return;
            var saved = JsonSerializer.Deserialize(File.ReadAllText(_filePath), AppJsonSerializerContext.Default.ListActivityItem);
            foreach (var item in saved ?? []) Items.Add(item);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không đọc được lịch sử hoạt động: {ex.Message}");
        }
    }

    public void Add(string category, string title, bool isSuccess = true)
    {
        var item = new ActivityItem(DateTime.Now, title, category, isSuccess);
        if (Dispatcher.UIThread.CheckAccess()) AddOnUiThread(item);
        else Dispatcher.UIThread.Post(() => AddOnUiThread(item));
    }

    private void AddOnUiThread(ActivityItem item)
    {
        Items.Insert(0, item);
        while (Items.Count > MaxItems) Items.RemoveAt(Items.Count - 1);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(Items.ToList(), AppJsonSerializerContext.Default.ListActivityItem));
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không lưu được lịch sử hoạt động: {ex.Message}");
        }
    }
}
