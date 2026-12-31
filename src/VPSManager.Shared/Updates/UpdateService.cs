using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using VPSManager.Utilities;

namespace VPSManager.Updates;

/// <summary>
/// Kiểm tra, tải và cài bản mới. Bản cập nhật chỉ được cài khi update.json có chữ ký hợp lệ
/// và file tải về khớp mã SHA-256, nên chiếm được GitHub cũng không đẩy được mã lạ xuống VPS.
/// </summary>
/// <param name="exeName">Tên gốc của file exe trong gói cập nhật (người dùng có thể đã đổi tên file trên máy).</param>
public sealed class UpdateService(string exeName)
{
    /// <summary>Khóa công khai khớp với khóa ký giữ trên máy phát hành (xem release.bat).</summary>
    public const string OfficialPublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEj8vVKtx5KPAAiaOBXOQv/VVMP+zl7MPYTF9tkoCWQXTXrwB0x1pcs3QuLB155DOy7b8Xb98Iwkn7wzrNqn+z6g==";

    private const string WorkFolderName = ".update";
    private static readonly string[] AllowedExtensions = [".exe", ".dll", ".json"];
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private static readonly HttpClient Http = CreateHttpClient();

    // Các giá trị dưới đây chỉ thay đổi khi kiểm thử
    public IReadOnlyList<string> ManifestUrls { get; init; } =
    [
        "https://raw.githubusercontent.com/PhamNhatHoang/vps-manager/refs/heads/main/update.json",
        "https://cdn.jsdelivr.net/gh/PhamNhatHoang/vps-manager@main/update.json"
    ];
    public string PackageBaseUrl { get; init; } = "https://github.com/PhamNhatHoang/vps-manager/releases/download/app/";
    public string PublicKey { get; init; } = OfficialPublicKey;
    public Version CurrentVersion { get; init; } = AppVersion;
    public string ExePath { get; init; } = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, exeName);

    public static Version AppVersion { get; } = Normalize(typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0));
    public static string AppVersionText => $"v{AppVersion}";

    private string AppFolder => Path.GetDirectoryName(ExePath)!;
    private string WorkFolder => Path.Combine(AppFolder, WorkFolderName);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.Add("User-Agent", "CloudSun-Updater");
        return client;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <returns>Bản mới hơn bản đang chạy, hoặc null nếu không có hoặc không kiểm tra được.</returns>
    public async Task<UpdateManifest?> CheckAsync()
    {
        foreach (string url in ManifestUrls)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                string json = await Http.GetStringAsync(url, timeout.Token);
                var manifest = JsonSerializer.Deserialize(json, UpdateJsonContext.Default.UpdateManifest);
                if (manifest == null || !manifest.IsSignedBy(PublicKey))
                {
                    Logger.Warn($"Bỏ qua thông tin cập nhật có chữ ký không hợp lệ từ {url}");
                    continue;
                }
                return Version.TryParse(manifest.Version, out var version) && Normalize(version) > CurrentVersion ? manifest : null;
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không kiểm tra được cập nhật từ {url}: {ex.Message}");
            }
        }
        return null;
    }

    /// <summary>Tải, kiểm tra rồi thay các file của ứng dụng. Lỗi ở bất kỳ bước nào thì bản cũ vẫn còn nguyên.</summary>
    /// <param name="beforeInstall">Chạy sau khi đã tải xong, ngay trước khi thay file.</param>
    public async Task InstallAsync(UpdateManifest manifest, IProgress<double>? progress, Func<Task>? beforeInstall = null)
    {
        if (!manifest.IsSignedBy(PublicKey)) throw new InvalidDataException("Chữ ký bản cập nhật không hợp lệ.");
        if (Path.GetFileName(manifest.File) != manifest.File) throw new InvalidDataException("Tên file cập nhật không hợp lệ.");

        using var workLock = PrepareWorkFolder();

        string session = Directory.CreateDirectory(Path.Combine(WorkFolder, Guid.NewGuid().ToString("N"))).FullName;
        string newFolder = Directory.CreateDirectory(Path.Combine(session, "new")).FullName;
        string oldFolder = Directory.CreateDirectory(Path.Combine(session, "old")).FullName;

        // Giữ file mở độc quyền từ lúc tải đến lúc giải nén để không ai tráo được sau khi đã kiểm tra
        await using (var package = new FileStream(Path.Combine(session, "package.zip"), FileMode.CreateNew, FileAccess.ReadWrite,
                         FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.DeleteOnClose))
        {
            await DownloadAsync(manifest, package, progress);
            package.Position = 0;
            Extract(package, newFolder);
        }

        if (beforeInstall != null) await beforeInstall();
        ReplaceFiles(newFolder, oldFolder);
        Logger.Info($"Đã cài bản cập nhật {manifest.Version}");
    }

    /// <summary>Mở lại ứng dụng sau khi cập nhật. Bản cũ phải tự đóng ngay sau đó.</summary>
    public void StartNewVersion()
        => Process.Start(new ProcessStartInfo(ExePath, SingleInstance.RestartedArgument)
        {
            UseShellExecute = true,
            WorkingDirectory = AppFolder
        })?.Dispose();

    /// <summary>Xóa file cũ của lần cập nhật trước. File còn đang chạy thì để lần sau.</summary>
    public void CleanUp()
    {
        try
        {
            if (!Directory.Exists(WorkFolder)) return;
            using (PrepareWorkFolder())
            {
                foreach (string session in Directory.GetDirectories(WorkFolder))
                {
                    try { Directory.Delete(session, true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            if (!Directory.EnumerateFileSystemEntries(WorkFolder).Any()) Directory.Delete(WorkFolder);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Chưa dọn được file của lần cập nhật trước: {ex.Message}");
        }
    }

    // Khóa để hai ứng dụng trong cùng thư mục không cập nhật cùng lúc
    private FileStream PrepareWorkFolder()
    {
        var folder = Directory.CreateDirectory(WorkFolder);
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException($"Thư mục {WorkFolderName} là liên kết sang nơi khác.");
        }
        folder.Attributes |= FileAttributes.Hidden;

        try
        {
            return new FileStream(Path.Combine(WorkFolder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            throw new IOException("Ứng dụng còn lại đang cập nhật, hãy thử lại sau ít phút.", ex);
        }
    }

    private async Task DownloadAsync(UpdateManifest manifest, Stream target, IProgress<double>? progress)
    {
        using var stall = new CancellationTokenSource(StallTimeout);
        try
        {
            using var response = await Http.GetAsync(PackageBaseUrl + Uri.EscapeDataString(manifest.File),
                HttpCompletionOption.ResponseHeadersRead, stall.Token);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(stall.Token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var buffer = new byte[128 * 1024];
            long total = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, stall.Token)) > 0)
            {
                stall.CancelAfter(StallTimeout);
                total += read;
                if (total > manifest.Size) break;
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), stall.Token);
                progress?.Report(total * 100.0 / manifest.Size);
            }

            if (total != manifest.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("File tải về không khớp mã kiểm tra.");
            }
        }
        catch (OperationCanceledException ex)
        {
            throw new IOException("Mạng quá chậm hoặc bị ngắt.", ex);
        }
    }

    private void Extract(Stream package, string targetFolder)
    {
        using var zip = new ZipArchive(package, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName != Path.GetFileName(entry.FullName)
                || !AllowedExtensions.Contains(Path.GetExtension(entry.Name), StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Gói cập nhật chứa file lạ: {entry.FullName}");
            }

            // Khách chỉ dùng một ứng dụng thì không tự thêm ứng dụng còn lại
            if (IsExe(entry.Name) && !IsOwnExe(entry.Name) && !File.Exists(Path.Combine(AppFolder, entry.Name))) continue;
            entry.ExtractToFile(Path.Combine(targetFolder, TargetName(entry.Name)));
        }

        if (!File.Exists(Path.Combine(targetFolder, Path.GetFileName(ExePath))))
        {
            throw new InvalidDataException($"Gói cập nhật thiếu {exeName}.");
        }
    }

    private static bool IsExe(string name) => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    private bool IsOwnExe(string name) => name.Equals(exeName, StringComparison.OrdinalIgnoreCase);
    private string TargetName(string name) => IsOwnExe(name) ? Path.GetFileName(ExePath) : name;

    // Windows không cho ghi đè file đang chạy nhưng cho đổi chỗ, nên chuyển file cũ đi rồi đưa file mới vào
    private void ReplaceFiles(string newFolder, string oldFolder)
    {
        var done = new List<(string Target, string Backup, bool HadOld)>();
        try
        {
            // File exe thay sau cùng: nếu mất điện giữa chừng, exe cũ vẫn thấy có bản mới và cập nhật lại
            foreach (string source in Directory.GetFiles(newFolder).OrderBy(IsExe))
            {
                string name = Path.GetFileName(source);
                string target = Path.Combine(AppFolder, name);
                string backup = Path.Combine(oldFolder, name);

                bool hadOld = File.Exists(target);
                if (hadOld) File.Move(target, backup);
                done.Add((target, backup, hadOld));
                File.Move(source, target);
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Cập nhật thất bại, đang khôi phục bản cũ", ex);
            foreach (var (target, backup, hadOld) in Enumerable.Reverse(done))
            {
                try
                {
                    if (File.Exists(target)) File.Delete(target);
                    if (hadOld) File.Move(backup, target);
                }
                catch (Exception restoreError)
                {
                    Logger.Error($"Không khôi phục được {target}", restoreError);
                }
            }
            throw;
        }
    }
}
