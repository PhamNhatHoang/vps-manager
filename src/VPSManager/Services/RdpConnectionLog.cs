using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using VPSManager.Utilities;

namespace VPSManager.Services;

/// <summary>
/// IP của từng kết nối RDP, đọc từ nhật ký RdpCoreTS. Khi client dùng NLA (hiện popup nhập mật khẩu),
/// Windows Server 2012 R2 trở xuống để trống IP trong bản ghi đăng nhập sai 4625, nên phải dò IP ở đây.
/// </summary>
public partial class RdpConnectionLog
{
    private const string LogName = "Microsoft-Windows-RemoteDesktopServices-RdpCoreTS/Operational";
    private const int WrongPasswordEvent = 140;
    private const int MaxEntries = 5000;
    private static readonly TimeSpan FailureGap = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ConnectionGap = TimeSpan.FromSeconds(10);

    [GeneratedRegex(@"<Data Name=['""](?:ClientIP|IPString)['""]>([^<]+)</Data>")]
    private static partial Regex ClientRegex();

    private readonly object _lock = new();
    private readonly List<(DateTime Time, string Ip, bool IsFailure)> _entries = [];
    private long _lastRecordId;

    /// <summary>Đọc thêm các kết nối mới từ lần gọi trước.</summary>
    public void Update()
    {
        lock (_lock)
        {
            try
            {
                var query = new EventLogQuery(LogName, PathType.LogName, "*[System[(EventID=131 or EventID=140)]]") { ReverseDirection = true };
                using var reader = new EventLogReader(query);
                long newestId = _lastRecordId;
                bool isNewest = true;
                for (int i = 0; i < MaxEntries && reader.ReadEvent() is { } record; i++)
                {
                    using (record)
                    {
                        long id = record.RecordId ?? 0;
                        if (id == _lastRecordId) break;
                        if (isNewest) newestId = id;
                        isNewest = false;
                        if (ParseClient(record.ToXml()) is { } ip) Add(record.TimeCreated ?? DateTime.Now, ip, record.Id == WrongPasswordEvent);
                    }
                }
                _lastRecordId = newestId;
                if (_entries.Count > MaxEntries)
                {
                    _entries.Sort((a, b) => a.Time.CompareTo(b.Time));
                    _entries.RemoveRange(0, _entries.Count - MaxEntries);
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"Không đọc được nhật ký kết nối RDP: {ex.Message}");
            }
        }
    }

    internal static string? ParseClient(string xml)
    {
        var match = ClientRegex().Match(xml);
        if (!match.Success || !IPEndPoint.TryParse(match.Groups[1].Value.Trim(), out var client)) return null;
        var address = client.Address.IsIPv4MappedToIPv6 ? client.Address.MapToIPv4() : client.Address;
        return IPAddress.IsLoopback(address) ? null : address.ToString();
    }

    internal void Add(DateTime time, string ip, bool isFailure)
    {
        lock (_lock) _entries.Add((time, ip, isFailure));
    }

    /// <summary>IP gây ra lần đăng nhập sai lúc <paramref name="time"/>. Có hơn một IP phù hợp thì trả về null, vì đoán sai là chặn nhầm người.</summary>
    public string? FindIp(DateTime time)
    {
        lock (_lock)
        {
            var failures = _entries.Where(x => x.IsFailure && (x.Time - time).Duration() <= FailureGap).Select(x => x.Ip).Distinct().Take(2).ToList();
            if (failures.Count > 0) return failures.Count == 1 ? failures[0] : null;

            var connections = _entries.Where(x => !x.IsFailure && x.Time <= time.AddSeconds(1) && x.Time >= time - ConnectionGap)
                .Select(x => x.Ip).Distinct().Take(2).ToList();
            return connections.Count == 1 ? connections[0] : null;
        }
    }
}
