using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MicaAgenda.App.Helpers;
using MicaAgenda.App.Models;
using MicaAgenda.App.Services;

namespace MicaAgenda.Desktop.Controls;

/// <summary>
/// 迷你 AI 对话面板（内嵌在右上角，非弹窗）：输入框回车发送（Shift+回车换行），
/// 反馈气泡显示在上方。内部持有一个 <see cref="AiAgentService"/>，走 function calling
/// 复用 MCP 的同一套任务工具。
/// 支持：等待期间显示工具进度、点「停止」取消本次请求、点「清空」开始新话题、快捷指令一键发送。
/// </summary>
public partial class AiChatPanel : UserControl
{
    private const int MaxPanelHistory = 20;
    private const string WelcomeText = "你好，可以让我管理任务，例如「明天下午3点开会」「这周有哪些任务」。";

    private AiAgentService? _agent;
    private Action? _onDataChanged;
    private readonly List<AiChatMessage> _history = [];
    private bool _busy;
    private Control? _thinkingBubble;
    private TextBlock? _thinkingText;
    private CancellationTokenSource? _cts;
    // 对话代次：点「＋」新开对话时 +1；旧请求被取消后的回调据此判断是否还属于当前对话，
    // 避免把「已停止」气泡或 SetBusy(false) 错误地作用到新对话上。
    private int _generation;

    public AiChatPanel()
    {
        InitializeComponent();
    }

    public void Initialize(CalendarData data, object syncRoot, Func<AppConfig> configProvider, Action onDataChanged, McpHostActions? hostActions = null)
    {
        _agent = new AiAgentService(data, syncRoot, configProvider, onDataChanged, hostActions);
        _onDataChanged = onDataChanged;

        // 日志只跟随当前最新对话：每次启动 / 重新打开面板都从空日志开始，历史不再保留。
        AiChatLogService.Reset();

        // 系统提示（含当前日期与今日快照注入）由 AiAgentService.ChatAsync 统一构建，这里只放欢迎气泡。
        AddBubble(WelcomeText, isUser: false);
    }

    /// <summary>把键盘焦点落到输入框：Popup 是独立窗口，打开后不会自动聚焦，需宿主在 Opened 里调一次。</summary>
    public void FocusInput()
    {
        InputBox.Focus();
    }

