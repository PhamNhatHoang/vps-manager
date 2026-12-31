using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using DownloadTools.ViewModels;

namespace DownloadTools.Views;

public partial class MainWindow : Window
{
    private const double MinCardWidth = 260;

    public MainWindow()
    {
        InitializeComponent();
        ToolList.SizeChanged += (_, e) => UpdateColumns(e.NewSize.Width);
    }

    // Cửa sổ rộng thì hiện nhiều cột hơn
    private void UpdateColumns(double width)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.Columns = Math.Max(1, (int)(width / MinCardWidth));
        }
    }

    public Task<bool> ShowConfirmDialog(string title, string content) => Dialog.ShowConfirm(title, content);
}
