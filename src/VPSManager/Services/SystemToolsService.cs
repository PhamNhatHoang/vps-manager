using System;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using VPSManager.Utilities;

namespace VPSManager.Services;

public record ToolResult(bool Success, string Message);

/// <summary>Các thao tác nhanh ở trang Tổng quan.</summary>
public static class SystemToolsService
{
    private const string HighPerformancePlan = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    /// <summary>Chuyển Windows sang chế độ nguồn High performance để CPU không bị hạ xung.</summary>
    public static async Task<ToolResult> OptimizeCpuAsync()
    {
        try
        {
            var (_, current) = await RunAsync("powercfg.exe", "/getactivescheme");
            if (current.Contains(HighPerformancePlan, StringComparison.OrdinalIgnoreCase))
            {
                return new(true, "Tối ưu CPU: đã bật sẵn hiệu năng cao");
            }

            var (exitCode, _) = await RunAsync("powercfg.exe", "/setactive", HighPerformancePlan);
            return exitCode == 0
                ? new(true, "Tối ưu CPU: đã bật hiệu năng cao")
                : new(false, "Tối ưu CPU: máy này không hỗ trợ");
        }
        catch (Exception ex)
        {
            return Fail("Tối ưu CPU", ex);
        }
    }

    public static async Task<ToolResult> SyncTimeAsync()
    {
        if (!AdminService.Instance.IsRunningAsAdmin())
        {
            return new(false, "Đồng bộ giờ: cần quyền Administrator");
        }

        try
        {
            // Trả mã lỗi khi dịch vụ đã chạy sẵn nên không cần kiểm tra
            await RunAsync("net.exe", "start", "w32time");

            var (exitCode, _) = await RunAsync("w32tm.exe", "/resync", "/force");

            // Máy chưa có nguồn giờ dùng được: đặt time.windows.com rồi thử lại.
            // Máy trong domain phải theo giờ của domain nên không đụng vào.
            if (exitCode != 0 && string.IsNullOrEmpty(IPGlobalProperties.GetIPGlobalProperties().DomainName))
            {
                await RunAsync("w32tm.exe", "/config", "/manualpeerlist:time.windows.com,0x8", "/syncfromflags:manual", "/update");
                (exitCode, _) = await RunAsync("w32tm.exe", "/resync", "/force");
            }

            return exitCode == 0
                ? new(true, "Đồng bộ giờ: thành công")
                : new(false, "Đồng bộ giờ: không kết nối được máy chủ giờ");
        }
        catch (Exception ex)
        {
            return Fail("Đồng bộ giờ", ex);
        }
    }

    public static ToolResult OpenTaskManager()
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })?.Dispose();
            return new(true, "Mở Task Manager");
        }
        catch (Exception ex)
        {
            return Fail("Mở Task Manager", ex);
        }
    }

    private static ToolResult Fail(string action, Exception ex)
    {
        Logger.Error($"{action} thất bại", ex);
        return new(false, $"{action}: {ex.Message}");
    }

    internal static async Task<(int ExitCode, string Output)> RunAsync(string fileName, params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, fileName))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Không chạy được {fileName}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            string output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, output);
        }
        catch (OperationCanceledException)
        {
            process.Kill();
            throw new TimeoutException($"{fileName} không phản hồi sau 30 giây");
        }
    }
}
