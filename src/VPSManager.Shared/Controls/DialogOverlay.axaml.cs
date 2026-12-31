using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace VPSManager.Controls;

/// <summary>Hộp thoại phủ lên cửa sổ chính, không mở thêm cửa sổ và tương thích Native AOT.</summary>
public partial class DialogOverlay : UserControl
{
    private TaskCompletionSource<bool>? _result;

    public DialogOverlay()
    {
        InitializeComponent();
    }

    public Task<bool> ShowConfirm(string title, string content) => Show(title, content, isConfirm: true);

    public Task<bool> ShowMessage(string title, string content) => Show(title, content, isConfirm: false);

    private Task<bool> Show(string title, string content, bool isConfirm)
    {
        // Hộp thoại mới thay hộp thoại cũ: trả kết quả "hủy" để nơi đang chờ không bị treo
        _result?.TrySetResult(false);
        var result = new TaskCompletionSource<bool>();
        _result = result;

        TitleText.Text = title;
        ContentText.Text = content;
        CancelButton.IsVisible = isConfirm;
        ConfirmButton.Content = isConfirm ? "Đồng ý" : "OK";

        IsVisible = true;
        // Câu hỏi xác nhận: focus nút Hủy để lỡ bấm Enter không thực hiện thao tác nguy hiểm
        (isConfirm ? CancelButton : ConfirmButton).Focus();
        return result.Task;
    }

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void Close(bool result)
    {
        IsVisible = false;
        _result?.TrySetResult(result);
    }
}
