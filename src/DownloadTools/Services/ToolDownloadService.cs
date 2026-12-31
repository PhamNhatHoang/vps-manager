using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Archives;
using SharpCompress.Common;
using VPSManager.Utilities;

namespace DownloadTools.Services;

public class ToolDownloadService
{
    private const string BaseReleaseUrl = "https://github.com/PhamNhatHoang/vps-manager/releases/download/tools/";

    private const int BufferSize = 81920;

    private readonly HttpClient _httpClient;

    /// <summary>Nơi giải nén các công cụ, mặc định là Desktop.</summary>
    public string OutputRoot { get; }

    public ToolDownloadService(string? outputRoot = null)
    {
        OutputRoot = outputRoot ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10) // Hỗ trợ tải file dung lượng trung bình/lớn
        };
    }

    public string GetToolDirectory(string outputFolderName)
    {
        // Danh sách tải từ mạng nên chỉ chấp nhận tên thư mục đơn, không cho thoát ra ngoài OutputRoot
        if (string.IsNullOrWhiteSpace(outputFolderName) ||
            outputFolderName.Trim() is "." or ".." ||
            outputFolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"Tên thư mục giải nén không hợp lệ: '{outputFolderName}'.");
        }

        return Path.Combine(OutputRoot, outputFolderName);
    }

    public async Task DownloadAndExtractAsync(
        string url, 
        string outputFolderName, 
        IProgress<double> progressReporter, 
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException("Đường dẫn tải xuống không được để trống.");
        }

        // Nếu URL chỉ là tên file (không chứa giao thức http/https), tự động ghép với Base URL của repository
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && 
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = $"{BaseReleaseUrl}{url}";
        }
        else if (url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) && 
                 !url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && 
                 !url.EndsWith(".rar", StringComparison.OrdinalIgnoreCase) && 
                 !url.EndsWith(".7z", StringComparison.OrdinalIgnoreCase))
        {
            // Tự động phân tích và chuyển đổi URL nếu chỉ copy link Github repository
            string cleanUrl = url.TrimEnd('/');
            string repoName = cleanUrl.Substring(cleanUrl.LastIndexOf('/') + 1);
            url = $"{cleanUrl}/releases/latest/download/{repoName}.rar";
        }

        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Đường dẫn tải xuống phải sử dụng giao thức bảo mật HTTPS.");
        }

        string outputDirectoryPath = GetToolDirectory(outputFolderName);

        // Tạo tên file tải tạm thời cạnh thư mục đích
        string tempFilePath = Path.Combine(OutputRoot, $"{outputFolderName}_temp_{Guid.NewGuid():N}.tmp");

        try
        {
            Logger.Info($"Bắt đầu tải công cụ từ: {url}");
            
            // 1. Tải file về máy
            using (var response = await _httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();

                long? totalBytes = response.Content.Headers.ContentLength;
                using var downloadStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var fileStream = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, true);

                byte[] buffer = new byte[BufferSize];
                long totalReadBytes = 0;
                double lastReported = 0;
                int readBytes;

                while ((readBytes = await downloadStream.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, readBytes), cancellationToken);
                    totalReadBytes += readBytes;

                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        double progress = (double)totalReadBytes / totalBytes.Value * 100.0;
                        // Chỉ báo khi nhích ít nhất 1% để không làm nghẽn giao diện; 100% dành cho bước giải nén
                        if (progress - lastReported >= 1 && progress < 100)
                        {
                            lastReported = progress;
                            progressReporter.Report(progress);
                        }
                    }
                }
            }

            Logger.Info($"Đã tải xong file tạm thời: {tempFilePath}. Tiến hành giải nén...");
            progressReporter.Report(100.0); // Hoàn thành tải, bắt đầu giải nén

            // Tạo thư mục giải nén nếu chưa tồn tại
            if (!Directory.Exists(outputDirectoryPath))
            {
                Directory.CreateDirectory(outputDirectoryPath);
            }

            // 2. Giải nén file
            await Task.Run(() =>
            {
                // Kiểm tra định dạng đuôi file để tối ưu
                if (url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    System.IO.Compression.ZipFile.ExtractToDirectory(tempFilePath, outputDirectoryPath, true);
                }
                else
                {
                    // Dùng GrindCore.SharpCompress để mở và giải nén RAR (hoặc các định dạng khác như 7z)
                    using var archive = ArchiveFactory.Open(tempFilePath);
                    foreach (var entry in archive.Entries)
                    {
                        entry.WriteToDirectory(outputDirectoryPath, new ExtractionOptions
                        {
                            ExtractFullPath = true,
                            Overwrite = true
                        });
                    }
                }
            }, cancellationToken);

            Logger.Info($"Đã giải nén công cụ '{outputFolderName}' thành công vào: {outputDirectoryPath}");
        }
        finally
        {
            // 3. Dọn dẹp file tải tạm thời
            try
            {
                if (File.Exists(tempFilePath))
                {
                    File.Delete(tempFilePath);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không thể xóa file tạm thời '{tempFilePath}': {ex.Message}");
            }
        }
    }
}
