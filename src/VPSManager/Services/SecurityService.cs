using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using VPSManager.Models;
using VPSManager.Utilities;

namespace VPSManager.Services;

public class SecurityService
{
    private static readonly Lazy<SecurityService> LazyInstance = new(() => new SecurityService());
    public static SecurityService Instance => LazyInstance.Value;

    private readonly List<BlockedIpItem> _blockedIps = new();
    private readonly object _lock = new();
    private readonly FailedLoginCounter _failedLogins = new();
    private readonly object _autoBlockLock = new();
    private long _lastFailedRecordId;
    private readonly object _ipsecLock = new();
    private bool _isApplied;
    private List<IpRange> _allowedForRdp = [];
    private static readonly string BlockedIpsCacheFile = Path.Combine(AppContext.BaseDirectory, "blocked_ips.json");

    private SecurityService()
    {
        LoadBlockedIpsCache();
        EnsureRdpCompatibility();
    }

    public void EnsureRdpCompatibility()
    {
        try
        {
            if (AdminService.Instance.IsRunningAsAdmin())
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp", true);
                if (key != null)
                {
                    key.SetValue("UserAuthentication", 0, RegistryValueKind.DWord);
                    key.SetValue("SecurityLayer", 0, RegistryValueKind.DWord);
                }

                using var tsKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server", true);
                tsKey?.SetValue("fDenyTSConnections", 0, RegistryValueKind.DWord);

                using var credSspKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\CredSSP\Parameters", true);
                credSspKey?.SetValue("AllowEncryptionOracle", 2, RegistryValueKind.DWord);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không thể cấu hình tự động RDP compatibility: {ex.Message}");
        }
    }

    // --- 1. CHẶN IP ---

    /// <summary>Lý do chưa chặn được bằng IPsec, rỗng nếu mọi thứ bình thường.</summary>
    public string ProtectionError { get; private set; } = string.Empty;

    public List<BlockedIpItem> GetBlockedIps()
    {
        lock (_lock)
        {
            return _blockedIps.OrderByDescending(x => x.BlockedAt).ToList();
        }
    }

    /// <summary>
    /// Áp dụng danh sách đã lưu vào IPsec, chạy một lần mỗi khi mở ứng dụng.
    /// Bản cũ chặn bằng Windows Firewall nên có thể chưa từng có tác dụng. Vì vậy bỏ qua những gì sẽ ngắt phiên RDP đang mở.
    /// </summary>
    public void EnsureApplied()
    {
        lock (_ipsecLock)
        {
            if (_isApplied || !AdminService.Instance.IsRunningAsAdmin()) return;

            var sessions = GetConnectedLoginIps();
            List<BlockedIpItem> inUse;
            lock (_lock)
            {
                inUse = _blockedIps.Where(x => IpRange.TryParse(x.IpAddress) is { } range && sessions.Any(range.Contains)).ToList();
                if (inUse.Count > 0)
                {
                    _blockedIps.RemoveAll(inUse.Contains);
                    SaveBlockedIpsCache();
                }
            }
            foreach (var item in inUse)
                ActivityService.Instance.Add(ActivityService.Security, $"Gỡ chặn {item.IpAddress} vì đang đăng nhập", false);

            var settings = SettingsService.Instance.Settings;
            _allowedForRdp = settings.WhitelistOnlyEnabled ? ParseList(settings.WhitelistIps) : [];
            if (_allowedForRdp.Count > 0 && FindUncovered(_allowedForRdp, sessions).Count > 0)
            {
                _allowedForRdp = [];
                settings.WhitelistOnlyEnabled = false;
                SettingsService.Instance.SaveSettings();
                ActivityService.Instance.Add(ActivityService.Security, "Tắt giới hạn IP vì thiếu IP đang đăng nhập", false);
            }

            TryRebuild(out _);
        }
    }

    public static List<IpRange> ParseList(string text) =>
        text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(IpRange.TryParse).OfType<IpRange>().ToList();

