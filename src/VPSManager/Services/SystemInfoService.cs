using System;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using VPSManager.Models;

namespace VPSManager.Services;

public partial class SystemInfoService
{
    private static readonly Lazy<SystemInfoService> LazyInstance = new(() => new SystemInfoService());
    public static SystemInfoService Instance => LazyInstance.Value;

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        public readonly ulong ToUlong()
        {
            return ((ulong)dwHighDateTime << 32) | dwLowDateTime;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;

        public MEMORYSTATUSEX()
        {
            dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>();
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemTimes(
        out FILETIME lpIdleTime,
        out FILETIME lpKernelTime,
        out FILETIME lpUserTime
    );

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private readonly object _syncLock = new();
    private FILETIME _prevIdleTime;
    private FILETIME _prevKernelTime;
    private FILETIME _prevUserTime;
    private bool _hasPrevTimes;
    private double _lastCpuUsage;

    private SystemInfoService()
    {
        // Khởi tạo các giá trị thời gian ban đầu
        lock (_syncLock)
        {
            if (GetSystemTimes(out _prevIdleTime, out _prevKernelTime, out _prevUserTime))
            {
                _hasPrevTimes = true;
            }
        }
    }

    public VpsInfo GetCurrentVpsInfo()
    {
        double cpuUsage = _lastCpuUsage;
        lock (_syncLock)
        {
            if (GetSystemTimes(out var idleTime, out var kernelTime, out var userTime))
            {
                if (_hasPrevTimes)
                {
                    ulong prevIdle = _prevIdleTime.ToUlong();
                    ulong prevKernel = _prevKernelTime.ToUlong();
                    ulong prevUser = _prevUserTime.ToUlong();

                    ulong currIdle = idleTime.ToUlong();
                    ulong currKernel = kernelTime.ToUlong();
                    ulong currUser = userTime.ToUlong();

                    if (currKernel >= prevKernel && currUser >= prevUser && currIdle >= prevIdle)
                    {
                        ulong kernelDelta = currKernel - prevKernel;
                        ulong userDelta = currUser - prevUser;
                        ulong idleDelta = currIdle - prevIdle;
                        ulong totalDelta = kernelDelta + userDelta;

                        if (totalDelta > 0)
                        {
                            if (idleDelta <= totalDelta)
                            {
                                ulong activeDelta = totalDelta - idleDelta;
                                cpuUsage = Math.Clamp((double)activeDelta * 100.0 / totalDelta, 0.0, 100.0);
                                _lastCpuUsage = cpuUsage;
                            }
                        }
                    }
                }

                _prevIdleTime = idleTime;
                _prevKernelTime = kernelTime;
                _prevUserTime = userTime;
                _hasPrevTimes = true;
            }
        }

        var memory = ReadMemoryStatus();
        var (diskUsage, diskFreeGb) = ReadSystemDrive();

        return new VpsInfo(
            CpuUsagePercentage: Math.Round(cpuUsage, 1),
            RamUsagePercentage: memory.dwMemoryLoad,
            RamFreeGb: memory.ullAvailPhys / BytesPerGb,
            RamTotalGb: memory.ullTotalPhys / BytesPerGb,
            DiskUsagePercentage: diskUsage,
            DiskFreeGb: diskFreeGb,
            RdpPort: RdpService.Instance.GetCurrentRdpPort(),
            Uptime: TimeSpan.FromMilliseconds(Environment.TickCount64),
            IsOnline: NetworkInterface.GetIsNetworkAvailable()
        );
    }

    private const double BytesPerGb = 1024.0 * 1024.0 * 1024.0;

    /// <summary>Tên ổ chứa Windows, ví dụ "C:".</summary>
    public static string SystemDriveName { get; } =
        (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');

    /// <summary>Tên Windows dễ đọc, ví dụ "Windows Server 2022 Datacenter".</summary>
    public static string OsDisplayName { get; } = ReadOsDisplayName();

    /// <summary>RAM vật lý toàn máy đang dùng, tính bằng byte.</summary>
    public static long GetUsedMemoryBytes()
    {
        var memory = ReadMemoryStatus();
        return (long)(memory.ullTotalPhys - memory.ullAvailPhys);
    }

    private static MEMORYSTATUSEX ReadMemoryStatus()
    {
        var status = new MEMORYSTATUSEX();
        GlobalMemoryStatusEx(ref status);
        return status;
    }

    private static (double UsedPercentage, double FreeGb) ReadSystemDrive()
    {
        try
        {
            var drive = new DriveInfo(SystemDriveName);
            double used = 100.0 * (drive.TotalSize - drive.TotalFreeSpace) / drive.TotalSize;
            return (used, drive.AvailableFreeSpace / BytesPerGb);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static string ReadOsDisplayName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key?.GetValue("ProductName") is string name)
            {
                // Registry của Windows 11 vẫn ghi "Windows 10", phân biệt bằng số build
                return Environment.OSVersion.Version.Build >= 22000 ? name.Replace("Windows 10", "Windows 11") : name;
            }
        }
        catch
        {
            // Dùng tên mặc định bên dưới
        }
        return RuntimeInformation.OSDescription;
    }
}
