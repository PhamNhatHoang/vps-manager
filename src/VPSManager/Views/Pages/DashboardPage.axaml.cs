using System;
using Avalonia.Controls;

namespace VPSManager.Views.Pages;

public partial class DashboardPage : UserControl
{
    // Thấp hơn mức này thì cuộn cả trang thay vì bóp nhỏ danh sách hoạt động
    private const double MinLayoutHeight = 540;

    public DashboardPage()
    {
        InitializeComponent();
        Scroller.SizeChanged += (_, e) =>
            Layout.Height = Math.Max(MinLayoutHeight, e.NewSize.Height) - Layout.Margin.Top - Layout.Margin.Bottom;
    }
}
