using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using VPSManager.Utilities;

namespace VPSManager.Services;

/// <summary>Một nhóm file có thể dọn.</summary>
/// <param name="Paths">Thư mục (dọn bên trong, giữ lại chính nó) hoặc file đơn lẻ.</param>
/// <param name="MinAge">Chỉ xóa file cũ hơn mức này; file mới có thể chương trình còn đang dùng.</param>
public record CleanupGroup(
    string Name,
    string Description,
    IReadOnlyList<string> Paths,
    TimeSpan MinAge,
    bool SelectedByDefault = true,
    bool IsRecycleBin = false);

public record CleanupResult(int Files, long Bytes, int Skipped);

/// <summary>
/// Quét và dọn file rác. Quét và xóa dùng chung một bộ duyệt nên dung lượng báo trước
/// khớp với những gì sẽ bị xóa.
/// </summary>
public static partial class CleanupService
{
    private const int ProgressStep = 200;

    public static IReadOnlyList<CleanupGroup> CreateDefaultGroups()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string errorReports = Path.Combine(programData, "Microsoft", "Windows", "WER");

        return
        [
            new("File tạm của người dùng", "Temp của mọi tài khoản, cũ hơn 24 giờ",
                GetUserTempFolders(), TimeSpan.FromHours(24)),
            new("File tạm của Windows", @"Windows\Temp, cũ hơn 24 giờ",
                [Path.Combine(windows, "Temp")], TimeSpan.FromHours(24)),
            new("Bộ đệm Windows Update", "File cập nhật đã tải, cũ hơn 7 ngày",
                [Path.Combine(windows, "SoftwareDistribution", "Download")], TimeSpan.FromDays(7)),
            new("Báo cáo lỗi", "Crash dump và báo cáo lỗi, cũ hơn 7 ngày",
                [
                    Path.Combine(errorReports, "ReportArchive"),
                    Path.Combine(errorReports, "ReportQueue"),
                    Path.Combine(localAppData, "CrashDumps"),
                    Path.Combine(windows, "Minidump"),
                    Path.Combine(windows, "MEMORY.DMP")
                ], TimeSpan.FromDays(7)),
            // Thùng rác là dữ liệu của người dùng nên không tự chọn sẵn
            new("Thùng rác", "Không khôi phục được sau khi dọn", [], TimeSpan.Zero,
                SelectedByDefault: false, IsRecycleBin: true)
        ];
    }

    /// <summary>Tạo lại thư mục tạm của phiên RDP nếu bản cũ hoặc trình dọn rác khác đã xóa mất.</summary>
    public static void EnsureSessionTempExists()
    {
        try
        {
            Directory.CreateDirectory(Path.GetTempPath());
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không tạo được thư mục tạm: {ex.Message}");
        }
    }

    private static List<string> GetUserTempFolders()
    {
        // Không dùng Path.GetTempPath() vì phiên RDP có thể trả về thư mục con Temp\<số phiên>
        string current = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp");
        var folders = new List<string> { current };

        try
        {
            string? usersFolder = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            if (usersFolder != null)
            {
                folders.AddRange(new DirectoryInfo(usersFolder).GetDirectories()
                    .Where(user => !user.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    .Select(user => Path.Combine(user.FullName, "AppData", "Local", "Temp")));
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không liệt kê được các tài khoản để dọn temp: {ex.Message}");
        }

        return folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Tính số file và dung lượng có thể dọn, không xóa gì.</summary>
    public static CleanupResult Scan(CleanupGroup group, CancellationToken cancellationToken)
        => group.IsRecycleBin
            ? QueryRecycleBin()
            : new Walker(group.MinAge, delete: false, null, cancellationToken).Run(group.Paths);

    /// <summary>Xóa các file của nhóm. Khi bị hủy giữa chừng thì trả về phần đã xóa được.</summary>
    public static CleanupResult Clean(CleanupGroup group, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var result = group.IsRecycleBin
            ? EmptyRecycleBin()
            : new Walker(group.MinAge, delete: true, progress, cancellationToken).Run(group.Paths);
        Logger.Info($"Dọn '{group.Name}': xóa {result.Files} file, {FormatSize(result.Bytes)}, giữ lại {result.Skipped} file");
        return result;
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        > 0 => $"{Math.Max(1, bytes >> 10)} KB",
        _ => "0 KB"
    };

    private sealed class Walker(TimeSpan minAge, bool delete, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        private readonly DateTime _cutoff = DateTime.UtcNow - minAge;
        private int _files;
        private long _bytes;
        private int _skipped;

        public CleanupResult Run(IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                if (cancellationToken.IsCancellationRequested) break;
                try
                {
                    if (File.Exists(path)) VisitFile(new FileInfo(path));
                    else if (Directory.Exists(path) && !IsLink(new DirectoryInfo(path))) VisitDirectory(new DirectoryInfo(path));
                }
                catch
                {
                    // Không có quyền truy cập đường dẫn này
                }
            }
            return new CleanupResult(_files, _bytes, _skipped);
        }

        private void VisitDirectory(DirectoryInfo directory)
        {
            FileSystemInfo[] entries;
            try { entries = directory.GetFileSystemInfos(); }
            catch { return; } // Không có quyền đọc

            foreach (var entry in entries)
            {
                if (cancellationToken.IsCancellationRequested) return;

                // Không đi theo symlink/junction để không xóa nhầm dữ liệu nằm ngoài thư mục rác
                if (IsLink(entry)) continue;

                if (entry is FileInfo file)
                {
                    VisitFile(file);
                }
                else if (entry is DirectoryInfo child)
                {
                    // Phải xem trước khi dọn, vì xóa file bên trong sẽ làm mới thời gian của thư mục
                    bool isOld = child.LastWriteTimeUtc < _cutoff;
                    VisitDirectory(child);
                    if (delete && isOld && !IsSessionTemp(child)) DeleteIfEmpty(child);
                }
            }
        }

        private void VisitFile(FileInfo file)
        {
            try
            {
                // Xét cả ngày tạo: file vừa giải nén thường mang ngày sửa rất cũ
                if (file.LastWriteTimeUtc >= _cutoff || file.CreationTimeUtc >= _cutoff) return;

                long length = file.Length;
                if (delete)
                {
                    if (file.IsReadOnly) file.IsReadOnly = false;
                    file.Delete();
                }

                _files++;
                _bytes += length;
                if (_files % ProgressStep == 0) progress?.Report(_files);
            }
            catch
            {
                _skipped++; // Đang được mở hoặc không có quyền: giữ lại
            }
        }

        // Temp\<số phiên> do Windows tạo cho từng phiên RDP. Xóa đi thì mọi chương trình trong phiên đó không ghi được file tạm
        private static bool IsSessionTemp(DirectoryInfo directory) =>
            directory.Name.All(char.IsAsciiDigit) && string.Equals(directory.Parent?.Name, "Temp", StringComparison.OrdinalIgnoreCase);

        private static void DeleteIfEmpty(DirectoryInfo directory)
        {
            try
            {
                if (!directory.EnumerateFileSystemInfos().Any()) directory.Delete();
            }
            catch
            {
                // Thư mục đang được dùng: giữ lại
            }
        }

        private static bool IsLink(FileSystemInfo entry) => entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    // --- THÙNG RÁC ---

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);

    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);

    private const uint NoConfirmNoProgressNoSound = 0x7;

    private static CleanupResult QueryRecycleBin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0
            ? new CleanupResult((int)Math.Min(info.i64NumItems, int.MaxValue), info.i64Size, 0)
            : new CleanupResult(0, 0, 0);
    }

    private static CleanupResult EmptyRecycleBin()
    {
        var before = QueryRecycleBin();
        if (before.Files == 0) return before;

        SHEmptyRecycleBin(IntPtr.Zero, null, NoConfirmNoProgressNoSound);

        // Đo lại thay vì tin mã trả về, vì có thể chỉ xóa được một phần
        var after = QueryRecycleBin();
        return new CleanupResult(before.Files - after.Files, before.Bytes - after.Bytes, after.Files);
    }
}
