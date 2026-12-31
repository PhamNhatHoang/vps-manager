using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VPSManager.Services;
using VPSManager.Utilities;

namespace VPSManager.ViewModels;

public partial class CleanupGroupViewModel(CleanupGroup group) : ObservableObject
{
    public CleanupGroup Group { get; } = group;
    public string Name => Group.Name;
    public string Description => Group.Description;

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private bool _canSelect;
    [ObservableProperty] private string _sizeText = "Đang quét...";

    public long Bytes { get; set; }
}

/// <summary>Bảng dọn rác: quét, cho chọn nhóm, dọn, rồi báo kết quả.</summary>
public partial class CleanupViewModel : ViewModelBase
{
    private enum Stage { Closed, Scanning, Ready, Cleaning, Done }

    private readonly IReadOnlyList<CleanupGroup>? _customGroups;
    private CancellationTokenSource? _cancellation;
    private Stage _stage = Stage.Closed;

    public ObservableCollection<CleanupGroupViewModel> Groups { get; } = [];

    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _cleanButtonText = "Dọn";

    public bool IsOpen => _stage != Stage.Closed;
    public bool IsBusy => _stage is Stage.Scanning or Stage.Cleaning;
    public bool IsCleanVisible => _stage != Stage.Done;
    public string CloseButtonText => _stage switch
    {
        Stage.Cleaning => "Dừng",
        Stage.Done => "Đóng",
        _ => "Hủy"
    };

    public CleanupViewModel(IReadOnlyList<CleanupGroup>? groups = null) => _customGroups = groups;

    public async Task OpenAsync()
    {
        if (IsOpen) return;

        Groups.Clear();
        foreach (var group in _customGroups ?? CleanupService.CreateDefaultGroups())
        {
            var item = new CleanupGroupViewModel(group);
            item.PropertyChanged += OnGroupChanged;
            Groups.Add(item);
        }

        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        SetStage(Stage.Scanning);
        StatusText = "Đang quét, chưa xóa gì.";

        try
        {
            foreach (var item in Groups)
            {
                var found = await Task.Run(() => CleanupService.Scan(item.Group, cancellation.Token));
                if (cancellation.IsCancellationRequested) return;

                item.Bytes = found.Bytes;
                item.SizeText = found.Files == 0 ? "Sạch" : CleanupService.FormatSize(found.Bytes);
                item.CanSelect = found.Files > 0;
                item.IsSelected = item.CanSelect && item.Group.SelectedByDefault;
            }

            SetStage(Stage.Ready);
            StatusText = Groups.Any(g => g.CanSelect)
                ? "File đang dùng sẽ được giữ lại."
                : "Không có gì cần dọn.";
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi quét file rác", ex);
            SetStage(Stage.Done);
            StatusText = $"Không quét được: {ex.Message}";
        }
        finally
        {
            _cancellation = null;
        }
    }

    private bool CanClean() => _stage == Stage.Ready && Groups.Any(g => g.IsSelected);

    [RelayCommand(CanExecute = nameof(CanClean))]
    private async Task CleanAsync()
    {
        using var cancellation = new CancellationTokenSource();
        _cancellation = cancellation;
        var selected = Groups.Where(g => g.IsSelected).ToList();
        SetStage(Stage.Cleaning);
        foreach (var item in Groups) item.CanSelect = false;

        int files = 0, skipped = 0;
        long bytes = 0;
        try
        {
            foreach (var item in selected)
            {
                if (cancellation.IsCancellationRequested) break;

                int filesBefore = files;
                StatusText = $"Đang dọn {item.Name}...";
                var progress = new Progress<int>(count =>
                {
                    if (_stage == Stage.Cleaning) StatusText = $"Đang dọn {item.Name}: đã xóa {filesBefore + count} file";
                });

                var result = await Task.Run(() => CleanupService.Clean(item.Group, progress, cancellation.Token));
                files += result.Files;
                bytes += result.Bytes;
                skipped += result.Skipped;
                item.SizeText = $"Đã dọn {CleanupService.FormatSize(result.Bytes)}";
            }

            string summary = $"đã xóa {files} file, {CleanupService.FormatSize(bytes)}";
            string stopped = cancellation.IsCancellationRequested ? "Đã dừng giữa chừng, " : string.Empty;
            string kept = skipped > 0 ? $" Giữ lại {skipped} file đang dùng." : string.Empty;
            SetStage(Stage.Done);
            StatusText = (stopped.Length > 0 ? stopped + summary : "Đ" + summary[1..]) + "." + kept;
            ActivityService.Instance.Add(ActivityService.System, $"Dọn temp: {summary}");
        }
        catch (Exception ex)
        {
            Logger.Error("Lỗi dọn file rác", ex);
            SetStage(Stage.Done);
            StatusText = $"Dọn chưa xong: {ex.Message}";
            ActivityService.Instance.Add(ActivityService.System, $"Dọn temp thất bại: {ex.Message}", false);
        }
        finally
        {
            _cancellation = null;
        }
    }

    [RelayCommand]
    private void Close()
    {
        _cancellation?.Cancel();

        // Đang dọn thì chỉ dừng lại, giữ bảng mở để hiện kết quả
        if (_stage == Stage.Cleaning) StatusText = "Đang dừng...";
        else SetStage(Stage.Closed);
    }

    private void OnGroupChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupGroupViewModel.IsSelected)) UpdateCleanButton();
    }

    private void UpdateCleanButton()
    {
        long total = Groups.Where(g => g.IsSelected).Sum(g => g.Bytes);
        CleanButtonText = total > 0 ? $"Dọn {CleanupService.FormatSize(total)}" : "Dọn";
        CleanCommand.NotifyCanExecuteChanged();
    }

    private void SetStage(Stage stage)
    {
        _stage = stage;
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsCleanVisible));
        OnPropertyChanged(nameof(CloseButtonText));
        UpdateCleanButton();
    }
}
