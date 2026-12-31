using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.IO;
using VPSManager.Models;

namespace VPSManager.Services;

public class EventLogService
{
    private static readonly Lazy<EventLogService> LazyInstance = new(() => new EventLogService());
    public static EventLogService Instance => LazyInstance.Value;

    private EventLogService() 
    {
        EnableLogonAuditing();
    }

    private static void EnableLogonAuditing()
    {
        try
        {
            if (AdminService.Instance.IsRunningAsAdmin())
            {
                // Kích hoạt audit logon qua GUID (ngôn ngữ độc lập)
                var psi = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "auditpol.exe",
                    Arguments = "/set /subcategory:\"{0CCE9215-69AE-11D9-BED3-505054503030}\" /success:enable /failure:enable",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = System.Diagnostics.Process.Start(psi);
                proc?.WaitForExit();
                
                // Fallback bằng tên tiếng Anh nếu GUID không thành công
                if (proc == null || proc.ExitCode != 0)
                {
                    var psi2 = new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = "auditpol.exe",
                        Arguments = "/set /subcategory:\"Logon\" /success:enable /failure:enable",
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc2 = System.Diagnostics.Process.Start(psi2);
                    proc2?.WaitForExit();
                }
                Utilities.Logger.Info("Đã kích hoạt chính sách ghi nhận logon audit qua auditpol.exe");
            }
        }
        catch (Exception ex)
        {
            Utilities.Logger.Warn($"Không thể kích hoạt Audit Logon Policy: {ex.Message}");
        }
    }

