#:project ../src/VPSManager.Shared/VPSManager.Shared.csproj

// Công cụ phát hành, được release.bat gọi:
//   keygen                          tạo khóa ký (chỉ làm một lần) và in ra khóa công khai
//   set-version <phiên bản>         ghi phiên bản vào src/Directory.Build.props
//   pack <thư mục đích> <ghi chú>   đóng gói, ký và ghi update.json; bỏ trống ghi chú thì hỏi
// Chạy từ thư mục gốc của repository.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using VPSManager.Updates;

const string PropsPath = "src/Directory.Build.props";
Console.OutputEncoding = System.Text.Encoding.UTF8;
string keyPath = Environment.GetEnvironmentVariable("CLOUDSUN_SIGNING_KEY")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cloudsun", "update-signing.key");
var versionTag = new Regex("<Version>(.*?)</Version>");

try
{
    switch (args)
    {
        case ["keygen"]: GenerateKey(); break;
        case ["set-version", var version]: SetVersion(version); break;
        case ["pack", var target, .. var notes]: Pack(target, string.Join(' ', notes)); break;
        default: throw new InvalidOperationException("Lệnh không đúng, xem đầu file ReleaseTool.cs.");
    }
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"[!] {ex.Message}");
    return 1;
}

void GenerateKey()
{
    if (File.Exists(keyPath)) throw new InvalidOperationException($"Đã có khóa ký tại {keyPath}, không tạo đè.");
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Directory.CreateDirectory(Path.GetDirectoryName(keyPath)!);
    File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
    Console.WriteLine($"Đã tạo khóa ký tại {keyPath}");
    Console.WriteLine("Khóa công khai (dán vào UpdateService.OfficialPublicKey):");
    Console.WriteLine(Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
}

void SetVersion(string text)
{
    if (!Regex.IsMatch(text, @"^\d+\.\d+\.\d+$")) throw new InvalidOperationException("Phiên bản phải có dạng 2.1.0.");
    if (!File.Exists(keyPath)) throw new InvalidOperationException($"Không thấy khóa ký tại {keyPath}. Hãy chép bản sao lưu của khóa về đó.");

    // Bản đã phát hành phải nhỏ hơn, nếu không máy khách sẽ không nhận bản này
    if (File.Exists("update.json")
        && JsonSerializer.Deserialize(File.ReadAllText("update.json"), UpdateJsonContext.Default.UpdateManifest) is { } last
        && Version.Parse(text) <= Version.Parse(last.Version))
    {
        throw new InvalidOperationException($"Phiên bản phải lớn hơn bản đã phát hành ({last.Version}).");
    }
    File.WriteAllText(PropsPath, versionTag.Replace(File.ReadAllText(PropsPath), $"<Version>{text}</Version>"));
}

void Pack(string targetFolder, string notes)
{
    if (notes.Length == 0 && !Console.IsInputRedirected)
    {
        // UTF-16 để gõ được tiếng Việt trong cửa sổ lệnh
        Console.InputEncoding = System.Text.Encoding.Unicode;
        Console.Write("Nội dung cập nhật (một câu ngắn, khách sẽ thấy trong ứng dụng): ");
        notes = Console.ReadLine()?.Trim() ?? string.Empty;
    }

    string version = versionTag.Match(File.ReadAllText(PropsPath)).Groups[1].Value;
    string fileName = $"CloudSun-{version}.zip";
    string zipPath = Path.Combine(targetFolder, fileName);
    Directory.CreateDirectory(targetFolder);
    File.Delete(zipPath);

    using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
    {
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string app in (string[])["VPSManager", "DownloadTools"])
        {
            string folder = $"src/{app}/bin/Release/net10.0/win-x64/publish";
            string exe = Path.Combine(folder, app + ".exe");
            string? built = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion;
            if (built != version + ".0") throw new InvalidOperationException($"{app}.exe là bản {built}, không phải {version}.");

            foreach (string file in Directory.GetFiles(folder))
            {
                string name = Path.GetFileName(file);
                if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || !added.Add(name)) continue;
                zip.CreateEntryFromFile(file, name, CompressionLevel.SmallestSize);
            }
        }
    }

    byte[] content = File.ReadAllBytes(zipPath);
    var manifest = new UpdateManifest
    {
        Version = version,
        File = fileName,
        Sha256 = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
        Size = content.Length,
        Notes = notes
    };
    using (var key = ECDsa.Create())
    {
        key.ImportFromPem(File.ReadAllText(keyPath));
        manifest.Sign(key);
    }
    if (!manifest.IsSignedBy(UpdateService.OfficialPublicKey))
    {
        throw new InvalidOperationException("Khóa ký không khớp khóa công khai trong ứng dụng, máy khách sẽ từ chối bản này.");
    }

    // Giữ nguyên tiếng Việt trong update.json cho dễ đọc
    var context = new UpdateJsonContext(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    string manifestPath = Path.Combine(targetFolder, "update.json");
    File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, context.UpdateManifest));
    Console.WriteLine($"{zipPath} ({content.Length / 1048576.0:0.0} MB)");
    Console.WriteLine(manifestPath);
}