    /// <summary>Các IP đang kết nối RDP và đã đăng nhập thành công, không tính bên đang dò mật khẩu.</summary>
    public static List<IPAddress> GetConnectedLoginIps()
    {
        int port = RdpService.Instance.GetCurrentRdpPort();
        var connected = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
            .Where(x => x.LocalEndPoint.Port == port && x.State == TcpState.Established)
            .Select(x => x.RemoteEndPoint.Address.IsIPv4MappedToIPv6 ? x.RemoteEndPoint.Address.MapToIPv4() : x.RemoteEndPoint.Address)
            .ToHashSet();
        if (connected.Count == 0) return [];
        connected.IntersectWith(EventLogService.Instance.GetSuccessfulLoginIps());
        return connected.ToList();
    }

    public static List<IPAddress> FindUncovered(IReadOnlyCollection<IpRange> allowed, IEnumerable<IPAddress> addresses) =>
        addresses.Where(address => !allowed.Any(range => range.Contains(address))).ToList();

    private bool TryRebuild(out string error, params int[] extraRdpPorts)
    {
        error = string.Empty;
        try
        {
            List<IpRange> blocked;
            lock (_lock) blocked = _blockedIps.Select(x => IpRange.TryParse(x.IpAddress)).OfType<IpRange>().ToList();
            IpsecService.Rebuild(blocked, _allowedForRdp, [RdpService.Instance.GetCurrentRdpPort(), .. extraRdpPorts]);
            _isApplied = true;
        }
        catch (Exception ex)
        {
            _isApplied = false;
            error = ex.Message;
            Logger.Error("Không áp dụng được IPsec", ex);
        }
        ProtectionError = error;
        return error.Length == 0;
    }

    public bool BlockIp(string ip, string reason, int failedAttempts, out string error)
    {
        ip = ip.Trim();
        if (IpRange.TryParse(ip) is not { } range)
        {
            error = $"'{ip}' không phải IP hợp lệ.";
            return false;
        }
        if (range.Contains(IPAddress.Loopback) || range.Contains(IPAddress.IPv6Loopback))
        {
            error = "Đây là IP của chính máy này.";
            return false;
        }
        if (!AdminService.Instance.IsRunningAsAdmin())
        {
            error = "Cần quyền Administrator.";
            return false;
        }

        lock (_ipsecLock)
        {
            EnsureApplied();
            ip = range.ToString();
            var item = new BlockedIpItem(ip, DateTime.Now, failedAttempts, reason);
            BlockedIpItem? previous;
            bool hadOthers;
            lock (_lock)
            {
                previous = _blockedIps.FirstOrDefault(x => x.IpAddress.Equals(ip, StringComparison.OrdinalIgnoreCase));
                if (previous != null) _blockedIps.Remove(previous);
                hadOthers = _blockedIps.Count > 0;
                _blockedIps.Add(item);
            }

            // Thêm riêng IP mới cho nhanh. Chưa có gì để thêm vào hoặc bị lỗi thì dựng lại từ đầu
            bool success = _isApplied && IpsecService.IsActive() && hadOthers && previous == null && TryRun(() => IpsecService.AddBlock(range));
            error = string.Empty;
            if (!success && !TryRebuild(out error))
            {
                lock (_lock)
                {
                    _blockedIps.Remove(item);
                    if (previous != null) _blockedIps.Add(previous);
                }
                return false;
            }

            lock (_lock) SaveBlockedIpsCache();
            Logger.Info($"[BẢO MẬT] Đã chặn IP: {ip} - Lý do: {reason}");
            return true;
        }
    }

    public bool UnblockIp(string ip, out string error) => Unblock(x => x.IpAddress.Equals(ip.Trim(), StringComparison.OrdinalIgnoreCase), out error);

    public bool UnblockAllIps(out string error) => Unblock(_ => true, out error);

