using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace VPSManager.Models;

public class AppSettings
{
    public bool TelegramEnabled { get; set; }
    /// <summary>Mã liên kết do bot cấp. Bản trước 2.0 lưu Chat ID ở TelegramChatId, không còn dùng được với bot mới.</summary>
    public string TelegramLinkCode { get; set; } = string.Empty;
    public bool ClearRamEnabled { get; set; }
    public double ClearRamIntervalMinutes { get; set; } = 15;
    public long LastProcessedEventRecordId { get; set; }
    public long LastProcessedSuccessRecordId { get; set; }
    public long LastProcessedFailureRecordId { get; set; }

    public bool RdpLoginPromptRestored { get; set; }

    // Chạy ngầm
    public bool RunInBackground { get; set; } = true;
    public bool StartWithWindows { get; set; } = true;

    // Cấu hình Bảo Mật & Chống Scan
    public bool AutoBlockIpEnabled { get; set; } = true;
    public int MaxFailedAttemptsBeforeBlock { get; set; } = 10;
    public bool WhitelistOnlyEnabled { get; set; }
    public string WhitelistIps { get; set; } = string.Empty;
}

// Cấu hình source generator cho System.Text.Json giúp chạy mượt mà trên Native AOT
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<BlockedIpItem>))]
[JsonSerializable(typeof(List<ActivityItem>))]
[JsonSerializable(typeof(List<string>))]
[JsonSourceGenerationOptions(WriteIndented = true)]
internal partial class AppJsonSerializerContext : JsonSerializerContext
{
}
// Để sử dụng trong code, ta dùng:
// AppJsonSerializerContext.Default.AppSettings
