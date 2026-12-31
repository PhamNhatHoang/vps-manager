using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using VPSManager.Models;
using VPSManager.Utilities;

namespace VPSManager.Services;

public enum TelegramResult
{
    Ok,
    /// <summary>Mã liên kết sai.</summary>
    BadCode,
    /// <summary>Khách chưa bấm Start hoặc đã chặn bot.</summary>
    NotStarted,
    /// <summary>Gửi quá nhiều trong thời gian ngắn.</summary>
    Busy,
    /// <summary>Không kết nối được máy chủ bot hoặc Telegram.</summary>
    Unavailable
}

/// <summary>
/// Gửi sự kiện tới máy chủ bot (server/telegram-bot), máy chủ chuyển thành tin nhắn Telegram.
/// Token của bot chỉ nằm trên máy chủ, ứng dụng chỉ giữ mã liên kết của khách.
/// </summary>
public class TelegramService
{
    private static string EventsUrl = "https://bot.cloudsun.vn/v1/events";

    private static readonly Lazy<TelegramService> LazyInstance = new(() => new TelegramService());
    public static TelegramService Instance => LazyInstance.Value;

    private readonly HttpClient _httpClient;
    private string _cachedVpsIp = string.Empty;

    private TelegramService()
    {
        // Máy chủ có thể chờ Telegram vài giây khi bot đang bận
        _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "CloudSun-VPSManager");
    }

    public async Task<string> GetVpsPublicIpAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrEmpty(_cachedVpsIp)) return _cachedVpsIp;

        foreach (string url in (string[])["https://api.ipify.org", "https://ipv4.icanhazip.com"])
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                string text = (await _httpClient.GetStringAsync(url, timeout.Token)).Trim();
                if (System.Net.IPAddress.TryParse(text, out _)) return _cachedVpsIp = text;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không lấy được IP từ {url}: {ex.Message}");
            }
        }

        return Environment.MachineName;
    }

    public Task<TelegramResult> LinkAsync(string code) => SendAsync(new TelegramEvent { Code = code, Type = "linked" });

    public Task<TelegramResult> SendTestAsync(string code) => SendAsync(new TelegramEvent { Code = code, Type = "test" });

    public Task<TelegramResult> SendLoginAsync(string code, LoginLogItem login) => SendAsync(new TelegramEvent
    {
        Code = code,
        Type = login.IsSuccess ? "login_ok" : "login_fail",
        LoginIp = login.IpAddress,
        Action = login.Action,
        Time = FormatTime(login.TimeCreated)
    });

    public Task<TelegramResult> SendBlockedAsync(string code, string ip, string reason) => SendAsync(new TelegramEvent
    {
        Code = code,
        Type = "ip_blocked",
        LoginIp = ip,
        Action = reason,
        Time = FormatTime(DateTime.Now)
    });

    private static string FormatTime(DateTime time)
        => time.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    private async Task<TelegramResult> SendAsync(TelegramEvent data)
    {
        try
        {
            data.VpsIp = await GetVpsPublicIpAsync();
            string json = JsonSerializer.Serialize(data, TelegramJsonContext.Default.TelegramEvent);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await _httpClient.PostAsync(EventsUrl, content);
            if (response.IsSuccessStatusCode) return TelegramResult.Ok;

            Logger.Warn($"Máy chủ bot không gửi được tin '{data.Type}': HTTP {(int)response.StatusCode}");
            return (int)response.StatusCode switch
            {
                401 => TelegramResult.BadCode,
                409 => TelegramResult.NotStarted,
                429 => TelegramResult.Busy,
                _ => TelegramResult.Unavailable
            };
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi kết nối tới máy chủ bot", ex);
            return TelegramResult.Unavailable;
        }
    }
}

internal sealed class TelegramEvent
{
    public string Code { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string VpsIp { get; set; } = string.Empty;
    public string? LoginIp { get; set; }
    public string? Action { get; set; }
    public string? Time { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(TelegramEvent))]
internal partial class TelegramJsonContext : JsonSerializerContext;