    // Regex trích xuất XML hiệu năng cao, tương thích hoàn toàn với Native AOT
    private static readonly Regex UserRegex = new(@"<User>([^<]*)</User>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex AddressRegex = new(@"<Address>([^<]*)</Address>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Regex phục vụ đọc Security log (Event 4625)
    private static readonly Regex TargetUserRegex = new(@"<Data\s+Name=[""']TargetUserName[""']\s*>([^<]*)</Data>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex IpAddressRegex = new(@"<Data\s+Name=[""']IpAddress[""']\s*>([^<]*)</Data>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public List<LoginLogItem> GetRdpLogins(out string statusMessage, int maxCount = 200)
    {
        var logs = new List<LoginLogItem>();
        statusMessage = "Thành công";
        var warnings = new List<string>();
        _connections.Update();

        try
        {
            // Nguồn 1: Quét từ LocalSessionManager/Operational (21: Đăng nhập thành công, 25: Kết nối lại phiên)
            try
            {
                string queryText = "*[System[(EventID=21 or EventID=25)]]";
                var query = new EventLogQuery("Microsoft-Windows-TerminalServices-LocalSessionManager/Operational", PathType.LogName, queryText)
                {
                    ReverseDirection = true
                };

                using var reader = new EventLogReader(query);
                EventRecord? record;

                while ((record = reader.ReadEvent()) != null && logs.Count < maxCount)
                {
                    using (record)
                    {
                        string xml = record.ToXml();
                        string rawUser = ExtractXmlValue(xml, UserRegex);
                        if (rawUser.Contains('\\'))
                        {
                            rawUser = rawUser.Split('\\')[^1];
                        }
                        
                        string ip = ExtractXmlValue(xml, AddressRegex);
                        if (string.IsNullOrEmpty(ip) || ip.Trim() == "-" || ip.ToUpper() == "LOCAL")
                        {
                            ip = "Local Console";
                        }

                        string action = "Success";

                        logs.Add(new LoginLogItem(
                            TimeCreated: record.TimeCreated ?? DateTime.Now,
                            IpAddress: ip,
                            Username: rawUser,
                            Action: action,
                            IsSuccess: true,
                            RecordId: record.RecordId ?? 0
                        ));
                    }
                }
            }
            catch (Exception ex)
            {
                string msg = $"LocalSessionManager: {ex.Message}";
                warnings.Add(msg);
                Utilities.Logger.Warn(msg);
            }

            // Nguồn 2: Quét từ Security Log (Event ID 4625 - Đăng nhập thất bại)
            try
            {
                string queryText = "*[System[(EventID=4625)]]";
                var query = new EventLogQuery("Security", PathType.LogName, queryText)
                {
                    ReverseDirection = true
                };

                using var reader = new EventLogReader(query);
                EventRecord? record;
                int countSecurity = 0;

                while ((record = reader.ReadEvent()) != null && countSecurity < maxCount)
                {
                    using (record)
                    {
                        // Bỏ qua tài khoản hệ thống
                        if (ParseFailedLogin(record) is not var (rawUser, ip)) continue;

                        logs.Add(new LoginLogItem(
                            TimeCreated: record.TimeCreated ?? DateTime.Now,
                            IpAddress: ip,
                            Username: rawUser,
                            Action: "Fail",
                            IsSuccess: false,
                            RecordId: record.RecordId ?? 0
                        ));
                        countSecurity++;
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                string msg = "Cần quyền Administrator.";
                warnings.Add(msg);
                Utilities.Logger.Warn(msg);
            }
            catch (Exception ex)
            {
                string msg = $"Security Log: {ex.Message}";
                warnings.Add(msg);
                Utilities.Logger.Warn(msg);
            }

            // Sắp xếp gộp toàn bộ bản ghi theo thời gian tạo mới nhất và giới hạn số lượng hiển thị
            logs = logs.OrderByDescending(x => x.TimeCreated).Take(maxCount).ToList();
            
            if (warnings.Count > 0)
            {
                statusMessage = string.Join(" | ", warnings);
            }
        }
        catch (Exception ex)
        {
            statusMessage = $"Lỗi đọc Event Log: {ex.Message}";
            Utilities.Logger.Error("Lỗi đọc Event Log tổng thể", ex);
        }

        return logs;
    }

    /// <summary>
    /// Đọc các lần đăng nhập sai mới hơn bản ghi <paramref name="lastRecordId"/> và không cũ hơn <paramref name="since"/>.
    /// Trả về cả ID bản ghi mới nhất để lần sau đọc tiếp từ đó.
    /// </summary>
    public (List<FailedLogin> Logins, long LastRecordId) ReadFailedLogins(DateTime since, long lastRecordId)
    {
        var logins = new List<FailedLogin>();
        long newestId = lastRecordId;
        _connections.Update();
        var query = new EventLogQuery("Security", PathType.LogName, "*[System[(EventID=4625)]]") { ReverseDirection = true };
        using var reader = new EventLogReader(query);

        bool isNewest = true;
        while (reader.ReadEvent() is { } record)
        {
            using (record)
            {
                long id = record.RecordId ?? 0;
                DateTime time = record.TimeCreated ?? DateTime.Now;
                if (id == lastRecordId || time < since) break;
                if (isNewest) newestId = id;
                isNewest = false;

                if (ParseFailedLogin(record) is var (_, ip) && ip != UnknownIp) logins.Add(new FailedLogin(id, time, ip));
            }
        }
        return (logins, newestId);
    }

    /// <summary>IP của 200 lần đăng nhập RDP thành công gần nhất.</summary>
    public HashSet<IPAddress> GetSuccessfulLoginIps()
    {
        var ips = new HashSet<IPAddress>();
        try
        {
            var query = new EventLogQuery("Microsoft-Windows-TerminalServices-LocalSessionManager/Operational", PathType.LogName,
                "*[System[(EventID=21 or EventID=25)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < 200 && reader.ReadEvent() is { } record; i++)
            {
                using (record)
                {
                    if (IPAddress.TryParse(ExtractXmlValue(record.ToXml(), AddressRegex), out var address)) ips.Add(address);
                }
            }
        }
        catch (Exception ex)
        {
            Utilities.Logger.Warn($"Không đọc được lịch sử đăng nhập thành công: {ex.Message}");
        }
        return ips;
    }

    private static readonly Regex LogonTypeRegex = new(@"<Data\s+Name=[""']LogonType[""']\s*>([^<]*)</Data>", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private readonly RdpConnectionLog _connections = new();

    private const string UnknownIp = "Không rõ";

    /// <summary>Trả về null nếu bản ghi không có tên tài khoản.</summary>
    private (string User, string Ip)? ParseFailedLogin(EventRecord record)
    {
        string xml = record.ToXml();
        string user = ExtractXmlValue(xml, TargetUserRegex);
        if (user.Contains('\\')) user = user.Split('\\')[^1];
        if (string.IsNullOrEmpty(user) || user == "-" || user == "$") return null;

        string ip = ExtractXmlValue(xml, IpAddressRegex);
        if (string.IsNullOrEmpty(ip) || ip == "-")
        {
            // Chỉ dò cho đăng nhập qua mạng (3) hoặc RDP (10), không phải tác vụ chạy trên chính VPS
            bool isRemote = ExtractXmlValue(xml, LogonTypeRegex) is "3" or "10";
            ip = (isRemote && record.TimeCreated is { } time ? _connections.FindIp(time) : null) ?? UnknownIp;
        }
        else if (ip == "127.0.0.1" || ip == "::1") ip = UnknownIp;
        return (user, ip);
    }

    private static string ExtractXmlValue(string xml, Regex regex)
    {
        var match = regex.Match(xml);
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }
}
