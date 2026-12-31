using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using VPSManager.Utilities;

namespace VPSManager.Services;

/// <summary>
/// Chặn IP bằng IP Security Policy của Windows (xem được trong secpol.msc).
/// Có tác dụng cả khi Windows Firewall đang tắt, là tình trạng của phần lớn VPS.
/// </summary>
public static partial class IpsecService
{
    private const string OwnPolicy = "VPSManager";
    private const string BlockList = "VPSManager_Block";
    private const string AllowRdpList = "VPSManager_AllowRdp";
    private const string DenyRdpList = "VPSManager_DenyRdp";
    private const string BlockAction = "VPSManager_BlockAction";
    private const string PermitAction = "VPSManager_PermitAction";
    private const string PolicyStoreKey = @"SOFTWARE\Policies\Microsoft\Windows\IPSec\Policy\Local";

    // netsh ipsec luôn trả về mã 0 kể cả khi lỗi, chỉ nhận ra được qua dòng "ERR IPsec[05073]" hoặc "ERR Win32[00005]"
    [GeneratedRegex(@"\[\d{5}\]")]
    private static partial Regex ErrorCodeRegex();

    /// <summary>Dựng lại toàn bộ từ đầu, để IPsec luôn khớp với danh sách của ứng dụng.</summary>
    public static void Rebuild(IReadOnlyCollection<IpRange> blocked, IReadOnlyCollection<IpRange> allowedForRdp, IReadOnlyCollection<int> rdpPorts)
    {
        bool isNeeded = blocked.Count > 0 || allowedForRdp.Count > 0;
        if (isNeeded) EnsureServiceRunning();
        else if (!HasOwnObjects()) return;

        // Windows chỉ cho một policy hoạt động. Nếu VPS đã có policy khác thì thêm rule vào đó, không thay thế nó
        string? activePolicy = GetActivePolicyName();
        bool isForeign = activePolicy != null && activePolicy != OwnPolicy;
        string policy = isForeign ? activePolicy! : OwnPolicy;

        RunScript(BuildCleanupScript(isForeign ? activePolicy : null)); // Báo lỗi "không tồn tại" là bình thường
        if (!isNeeded)
        {
            if (HasOwnObjects()) throw new InvalidOperationException("Windows không xóa được rule IPsec cũ.");
            return;
        }

        RunStrict(BuildBlockScript(blocked, policy, createPolicy: !isForeign));
        if (allowedForRdp.Count > 0)
        {
            // Phải cho phép xong mới cấm phần còn lại: làm ngược mà lỗi giữa chừng thì chủ VPS mất kết nối
            RunStrict(BuildAllowRdpScript(allowedForRdp, rdpPorts, policy));
            RunStrict(BuildDenyRdpScript(rdpPorts, policy));
        }
        if (!isForeign) RunStrict([$"set policy name={OwnPolicy} assign=yes"]);

        if (GetActivePolicyName() != policy || !HasOwnObjects())
            throw new InvalidOperationException("Đã tạo rule IPsec nhưng Windows chưa kích hoạt.");
    }

    /// <summary>Rule của ứng dụng còn đó và có policy đang hoạt động, đề phòng ai đó đã tắt trong secpol.msc.</summary>
    public static bool IsActive() => GetActivePolicyName() != null && HasOwnObjects();

    public static void AddBlock(IpRange range) => RunStrict([$"add filter filterlist={BlockList} {BlockFilter(range)}"]);

    public static void RemoveBlock(IpRange range) => RunStrict([$"delete filter filterlist={BlockList} {BlockFilter(range)}"]);

    internal static List<string> BuildCleanupScript(string? foreignPolicy)
    {
        var lines = new List<string>();
        string[] policies = foreignPolicy == null ? [OwnPolicy] : [OwnPolicy, foreignPolicy];
        foreach (string policy in policies)
        {
            // Gỡ rule cấm trước để không có lúc nào chỉ còn rule cấm
            foreach (string rule in new[] { DenyRdpList, AllowRdpList, BlockList }) lines.Add($"delete rule name={rule} policy=\"{policy}\"");
        }
        lines.Add($"set policy name={OwnPolicy} assign=no");
        lines.Add($"delete policy name={OwnPolicy}");
        foreach (string list in new[] { DenyRdpList, AllowRdpList, BlockList }) lines.Add($"delete filterlist name={list}");
        foreach (string action in new[] { BlockAction, PermitAction }) lines.Add($"delete filteraction name={action}");
        return lines;
    }

