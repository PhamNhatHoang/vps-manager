using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DownloadTools.Models;
using VPSManager.Utilities;

namespace DownloadTools.Services;

/// <summary>Lấy danh sách công cụ (tools.json) từ mạng, có bản lưu cục bộ khi mất mạng.</summary>
public class ToolCatalogService
{
    // GitHub Raw chỉ cache khoảng 5 phút nên sửa tools.json là thấy gần như ngay.
    // jsDelivr có thể giữ bản cũ nhiều giờ, chỉ dùng khi GitHub Raw bị chặn, chậm hoặc giới hạn Rate Limit.
    private static readonly (string Url, TimeSpan Timeout)[] Sources =
    [
        ("https://raw.githubusercontent.com/PhamNhatHoang/vps-manager/refs/heads/main/tools.json", TimeSpan.FromSeconds(5)),
        ("https://cdn.jsdelivr.net/gh/PhamNhatHoang/vps-manager@main/tools.json", TimeSpan.FromSeconds(10))
    ];

    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VPSManager", "DownloadTools", "tools.json");

    private static readonly string BundledPath = Path.Combine(AppContext.BaseDirectory, "tools.json");

    private readonly HttpClient _httpClient;

    public ToolCatalogService()
    {
        _httpClient = new HttpClient();
        _httpClient.DefaultRequestHeaders.Add("User-Agent", "DownloadTools-App");
    }

    /// <returns>Danh sách công cụ và cờ cho biết danh sách có phải lấy từ bản lưu cũ hay không.</returns>
    public async Task<(List<ToolDownloadItem> Items, bool IsOffline)> LoadAsync()
    {
        Exception? lastError = null;

        foreach (var (url, timeout) in Sources)
        {
            try
            {
                using var cancellation = new CancellationTokenSource(timeout);
                string json = await _httpClient.GetStringAsync(url, cancellation.Token);
                if (Parse(json) is { Count: > 0 } items)
                {
                    SaveCache(json);
                    return (items, false);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không thể tải danh sách công cụ từ {url}: {ex.Message}");
                lastError = ex;
            }
        }

        foreach (string path in (string[])[CachePath, BundledPath])
        {
            try
            {
                if (File.Exists(path) && Parse(await File.ReadAllTextAsync(path)) is { Count: > 0 } items)
                {
                    return (items, true);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không thể đọc danh sách công cụ từ {path}: {ex.Message}");
            }
        }

        throw new InvalidOperationException(lastError?.Message ?? "Không tìm thấy dữ liệu công cụ", lastError);
    }

    private static List<ToolDownloadItem>? Parse(string json)
        => JsonSerializer.Deserialize(json, ToolsJsonContext.Default.ListToolDownloadItem);

    private static void SaveCache(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không thể lưu cache tools.json: {ex.Message}");
        }
    }
}
