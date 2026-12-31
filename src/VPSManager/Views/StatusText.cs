using Avalonia.Data.Converters;

namespace VPSManager.Views;

public static class StatusText
{
    public static readonly IValueConverter OnOff =
        new FuncValueConverter<bool, string>(on => on ? "Đang bật" : "Đang tắt");

    public static readonly IValueConverter OnlineOffline =
        new FuncValueConverter<bool, string>(online => online ? "Online" : "Mất mạng");
}
