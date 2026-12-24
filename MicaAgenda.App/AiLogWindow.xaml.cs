using System.Windows;
using MicaAgenda.App.Services;

namespace MicaAgenda.App;

/// <summary>AI 对话日志查看窗：只读展示当前最新一段对话的记录（新开对话后自动清空）。</summary>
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

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
