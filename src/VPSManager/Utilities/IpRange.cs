using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace VPSManager.Utilities;

/// <summary>Một IP hoặc một dải CIDR, IPv4 hay IPv6.</summary>
public sealed class IpRange
{
    private readonly byte[] _first;
    private readonly byte[] _last;

    public IPAddress First => new(_first);
    public IPAddress Last => new(_last);
    public int Prefix { get; }
    public bool IsIPv4 => _first.Length == 4;
    public bool IsSingle => Prefix == _first.Length * 8;

    private IpRange(byte[] address, int prefix)
    {
        Prefix = prefix;
        _first = (byte[])address.Clone();
        _last = (byte[])address.Clone();
        for (int bit = prefix; bit < address.Length * 8; bit++)
        {
            byte mask = (byte)(0x80 >> (bit % 8));
            _first[bit / 8] &= (byte)~mask;
            _last[bit / 8] |= mask;
        }
    }

    /// <summary>Trả về null nếu sai định dạng. Không nhận /0 vì như vậy là toàn bộ Internet.</summary>
    public static IpRange? TryParse(string? text)
    {
        string[] parts = (text ?? string.Empty).Trim().Split('/');
        if (parts.Length > 2 || !IPAddress.TryParse(parts[0], out var address)) return null;
        // IPAddress chấp nhận cả "1.2" (thành 1.0.0.2), dễ chặn nhầm IP khác
        if (address.AddressFamily == AddressFamily.InterNetwork && parts[0].Count(c => c == '.') != 3) return null;

        byte[] bytes = address.GetAddressBytes();
        int prefix = bytes.Length * 8;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out prefix) || prefix < 1 || prefix > bytes.Length * 8)) return null;
        return new IpRange(bytes, prefix);
    }

    public bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        byte[] bytes = address.GetAddressBytes();
        return bytes.Length == _first.Length
            && bytes.AsSpan().SequenceCompareTo(_first) >= 0
            && bytes.AsSpan().SequenceCompareTo(_last) <= 0;
    }

    public override string ToString() => IsSingle ? First.ToString() : $"{First}/{Prefix}";
}