    private bool Unblock(Func<BlockedIpItem, bool> filter, out string error)
    {
        if (!AdminService.Instance.IsRunningAsAdmin())
        {
            error = "Cần quyền Administrator.";
            return false;
        }

        lock (_ipsecLock)
        {
            EnsureApplied();
            List<BlockedIpItem> removed;
            int remaining;
            lock (_lock)
            {
                removed = _blockedIps.Where(filter).ToList();
                _blockedIps.RemoveAll(removed.Contains);
                remaining = _blockedIps.Count;
            }

            error = string.Empty;
            bool success = _isApplied && IpsecService.IsActive() && removed.Count == 1 && remaining > 0
                && IpRange.TryParse(removed[0].IpAddress) is { } range && TryRun(() => IpsecService.RemoveBlock(range));
            if (!success && !TryRebuild(out error))
            {
                lock (_lock) _blockedIps.AddRange(removed);
                return false;
            }

            foreach (var item in removed)
            {
                _failedLogins.Forgive(item.IpAddress, DateTime.Now);
                RemoveLegacyFirewallRule(item.IpAddress);
                Logger.Info($"[BẢO MẬT] Đã mở chặn IP: {item.IpAddress}");
            }
            lock (_lock) SaveBlockedIpsCache();
            return true;
        }
    }