    internal static List<string> BuildBlockScript(IEnumerable<IpRange> blocked, string policy, bool createPolicy)
    {
        var lines = new List<string>();
        if (createPolicy) lines.Add($"add policy name={OwnPolicy} description=\"CloudSun VPS Manager\" assign=no");
        lines.Add($"add filteraction name={BlockAction} action=block");
        lines.Add($"add filteraction name={PermitAction} action=permit");
        lines.Add($"add filterlist name={BlockList}");
        lines.AddRange(blocked.Select(BlockFilter).Distinct().Select(filter => $"add filter filterlist={BlockList} {filter}"));
        lines.Add(AddRule(BlockList, policy, BlockAction));
        return lines;
    }

    internal static List<string> BuildAllowRdpScript(IEnumerable<IpRange> allowed, IEnumerable<int> ports, string policy)
    {
        var lines = new List<string> { $"add filterlist name={AllowRdpList}" };
        // IPsec ưu tiên bộ lọc cụ thể hơn, nên IP được phép ở đây thắng bộ lọc "any" của rule cấm
        lines.AddRange(allowed.Select(Source).Distinct().SelectMany(source => RdpFilters(AllowRdpList, source, ports)));
        lines.Add(AddRule(AllowRdpList, policy, PermitAction));
        return lines;
    }

    internal static List<string> BuildDenyRdpScript(IEnumerable<int> ports, string policy) =>
    [
        $"add filterlist name={DenyRdpList}",
        .. RdpFilters(DenyRdpList, "srcaddr=any", ports),
        AddRule(DenyRdpList, policy, BlockAction)
    ];

    private static IEnumerable<string> RdpFilters(string list, string source, IEnumerable<int> ports) =>
        from port in ports.Distinct()
        from protocol in new[] { "TCP", "UDP" }
        select $"add filter filterlist={list} {source} dstaddr=me protocol={protocol} dstport={port} mirrored=yes";

    private static string AddRule(string list, string policy, string action) =>
        $"add rule name={list} policy=\"{policy}\" filterlist={list} filteraction={action}";

    private static string BlockFilter(IpRange range) => $"{Source(range)} dstaddr=me protocol=any mirrored=yes";

    // srcmask chỉ nhận 1-32 nên dải IPv6 phải ghi dạng đầu-cuối
    private static string Source(IpRange range) =>
        range.IsIPv4 ? $"srcaddr={range.First} srcmask={range.Prefix}"
        : range.IsSingle ? $"srcaddr={range.First}"
        : $"srcaddr={range.First}-{range.Last}";

    private static void RunStrict(IReadOnlyCollection<string> commands)
    {
        string output = RunScript(commands);
        if (ErrorCodeRegex().IsMatch(output)) throw new InvalidOperationException($"IPsec: {output.Trim()}");
    }

    private static string RunScript(IReadOnlyCollection<string> commands)
    {
        // Chạy cả loạt bằng một file lệnh, nhanh hơn nhiều so với gọi netsh cho từng IP
        // Không dùng thư mục Temp: trong phiên RDP nó là Temp\<số phiên>, có thể đã bị trình dọn rác xóa mất
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VPSManager");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"ipsec-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(file, commands.Select(command => "ipsec static " + command), Encoding.ASCII);
            return Run("netsh.exe", "-f", file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private static void EnsureServiceRunning()
    {
        // Phải tự chạy cùng Windows thì khởi động lại VPS vẫn còn chặn
        Run("sc.exe", "config", "PolicyAgent", "start=", "auto");
        if (IsServiceRunning("PolicyAgent")) return;
        string output = Run("net.exe", "start", "PolicyAgent");
        if (!IsServiceRunning("PolicyAgent"))
            throw new InvalidOperationException($"Không bật được IPsec Policy Agent. Hãy kiểm tra dịch vụ BFE.\n{output.Trim()}");
    }

    public static bool IsServiceRunning(string name) => Run("sc.exe", "query", name).Contains("RUNNING", StringComparison.Ordinal);

    private static string Run(string fileName, params string[] arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, fileName))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Không chạy được {fileName}");
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    private static string? GetActivePolicyName()
    {
        using var store = Registry.LocalMachine.OpenSubKey(PolicyStoreKey);
        if (store?.GetValue("ActivePolicy") is not string path || path.Length == 0) return null;
        using var policy = store.OpenSubKey(path[(path.LastIndexOf('\\') + 1)..]);
        return policy?.GetValue("ipsecName") as string;
    }

    private static bool HasOwnObjects()
    {
        using var store = Registry.LocalMachine.OpenSubKey(PolicyStoreKey);
        if (store == null) return false;
        foreach (string name in store.GetSubKeyNames().Where(name => name.StartsWith("ipsecFilter{", StringComparison.OrdinalIgnoreCase)))
        {
            using var key = store.OpenSubKey(name);
            if (key?.GetValue("ipsecName") is BlockList or AllowRdpList or DenyRdpList) return true;
        }
        return false;
    }
}
