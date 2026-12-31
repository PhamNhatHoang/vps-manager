using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DownloadTools.Models;
using DownloadTools.Services;
using VPSManager.Updates;
using VPSManager.Utilities;
using VPSManager.ViewModels;

namespace DownloadTools.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly ToolCatalogService _catalog = new();
    private readonly ToolDownloadService _downloader;
    private readonly Func<string, string, Task<bool>> _confirm;
    private List<ToolDownloadItem> _allTools = [];

    public ObservableCollection<ToolDownloadItem> VisibleTools { get; } = [];

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isOffline;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;
    public bool HasError => ErrorMessage.Length > 0;

    /// <summary>Menu bên trái, dựng lại mỗi lần tải danh sách.</summary>
    [ObservableProperty] private IReadOnlyList<ToolSection> _sections = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private ToolSection? _selectedSection;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private string _searchText = string.Empty;
    [ObservableProperty] private string _emptyText = string.Empty;
    [ObservableProperty] private int _columns = 3;

    public string AppVersion => UpdateService.AppVersionText;
    public UpdateViewModel Update { get; }

    private bool IsSearching => !string.IsNullOrWhiteSpace(SearchText);

    public string PageTitle => IsSearching ? "Kết quả tìm kiếm" : SelectedSection?.Title ?? "Công cụ";

    public MainWindowViewModel(Func<string, string, Task<bool>> confirm, ToolDownloadService? downloader = null)
    {
        _confirm = confirm;
        _downloader = downloader ?? new ToolDownloadService();
        Update = new UpdateViewModel(new UpdateService("DownloadTools.exe"), () => _allTools.Any(t => t.IsBusy));
        _ = ReloadAsync();
    }

    partial void OnSelectedSectionChanged(ToolSection? value) => RefreshVisibleTools();
    partial void OnSearchTextChanged(string value) => RefreshVisibleTools();

    [RelayCommand]
    private async Task ReloadAsync()
    {
        IsLoading = true;
        ErrorMessage = string.Empty;
        EmptyText = string.Empty;

        try
        {
            var (items, isOffline) = await _catalog.LoadAsync();
            IsOffline = isOffline;

            // Giữ nguyên các mục đang tải để không mất tiến độ khi làm mới danh sách
            var busy = _allTools.Where(t => t.IsBusy).ToDictionary(t => t.FileName);
            foreach (var item in items) item.State = DetectState(item);
            _allTools = items.Select(t => busy.Remove(t.FileName, out var running) ? running : t).ToList();
            _allTools.AddRange(busy.Values);
            RebuildSections();
        }
        catch (Exception ex)
        {
            // Còn danh sách cũ thì vẫn dùng tiếp được, chỉ báo lỗi
            ErrorMessage = $"Không tải được danh sách công cụ. {ex.Message}";
        }
        finally
        {
            IsLoading = false;
            RefreshVisibleTools();
        }
    }

    private ToolState DetectState(ToolDownloadItem item)
    {
        try
        {
            string directory = _downloader.GetToolDirectory(item.OutputFolderName);
            return Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any()
                ? ToolState.Installed
                : ToolState.NotInstalled;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Không kiểm tra được thư mục của '{item.Name}': {ex.Message}");
            return ToolState.NotInstalled;
        }
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task DownloadAsync(ToolDownloadItem? item)
    {
        if (item == null || item.IsBusy) return;

        if (item.IsInstalled)
        {
            bool confirmed = await _confirm("Tải lại công cụ",
                $"Tải lại '{item.Name}'?\nFile trùng tên trong '{item.OutputFolderName}' sẽ bị ghi đè.");
            if (!confirmed || item.IsBusy) return;
        }

        using var cancellation = new CancellationTokenSource();
        item.Cancellation = cancellation;
        item.Progress = 0;
        item.ErrorMessage = string.Empty;
        item.State = ToolState.Downloading;

        // Progress<T> tự chuyển về luồng giao diện vì được tạo tại đây
        var progress = new Progress<double>(value =>
        {
            if (!item.IsBusy) return;
            item.Progress = value;
            if (value >= 100 && item.IsDownloading) item.State = ToolState.Extracting;
        });

        try
        {
            await _downloader.DownloadAndExtractAsync(item.FileName, item.OutputFolderName, progress, cancellation.Token);
            item.State = ToolState.Installed;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            item.State = DetectState(item);
        }
        catch (Exception ex)
        {
            Logger.Error($"Tải tool {item.Name} thất bại", ex);
            item.ErrorMessage = DescribeError(ex);
            item.State = ToolState.Failed;
        }
        finally
        {
            item.Cancellation = null;
        }
    }

    private static string DescribeError(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "file không còn trên máy chủ",
        HttpRequestException { StatusCode: { } code } => $"máy chủ trả về lỗi {(int)code}",
        HttpRequestException => "không kết nối được máy chủ",
        _ => ex.Message
    };

    [RelayCommand]
    private void Cancel(ToolDownloadItem? item) => item?.Cancellation?.Cancel();

    [RelayCommand]
    private void OpenFolder(ToolDownloadItem? item)
    {
        if (item == null) return;
        try
        {
            string directory = _downloader.GetToolDirectory(item.OutputFolderName);
            if (!Directory.Exists(directory))
            {
                item.State = ToolState.NotInstalled;
                return;
            }
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Logger.Error($"Không mở được thư mục của '{item.Name}'", ex);
        }
    }

    private void RebuildSections()
    {
        // Nhớ lại trước khi gán vì ListBox sẽ bỏ chọn khi danh sách mục thay đổi
        string? selectedKey = SelectedSection?.Key;
        Sections = ToolSection.Build(_allTools);
        SelectedSection = Sections.FirstOrDefault(s => s.IsSelectable && s.Key == selectedKey)
                          ?? Sections.FirstOrDefault(s => s.IsSelectable);
    }

    private void RefreshVisibleTools()
    {
        // Tìm kiếm quét mọi mục để không phải biết trước tool nằm ở đâu
        string keyword = Normalize(SearchText);
        var matches = IsSearching
            ? _allTools.Where(t => Normalize($"{t.Name} {t.Description} {t.Category}").Contains(keyword)).ToList()
            : SelectedSection?.Tools ?? [];

        if (!VisibleTools.SequenceEqual(matches))
        {
            VisibleTools.Clear();
            foreach (var tool in matches) VisibleTools.Add(tool);
        }

        EmptyText = IsSearching && matches.Count == 0 && _allTools.Count > 0
            ? $"Không tìm thấy \"{SearchText.Trim()}\"."
            : string.Empty;
    }

    /// <summary>Bỏ dấu tiếng Việt và viết thường để gõ "de tu" vẫn tìm được "ĐỆ TỬ".</summary>
    private static string Normalize(string text)
    {
        var builder = new StringBuilder();
        foreach (char c in text.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            builder.Append(c == 'đ' ? 'd' : c);
        }
        return builder.ToString();
    }
}
