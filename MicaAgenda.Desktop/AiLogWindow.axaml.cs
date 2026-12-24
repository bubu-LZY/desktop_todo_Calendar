using Avalonia.Controls;
using Avalonia.Interactivity;
using MicaAgenda.App.Services;

namespace MicaAgenda.Desktop;

/// <summary>AI 对话日志查看窗：只读展示当前最新一段对话的记录（点「＋」新开对话后自动清空）。</summary>
public partial class AiLogWindow : Window
{
    public AiLogWindow()
    {
        InitializeComponent();
        var text = AiChatLogService.ReadAll();
        LogBox.Text = string.IsNullOrWhiteSpace(text)
            ? "当前对话还没有记录（新开对话时旧日志会自动清空）。"
            : text;
        LogBox.CaretIndex = LogBox.Text?.Length ?? 0;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
