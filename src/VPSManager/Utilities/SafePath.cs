using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace VPSManager.Utilities;

public static class SafePath
{
    private static readonly int[] BlacklistedPorts = { 0, 135, 139, 445 }; // Chặn các cổng cực kỳ nguy hiểm (SMB, RPC)

    public static bool IsValidPort(int port, out string error)
    {
        error = string.Empty;
        if (port < 1025 || port > 65535)
        {
            error = "Cổng phải từ 1025 đến 65535.";
            return false;
        }

        if (BlacklistedPorts.Contains(port))
        {
            error = $"Cổng {port} dành cho hệ thống, hãy chọn cổng khác.";
            return false;
        }

        return true;
    }

    public static bool IsValidUsername(string username, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(username))
        {
            error = "Hãy nhập tên đăng nhập.";
            return false;
        }

        string trimmed = username.Trim();

        if (trimmed.Length < 3 || trimmed.Length > 20)
        {
            error = $"Tên phải từ 3 đến 20 ký tự (đang có {trimmed.Length}).";
            return false;
        }

        if (!char.IsLetter(trimmed[0]))
        {
            error = "Tên phải bắt đầu bằng chữ cái.";
            return false;
        }

        if (trimmed.Contains(' ') || trimmed.Any(c => c > 127))
        {
            error = "Tên không được có dấu hoặc khoảng trắng.";
            return false;
        }

        if (!Regex.IsMatch(trimmed, @"^[A-Za-z][A-Za-z0-9_-]{2,19}$"))
        {
            error = "Tên chỉ gồm chữ, số, dấu - và _.";
            return false;
        }

        // 2. Chặn các tài khoản hệ thống Windows đặc thù
        string[] blockedSystemNames = { 
            "Administrator", 
            "Guest", 
            "DefaultAccount", 
            "WDAGUtilityAccount", 
            "SYSTEM", 
            "LOCAL", 
            "NETWORK" 
        };

        foreach (var blockedName in blockedSystemNames)
        {
            if (string.Equals(trimmed, blockedName, StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{blockedName}' là tên của hệ thống, hãy chọn tên khác.";
                return false;
            }
        }

        return true;
    }

    public static bool IsValidPassword(string password, string username, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(password))
        {
            error = "Hãy nhập mật khẩu mới.";
            return false;
        }

        if (password.Length < 8 || password.Length > 32)
        {
            error = $"Mật khẩu phải từ 8 đến 32 ký tự (đang có {password.Length}).";
            return false;
        }

        if (password.Contains(' '))
        {
            error = "Mật khẩu không được có khoảng trắng.";
            return false;
        }

        if (password.Any(c => c > 127))
        {
            error = "Mật khẩu không được có dấu tiếng Việt.";
            return false;
        }

        bool hasUpper = password.Any(char.IsUpper);
        bool hasLower = password.Any(char.IsLower);
        bool hasDigit = password.Any(char.IsDigit);
        bool hasSpecial = password.Any(c => !char.IsLetterOrDigit(c) && !char.IsWhiteSpace(c));

        var missing = new System.Collections.Generic.List<string>();
        if (!hasUpper) missing.Add("chữ hoa");
        if (!hasLower) missing.Add("chữ thường");
        if (!hasDigit) missing.Add("chữ số");
        if (!hasSpecial) missing.Add("ký hiệu (VD: @)");

        if (missing.Count > 0)
        {
            error = $"Mật khẩu còn thiếu: {string.Join(", ", missing)}.";
            return false;
        }

        if (!string.IsNullOrEmpty(username) && password.Contains(username, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Mật khẩu không được chứa tên '{username}'.";
            return false;
        }

        return true;
    }
}
