using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace VPSManager.Utilities;

/// <summary>Chỉ cho phép chạy một bản của ứng dụng; mở lần hai sẽ đưa cửa sổ đang có lên trước.</summary>
public static partial class SingleInstance
{
    [LibraryImport("user32.dll", EntryPoint = "FindWindowW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    private const int SW_RESTORE = 9;
    private const int ASFW_ANY = -1;

    /// <summary>Người dùng mở ứng dụng lần nữa: bản đang chạy phải hiện cửa sổ. Được gọi ở luồng nền.</summary>
    public static event Action? ShowRequested;

    /// <summary>Tham số dòng lệnh khi ứng dụng tự mở lại sau khi cập nhật.</summary>
    public const string RestartedArgument = "--restarted";

    public static void Run(string mutexName, string windowTitle, string[] args, Action startApp)
    {
        // Chương trình mở từ ứng dụng (Task Manager...) thừa hưởng thư mục làm việc và giữ nó,
        // làm khách không xóa được thư mục ứng dụng dù đã thoát
        Environment.CurrentDirectory = Environment.SystemDirectory;

        string showEventName = mutexName + "_Show";
        Mutex? mutex = null;
        bool hasHandle;

        try
        {
            mutex = new Mutex(true, mutexName, out hasHandle);

            // Nếu vừa khởi động lại (Restart As Admin), đợi 1.5s để tiến trình cũ đóng hoàn toàn.
            // Mở lại sau khi cập nhật thì đợi lâu hơn, vì chắc chắn bản cũ đang đóng.
            if (!hasHandle)
            {
                try
                {
                    hasHandle = mutex.WaitOne(Array.IndexOf(args, RestartedArgument) >= 0 ? 15000 : 1500, false);
                }
                catch (AbandonedMutexException)
                {
                    // Tiến trình cũ bị đóng mà chưa kịp release Mutex -> Cho phép tiếp quản
                    hasHandle = true;
                }
            }

            if (!hasHandle)
            {
                // Windows tự mở lúc đăng nhập mà ứng dụng đã chạy rồi thì không cần hiện gì
                if (Array.IndexOf(args, "--background") < 0) ShowExisting(showEventName, windowTitle);
                mutex.Dispose();
                return;
            }
        }
        catch (Exception ex)
        {
            // Lỗi cấp phép Mutex bất thường -> Vẫn mở app bình thường
            Logger.Error("Lỗi SingleInstance Mutex", ex);
            hasHandle = false;
        }

        EventWaitHandle? showEvent = null;
        RegisteredWaitHandle? registration = null;
        try
        {
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, showEventName);
            registration = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => ShowRequested?.Invoke(), null, Timeout.Infinite, false);
        }
        catch (Exception ex)
        {
            Logger.Error("Không tạo được tín hiệu mở lại cửa sổ", ex);
        }

        try
        {
            startApp();
        }
        catch (Exception ex)
        {
            Logger.Error("Ứng dụng dừng do lỗi không xử lý được", ex);
            throw;
        }
        finally
        {
            registration?.Unregister(null);
            showEvent?.Dispose();
            if (hasHandle)
            {
                try { mutex?.ReleaseMutex(); } catch { }
            }
            mutex?.Dispose();
        }
    }

    private static void ShowExisting(string showEventName, string windowTitle)
    {
        if (EventWaitHandle.TryOpenExisting(showEventName, out var showEvent))
        {
            // Nhường quyền đưa cửa sổ lên trước cho bản đang chạy
            AllowSetForegroundWindow(ASFW_ANY);
            showEvent.Set();
            showEvent.Dispose();
            return;
        }

        // Bản cũ chưa có tín hiệu trên thì tìm cửa sổ theo tiêu đề
        IntPtr existing = FindWindow(null, windowTitle);
        if (existing == IntPtr.Zero) return;
        ShowWindow(existing, SW_RESTORE);
        SetForegroundWindow(existing);
    }
}
