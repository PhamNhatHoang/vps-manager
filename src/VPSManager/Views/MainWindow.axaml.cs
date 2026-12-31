using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia.Controls;
using VPSManager.ViewModels;
using VPSManager.Views.Pages;

namespace VPSManager.Views;

public partial class MainWindow : Window
{
    private readonly Dictionary<AppPage, Control> _pages = new();
    private MainWindowViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel != null) _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel = DataContext as MainWindowViewModel;
        _pages.Clear();
        if (_viewModel == null) return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        ShowSelectedPage(_viewModel);
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SelectedPageIndex) && _viewModel != null)
        {
            ShowSelectedPage(_viewModel);
        }
    }

    // Trang chỉ được tạo khi mở lần đầu để tiết kiệm RAM và khởi động nhanh, sau đó giữ lại dùng tiếp
    private void ShowSelectedPage(MainWindowViewModel vm)
    {
        var page = (AppPage)vm.SelectedPageIndex;
        if (!Enum.IsDefined(page)) return;

        if (!_pages.TryGetValue(page, out var view))
        {
            view = page switch
            {
                AppPage.Security => new SecurityPage { DataContext = vm },
                AppPage.Account => new AccountPage { DataContext = vm.VpsTab },
                AppPage.LoginHistory => new LoginHistoryPage { DataContext = vm.LoginLogsTab },
                _ => new DashboardPage { DataContext = vm.VpsTab }
            };
            _pages[page] = view;
        }

        PageHost.Content = view;
    }

    // Các ViewModel gọi hộp thoại qua hai hàm này
    public Task<bool> ShowConfirmDialog(string title, string content) => Dialog.ShowConfirm(title, content);

    public Task<bool> ShowMessageDialog(string title, string content) => Dialog.ShowMessage(title, content);
}
