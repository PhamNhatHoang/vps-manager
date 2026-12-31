using System;

namespace VPSManager.Models;

public record VpsInfo(
    double CpuUsagePercentage,
    double RamUsagePercentage,
    double RamFreeGb,
    double RamTotalGb,
    double DiskUsagePercentage,
    double DiskFreeGb,
    int RdpPort,
    TimeSpan Uptime,
    bool IsOnline
);
