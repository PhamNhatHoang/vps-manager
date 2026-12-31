using System;
using System.Collections.Generic;
using System.Linq;

namespace VPSManager.Services;

public readonly record struct FailedLogin(long RecordId, DateTime Time, string Ip);

/// <summary>Đếm số lần đăng nhập sai của từng IP trong 30 phút gần nhất. Không giới hạn số bản ghi.</summary>
public class FailedLoginCounter
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    private readonly object _lock = new();
    private readonly Dictionary<string, List<DateTime>> _failures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _forgivenAt = new(StringComparer.OrdinalIgnoreCase);

    public void Add(IEnumerable<FailedLogin> logins)
    {
        lock (_lock)
        {
            foreach (var login in logins)
            {
                if (!_failures.TryGetValue(login.Ip, out var times)) _failures[login.Ip] = times = [];
                times.Add(login.Time);
            }
        }
    }

    /// <summary>Bỏ qua các lần sai trước lúc gỡ chặn, nếu không IP vừa gỡ sẽ bị chặn lại ngay.</summary>
    public void Forgive(string ip, DateTime now)
    {
        lock (_lock) _forgivenAt[ip] = now;
    }

    public List<(string Ip, int Count)> GetOverLimit(int threshold, DateTime now)
    {
        DateTime oldest = now - Window;
        lock (_lock)
        {
            foreach (string ip in _forgivenAt.Where(x => x.Value < oldest).Select(x => x.Key).ToList()) _forgivenAt.Remove(ip);

            foreach (var (ip, times) in _failures.ToList())
            {
                bool isForgiven = _forgivenAt.TryGetValue(ip, out DateTime forgivenAt);
                times.RemoveAll(t => t < oldest || (isForgiven && t <= forgivenAt));
                if (times.Count == 0) _failures.Remove(ip);
            }

            return _failures.Where(x => x.Value.Count >= threshold).Select(x => (x.Key, x.Value.Count)).ToList();
        }
    }
}