    private static bool TryRun(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Sửa IPsec trực tiếp không được, sẽ dựng lại: {ex.Message}");
            return false;
        }
    }

    /// <summary>Bản trước 2.0 chặn bằng Windows Firewall, gỡ chặn thì phải xóa cả rule đó.</summary>
    private static void RemoveLegacyFirewallRule(string ip) =>
        RunFirewallCommand("delete", "rule", $"name=VPSManager_Block_{ip.Replace(':', '_').Replace('/', '_')}");

    private static void RunFirewallCommand(params string[] arguments)
    {
        try
        {
            var info = new ProcessStartInfo("netsh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            foreach (string argument in (string[])["advfirewall", "firewall", .. arguments]) info.ArgumentList.Add(argument);
            using var process = Process.Start(info);
            process?.StandardOutput.ReadToEnd();
            process?.WaitForExit();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không dọn được rule Windows Firewall cũ: {ex.Message}");
        }
    }

    public int CheckAndAutoBlockBruteForceIps(int threshold)
    {
        if (threshold <= 0) threshold = 5;
        int blockedCount = 0;

        // Lượt trước còn đang chặn IP thì bỏ qua lượt này, tránh đếm trùng
        if (!Monitor.TryEnter(_autoBlockLock)) return 0;

        try
        {
            // Mỗi lượt chỉ đọc các bản ghi mới, bộ đếm giữ đủ 30 phút
            var (logins, lastRecordId) = EventLogService.Instance.ReadFailedLogins(DateTime.Now - FailedLoginCounter.Window, _lastFailedRecordId);
            _failedLogins.Add(logins);
            _lastFailedRecordId = lastRecordId;
            var recentFails = _failedLogins.GetOverLimit(threshold, DateTime.Now);

            List<IPAddress>? sessions = null;
            foreach (var fail in recentFails)
            {
                bool alreadyBlocked;
                lock (_lock)
                {
                    alreadyBlocked = _blockedIps.Any(x => x.IpAddress.Equals(fail.Ip, StringComparison.OrdinalIgnoreCase));
                }

                // Chủ VPS gõ sai vài lần rồi vào được, hoặc dùng chung mạng với máy gõ sai: không được ngắt phiên của họ
                if (!alreadyBlocked)
                {
                    sessions ??= GetConnectedLoginIps();
                    if (IpRange.TryParse(fail.Ip) is { } range && sessions.Any(range.Contains)) continue;
                }

                if (!alreadyBlocked)
                {
                    if (BlockIp(fail.Ip, $"Sai {fail.Count} lần trong 30 phút", fail.Count, out string err))
                    {
                        blockedCount++;
                        // Bắn thông báo qua Telegram nếu bật
                        var settings = SettingsService.Instance.Settings;
                        if (settings.TelegramEnabled && !string.IsNullOrWhiteSpace(settings.TelegramLinkCode))
                        {
                            _ = TelegramService.Instance.SendBlockedAsync(settings.TelegramLinkCode, fail.Ip,
                                $"Đăng nhập sai {fail.Count} lần trong 30 phút");
                        }
                    }
                    else
                    {
                        Logger.Warn($"Không tự chặn được {fail.Ip}: {err}");
                        break; // IPsec đang lỗi thì các IP sau cũng vậy, để lượt sau thử lại
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi trong quá trình kiểm tra Auto Block IP", ex);
        }
        finally
        {
            Monitor.Exit(_autoBlockLock);
        }

        return blockedCount;
    }

    // --- 2. GIỚI HẠN IP KẾT NỐI RDP (IP WHITELIST) ---

    /// <summary>Chỉ cho các IP này vào RDP. Danh sách rỗng là mở cho mọi IP.</summary>
    public bool SetAllowedRdpIps(List<IpRange> allowed, out string error)
    {
        if (!AdminService.Instance.IsRunningAsAdmin())
        {
            error = "Cần quyền Administrator.";
            return false;
        }

        lock (_ipsecLock)
        {
            EnsureApplied();
            var previous = _allowedForRdp;
            _allowedForRdp = allowed;
            if (!TryRebuild(out error))
            {
                _allowedForRdp = previous;
                TryRebuild(out _);
                return false;
            }
            // Bản cũ giới hạn ngay trên rule này
            if (allowed.Count == 0) RunFirewallCommand("set", "rule", "name=VPSManager_RDP", "new", "remoteip=any");
            return true;
        }
    }

    /// <summary>Giới hạn IP phải đi theo cổng mới. Giữ cả cổng cũ vì Windows còn dùng nó tới khi khởi động lại.</summary>
    public bool ApplyRdpPortChange(int oldPort, out string error)
    {
        lock (_ipsecLock)
        {
            EnsureApplied();
            error = string.Empty;
            return _allowedForRdp.Count == 0 || TryRebuild(out error, oldPort);
        }
    }

    // --- 3. BẮT BUỘC XÁC THỰC NLA (NETWORK LEVEL AUTHENTICATION) ---

    public bool IsNlaEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp");
            if (key != null)
            {
                var val = key.GetValue("UserAuthentication");
                if (val is int intVal)
                {
                    return intVal == 1;
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Không thể đọc trạng thái NLA từ Registry", ex);
        }
        return false;
    }

    public bool SetNlaEnabled(bool enable, out string error)
    {
        error = string.Empty;
        if (!AdminService.Instance.IsRunningAsAdmin())
        {
            error = "Cần quyền Administrator.";
            return false;
        }

        try
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server\WinStations\RDP-Tcp", true))
            {
                if (key != null)
                {
                    key.SetValue("UserAuthentication", enable ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("SecurityLayer", enable ? 1 : 0, RegistryValueKind.DWord);
                }
            }

            using (var tsKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Terminal Server", true))
            {
                tsKey?.SetValue("fDenyTSConnections", 0, RegistryValueKind.DWord);
            }

            // Sửa lỗi CredSSP Encryption Oracle Remediation
            try
            {
                using var credSspKey = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\CredSSP\Parameters", true);
                credSspKey?.SetValue("AllowEncryptionOracle", 2, RegistryValueKind.DWord);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không thể ghi key CredSSP Parameters: {ex.Message}");
            }

            Logger.Info($"[BẢO MẬT] Đã {(enable ? "Bật" : "Tắt")} bắt buộc xác thực NLA (SecurityLayer: {(enable ? 1 : 0)}).");
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Logger.Error("Lỗi cấu hình NLA", ex);
            return false;
        }
    }

    public bool FixRdpConnectionIssues(out string error)
    {
        return SetNlaEnabled(false, out error);
    }

    // --- LOCAL CACHE PERSISTENCE ---

    private void LoadBlockedIpsCache()
    {
        try
        {
            if (File.Exists(BlockedIpsCacheFile))
            {
                string json = File.ReadAllText(BlockedIpsCacheFile);
                var items = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.ListBlockedIpItem);
                if (items != null)
                {
                    lock (_lock)
                    {
                        _blockedIps.Clear();
                        _blockedIps.AddRange(items);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không thể đọc cache blocked_ips.json: {ex.Message}");
        }
    }

    private void SaveBlockedIpsCache()
    {
        try
        {
            List<BlockedIpItem> list;
            lock (_lock)
            {
                list = _blockedIps.ToList();
            }
            string json = JsonSerializer.Serialize(list, AppJsonSerializerContext.Default.ListBlockedIpItem);
            File.WriteAllText(BlockedIpsCacheFile, json);
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không thể lưu cache blocked_ips.json: {ex.Message}");
        }
    }
}
