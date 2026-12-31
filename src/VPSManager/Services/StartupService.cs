using System;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using VPSManager.Utilities;

namespace VPSManager.Services;

/// <summary>
/// Tự chạy khi đăng nhập Windows bằng Task Scheduler. Không dùng khóa Run trong registry
/// vì ứng dụng cần quyền Admin, Windows sẽ chặn hoặc hỏi quyền mỗi lần đăng nhập.
/// </summary>
public static class StartupService
{
    /// <summary>Tham số khi Windows tự mở: chỉ hiện ở khay hệ thống, không mở cửa sổ.</summary>
    public const string BackgroundArgument = "--background";

    // Dùng SID vì tên tài khoản có thể bị đổi ngay trong ứng dụng
    private static readonly string UserSid = WindowsIdentity.GetCurrent().User!.Value;
    private static readonly string TaskName = $"CloudSun VPS Manager {UserSid}";

    /// <summary>Tạo hoặc ghi đè tác vụ, để luôn trỏ đúng nơi đang đặt ứng dụng.</summary>
    public static async Task<bool> EnableAsync()
    {
        string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VPSManager", "startup-task.xml");
        try
        {
            await File.WriteAllTextAsync(file, BuildTaskXml(Environment.ProcessPath!, UserSid), Encoding.Unicode);
            return await RunAsync("/create", "/f", "/tn", TaskName, "/xml", file);
        }
        catch (Exception ex)
        {
            Logger.Error("Không tạo được tác vụ khởi động cùng Windows", ex);
            return false;
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    public static async Task<bool> DisableAsync()
    {
        try
        {
            // Tác vụ không tồn tại cũng coi như đã tắt
            return !await RunAsync("/query", "/tn", TaskName) || await RunAsync("/delete", "/f", "/tn", TaskName);
        }
        catch (Exception ex)
        {
            Logger.Error("Không xóa được tác vụ khởi động cùng Windows", ex);
            return false;
        }
    }

    private static async Task<bool> RunAsync(params string[] arguments)
    {
        var (exitCode, _) = await SystemToolsService.RunAsync("schtasks.exe", arguments);
        return exitCode == 0;
    }

    // Mặc định của Task Scheduler sẽ tự tắt ứng dụng sau 3 ngày, nên phải đặt ExecutionTimeLimit = PT0S
    internal static string BuildTaskXml(string exePath, string userSid) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>CloudSun</Author>
            <Description>Chạy ngầm VPS Manager khi đăng nhập Windows để gửi cảnh báo, tự chặn IP và dọn RAM.</Description>
          </RegistrationInfo>
          <Triggers>
            <LogonTrigger>
              <Enabled>true</Enabled>
              <UserId>{userSid}</UserId>
              <Delay>PT5S</Delay>
            </LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{userSid}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{SecurityElement.Escape(exePath)}</Command>
              <Arguments>{BackgroundArgument}</Arguments>
              <WorkingDirectory>{SecurityElement.Escape(Path.GetDirectoryName(exePath))}</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;
}
