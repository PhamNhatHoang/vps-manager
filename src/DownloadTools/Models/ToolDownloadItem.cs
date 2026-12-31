using System.Collections.Generic;
using System.Text.Json.Serialization;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DownloadTools.Models;

public enum ToolState
{
    NotInstalled,
    Downloading,
    Extracting,
    Installed,
    Failed
}

/// <summary>Một công cụ trong tools.json cùng trạng thái tải của nó.</summary>
public partial class ToolDownloadItem : ObservableObject
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string OutputFolderName { get; set; } = string.Empty;

    // Các bản cũ không biết trường này và bỏ qua nó. Không đổi tên 4 trường ở trên: bản cũ vẫn đang đọc.
    public string? Category { get; set; }

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(IsDownloading), nameof(IsExtracting),
        nameof(IsInstalled), nameof(IsFailed), nameof(DownloadButtonText), nameof(StatusText))]
    private ToolState _state;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private double _progress;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string _errorMessage = string.Empty;

    [JsonIgnore] public CancellationTokenSource? Cancellation { get; set; }

    [JsonIgnore] public bool IsDownloading => State == ToolState.Downloading;
    [JsonIgnore] public bool IsExtracting => State == ToolState.Extracting;
    [JsonIgnore] public bool IsBusy => IsDownloading || IsExtracting;
    [JsonIgnore] public bool IsInstalled => State == ToolState.Installed;
    [JsonIgnore] public bool IsFailed => State == ToolState.Failed;

    [JsonIgnore]
    public string DownloadButtonText => State switch
    {
        ToolState.Installed => "Tải lại",
        ToolState.Failed => "Thử lại",
        _ => "Tải về"
    };

    [JsonIgnore]
    public string StatusText => State switch
    {
        ToolState.Downloading => $"Đang tải {Progress:0}%",
        ToolState.Extracting => "Đang giải nén...",
        ToolState.Installed => "Đã tải",
        ToolState.Failed => $"Lỗi: {ErrorMessage}",
        _ => string.Empty
    };
}

// Source generator cho System.Text.Json để chạy được trên Native AOT
[JsonSerializable(typeof(List<ToolDownloadItem>))]
internal partial class ToolsJsonContext : JsonSerializerContext
{
}
