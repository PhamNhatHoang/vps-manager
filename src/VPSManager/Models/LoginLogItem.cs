using System;

namespace VPSManager.Models;

public record LoginLogItem(
    DateTime TimeCreated,
    string IpAddress,
    string Username,
    string Action,
    bool IsSuccess,
    long RecordId
)
{
    public string StatusText => IsSuccess ? "Thành công" : "Thất bại";
    public string StatusColor => IsSuccess ? "#157347" : "#C62828";
}
