using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VPSManager.Services;
using VPSManager.Updates;

namespace VPSManager.ViewModels;

/// <summary>Thứ tự phải khớp với các mục menu trong MainWindow.axaml.</summary>
public enum AppPage
{
    Dashboard,
    Security,
    Account,
    LoginHistory
}

public partial class MainWindowViewModel : ViewModelBase
{
    [ObservableProperty] private bool _isAdmin;
    [ObservableProperty] private int _selectedPageIndex;

    public string AppVersion => UpdateService.AppVersionText;

    public VpsTabViewModel VpsTab { get; }
    public SecurityTabViewModel SecurityTab { get; }
    public LoginLogsTabViewModel LoginLogsTab { get; }
    public UpdateViewModel Update { get; }

    public MainWindowViewModel()
    {
        IsAdmin = AdminService.Instance.IsRunningAsAdmin();
        VpsTab = new VpsTabViewModel();
        SecurityTab = new SecurityTabViewModel();
        LoginLogsTab = new LoginLogsTabViewModel();
        Update = new UpdateViewModel(new UpdateService("VPSManager.exe"), () => VpsTab.Cleanup.IsBusy);
    }

    [RelayCommand]
    private void RunAsAdmin() => AdminService.Instance.RestartAsAdmin();
}