    private async void Send_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_busy)
        {
            CancelCurrent();
            return;
        }

        await SendAsync();
    }

    /// <summary>
    /// 「＋」新对话：取消进行中的请求、清掉历史与气泡，回到欢迎语。
    /// 之前的历史记录会被直接删除（面板内存与后续发送给模型的上下文都不再包含）。
    /// </summary>
    private void NewChat_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _generation++;
        var oldCts = _cts;
        _cts = null;
        try
        {
            oldCts?.Cancel();
        }
        catch
        {
            // 取消时忽略异常
        }

        _history.Clear();
        AiChatLogService.Reset();
        ChatHost.Children.Clear();
        _thinkingBubble = null;
        _thinkingText = null;
        // 立即把输入区恢复为可用状态：不能等旧请求的 finally 来复位（那时可能已经开始了新对话）
        SetBusy(false);
        AddBubble(WelcomeText, isUser: false);
        FocusInput();
    }

    /// <summary>快捷指令：把预设问题填进输入框并直接发送。</summary>
    private async void QuickChip_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_busy || sender is not Button { Tag: string preset } || string.IsNullOrWhiteSpace(preset))
        {
            return;
        }

        InputBox.Text = preset;
        await SendAsync();
    }

    /// <summary>打开 AI 对话日志查看窗口（最近 7 天，更早的已自动清理）。</summary>
    private async void OpenLog_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try
        {
            var owner = TopLevel.GetTopLevel(this) as Window;
            var logWindow = new AiLogWindow();
            if (owner is not null)
            {
                await logWindow.ShowDialog(owner);
            }
            else
            {
                logWindow.Show();
            }
        }
        catch (Exception ex)
        {
            AddBubble("打开日志失败：" + ex.Message, isUser: false);
        }
    }

    private async void InputBox_KeyDown(object? sender, KeyEventArgs e)
    {
        // Shift+回车 = 换行（AcceptsReturn=True 的默认行为），单独回车 = 发送
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            e.Handled = true;
            if (!_busy)
            {
                await SendAsync();
            }
        }
    }

    private async Task SendAsync()
    {
        var text = InputBox.Text?.Trim();
        if (_busy || _agent is null || string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        InputBox.Text = string.Empty;
        AddBubble(text, isUser: true);
        _history.Add(new AiChatMessage("user", text));
        SetBusy(true);

        var cts = new CancellationTokenSource();
        _cts = cts;
        var generation = _generation;

        try
        {
            // 进度回调可能在后台线程触发，统一切回 UI 线程更新「思考中…」气泡
            Action<string> progress = message => Dispatcher.UIThread.Post(() =>
            {
                if (generation == _generation)
                {
                    UpdateThinking(message);
                }
            });
            var reply = await _agent.ChatAsync(_history, cts.Token, progress);

            // 请求期间用户点了「＋」新开对话：结果直接丢弃，不污染新对话
            if (generation != _generation)
            {
                return;
            }

            _history.Add(new AiChatMessage("assistant", reply));
            TrimPanelHistory();
            AddBubble(reply, isUser: false);

            // 模型可能通过工具改了任务，通知宿主刷新并落盘。
            _onDataChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            if (generation != _generation)
            {
                return;
            }

            // 用户主动停止：把这条没得到回复的提问从历史里撤掉，避免下一轮上下文里多出一条孤立的 user 消息
            if (_history.Count > 0 && _history[^1].Role == "user")
            {
                _history.RemoveAt(_history.Count - 1);
            }

            AddBubble("已停止本次回复。", isUser: false);
        }
        catch (Exception ex)
        {
            if (generation == _generation)
            {
                AddBubble("出错了：" + ex.Message, isUser: false);
            }
        }
        finally
        {
            // 只有仍是「当前请求」时才复位 UI：否则会把新对话 / 新请求的忙碌态错误清掉
            if (ReferenceEquals(_cts, cts))
            {
                _cts = null;
                SetBusy(false);
            }

            cts.Dispose();
        }
    }

    private void CancelCurrent()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // 取消时忽略异常
        }
    }

    private void TrimPanelHistory()
    {
        if (_history.Count <= MaxPanelHistory)
        {
            return;
        }

        _history.RemoveRange(0, _history.Count - MaxPanelHistory);
    }

    /// <summary>
    /// 等待回复期间的状态。**刻意不用 <c>IsEnabled = false</c>**：
    /// 窗口在「磨砂深色 / 石墨」背景模式下会把 Fluent 主题切成 Dark，而 Dark 的 disabled 画刷
    /// 都是半透明白（ButtonBackgroundDisabled=#33ffffff、ButtonForegroundDisabled=#66ffffff、
    /// TextControlBackgroundDisabled=#33ffffff），画在本卡片的白色底上等于完全透明 ——
    /// 表现就是"发完消息、等回复时输入框和发送按钮凭空消失"。
    /// 这里改成只换文案/配色 + 输入框只读：控件始终按正常状态渲染，一定看得见。
    /// 等待期间发送按钮变成「停止」，点击可取消本次请求。
    /// </summary>
    private void SetBusy(bool busy)
    {
        _busy = busy;

        SendButton.Content = busy ? "停止" : "发送";
        SendButton.Background = new SolidColorBrush(Color.Parse(busy ? "#DC2626" : "#2563EB"));
        SendButton.IsHitTestVisible = true;
        InputBox.IsReadOnly = busy;

        if (busy)
        {
            _thinkingBubble = AddBubble("思考中…", isUser: false, out _thinkingText);
        }
        else
        {
            RemoveBubble(_thinkingBubble);
            _thinkingBubble = null;
            _thinkingText = null;
        }
    }

    private void UpdateThinking(string message)
    {
        if (_thinkingText is not null && !string.IsNullOrWhiteSpace(message))
        {
            _thinkingText.Text = message;
        }
    }

    /// <summary>移除一条气泡（用于撤掉"思考中…"占位）。</summary>
    private void RemoveBubble(Control? bubble)
    {
        if (bubble is not null)
        {
            ChatHost.Children.Remove(bubble);
        }
    }

    /// <summary>在反馈区追加一条气泡：用户右对齐蓝底，AI 左对齐浅灰底。返回该气泡，便于稍后移除。</summary>
    private Control AddBubble(string text, bool isUser)
        => AddBubble(text, isUser, out _);

    private Control AddBubble(string text, bool isUser, out TextBlock textBlock)
    {
        textBlock = new TextBlock
        {
            // 模型回复常带 Markdown 记号，而 TextBlock 不会渲染它 —— 不转换的话
            // 用户看到的就是「**重点**」「## 标题」这种原样记号。这里统一清成可读文本。
            // 用户自己输入的内容不动：那是他自己写的，改了反而奇怪。
            Text = isUser ? text : MarkdownText.ToPlainText(text),
            TextWrapping = TextWrapping.Wrap,
            // 12 → 10.5：用户反馈"字有点大，想看到更多对话"。字号小了之后单行能放更多字，
            // 所以 MaxWidth 同步放宽，否则白白浪费面板右侧的空白。
            FontSize = 10.5,
            MaxWidth = 250
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            // 内边距 / 行距也一起收紧 —— 只缩字号的话，气泡之间的空白仍是大字号的尺度，
            // "一屏看到更多轮"的效果会被吃掉一半。
            Padding = new Thickness(7, 4),
            Margin = new Thickness(0, 2),
            Child = textBlock
        };

        if (isUser)
        {
            border.Background = new SolidColorBrush(Color.Parse("#2563EB"));
            textBlock.Foreground = Brushes.White;
        }
        else
        {
            border.Background = new SolidColorBrush(Color.Parse("#F5F7FA"));
            textBlock.Foreground = new SolidColorBrush(Color.Parse("#111827"));
        }

        var wrapper = new StackPanel
        {
            HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Children = { border }
        };

        ChatHost.Children.Add(wrapper);
        ChatScroll.ScrollToEnd();
        return wrapper;
    }
}
