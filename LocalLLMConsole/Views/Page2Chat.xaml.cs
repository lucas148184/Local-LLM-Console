using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LocalLLMConsole.Helpers;
using LocalLLMConsole.Models;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// 页面 2 AI 聊天对话页：会话管理（倒序固定不跳位、内联重命名、删除确认）、
    /// 流式输出（闪烁光标、自动跟随、停止保留内容）、按钮状态矩阵、60–160px 输入框拉伸
    /// </summary>
    public partial class Page2Chat : UserControl, IAppPage
    {
        private class SessionItem
        {
            public ChatSession Session;
            public Border Root;
            public TextBlock Title;
            public StackPanel Buttons;
            public TextBox Editor;
            public bool Editing;
        }

        private class AiStreamContext
        {
            public Border Bubble;
            public StackPanel Segments;
            public StringBuilder Full = new StringBuilder();
            public TextBlock Cursor;
            public DispatcherTimer CursorTimer;
        }

        private readonly List<SessionItem> _items = new List<SessionItem>();
        private ChatSession _current;
        private bool _generating;
        private CancellationTokenSource _cts;
        private AiStreamContext _aiCtx;
        // ---- 流式节流缓冲：后台线程只往缓冲追加，UI 线程每 40ms 分批取出渲染（不阻塞主线程、不刷屏、平滑打字） ----
        private readonly StringBuilder _pendingBuffer = new StringBuilder();
        private readonly object _bufferLock = new object();
        private DispatcherTimer _flushTimer;
        private bool _firstChunkReceived;               // 首个分片标记：收到即立即 flush 一次，缩短首字延迟
        private DateTime _lastScrollTime = DateTime.MinValue; // 滚动节流时间戳
        private const double ScrollThrottleMs = 100;    // 最多每 100ms 自动滚一次到底，避免每次文字更新强制滚动抖动
        private bool _autoFollow = true;
        private double _bubbleMaxWidth = 600;
        private readonly List<FrameworkElement> _widthTargets = new List<FrameworkElement>();
        private bool _renameCommitting;
        private double _gripStartY;
        private double _gripStartHeight;

        public Page2Chat()
        {
            InitializeComponent();
            RebuildSessionList();
            SelectFirstSessionOrDefault();
            UpdateChatUiState();
        }

        public void OnNavigatedTo()
        {
            UpdateChatUiState();
        }

        // ==================== 会话列表 ====================

        private void RebuildSessionList()
        {
            SessionListPanel.Children.Clear();
            _items.Clear();
            foreach (var (id, title, createdAt) in AppServices.Sessions.GetIndex())
            {
                var session = new ChatSession { Id = id, Title = title, CreatedAt = createdAt };
                AddSessionItem(session, isNew: false);
            }
            SessionEmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddSessionItem(ChatSession session, bool isNew)
        {
            var item = new SessionItem { Session = session };

            var root = new Border
            {
                Style = (Style)FindResource("EntryBorderStyle"),
                Height = 40,
                Padding = new Thickness(10, 0, 6, 0),
                Margin = new Thickness(0, isNew ? 4 : 0, 0, 0)
            };
            var grid = new Grid();
            var title = new TextBlock
            {
                FontSize = 13,
                Foreground = (Brush)FindResource("BrushText"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            title.Text = session.Title;

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            var btnRename = new Button { Content = "重命名", Style = (Style)FindResource("TextButton") };
            var btnDelete = new Button { Content = "删除", Style = (Style)FindResource("TextButton"), Margin = new Thickness(4, 0, 0, 0) };
            btnRename.Click += (s, e) => StartInlineRename(item);
            btnDelete.Click += (s, e) => _ = DeleteSessionAsync(item);
            buttons.Children.Add(btnRename);
            buttons.Children.Add(btnDelete);

            var editor = new TextBox
            {
                Style = (Style)FindResource("DarkTextBox"),
                Visibility = Visibility.Collapsed,
                Height = 28,
                FontSize = 13,
                Padding = new Thickness(4, 3, 4, 3),
                VerticalAlignment = VerticalAlignment.Center
            };
            editor.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; CommitRename(item); }
                else if (e.Key == Key.Escape) { e.Handled = true; CancelRename(item); }
            };
            editor.LostFocus += (s, e) => { if (item.Editing && !_renameCommitting) CommitRename(item); };

            grid.Children.Add(title);
            grid.Children.Add(buttons);
            grid.Children.Add(editor);
            root.Child = grid;

            root.MouseLeftButtonDown += (s, e) =>
            {
                if (item.Editing) return;
                if (e.OriginalSource is System.Windows.Controls.Button) return;
                if (e.ClickCount == 2)
                {
                    // 双击条目空白区重命名
                    if (!(e.OriginalSource is System.Windows.Controls.Button))
                    {
                        StartInlineRename(item);
                        e.Handled = true;
                    }
                    return;
                }
                SelectSession(item, loadIfNew: true);
            };

            item.Root = root;
            item.Title = title;
            item.Buttons = buttons;
            item.Editor = editor;
            _items.Add(item);
            SessionListPanel.Children.Add(root);
        }

        private void SelectFirstSessionOrDefault()
        {
            if (_items.Count > 0)
                SelectSession(_items[0], loadIfNew: true);
            else
                ShowNoSession();
        }

        private void SelectSession(SessionItem item, bool loadIfNew)
        {
            foreach (var it in _items) UIHelper.SetIsSelected(it.Root, it == item);
            _current = item.Session;

            ChatTitleText.Text = item.Session.Title;
            ChatTitleText.Foreground = (Brush)FindResource("BrushText");
            SessionEmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (loadIfNew && item.Session.Messages.Count == 0)
            {
                // 消息可能存在但尚未加载：从存储读取
                var loaded = AppServices.Sessions.LoadSession(item.Session.Id);
                item.Session.Messages = loaded.Messages;
            }
            RenderAllMessages();
            UpdateChatUiState();
            if (!_generating) InputBox.Focus();
        }

        private void ShowNoSession()
        {
            _current = null;
            ChatTitleText.Text = "未选择会话";
            ChatTitleText.Foreground = (Brush)FindResource("BrushText2");
            BubblePanel.Children.Clear();
            _widthTargets.Clear();
            BubbleEmptyText.Visibility = Visibility.Visible;
            UpdateChatUiState();
        }

        private void BtnNewSession_Click(object sender, RoutedEventArgs e)
        {
            NewSession();
            InputBox.Focus();
        }

        /// <summary>新建会话：列表顶部创建并选中，右区清空，输入框聚焦（蓝图 5.2）</summary>
        private void NewSession()
        {
            var session = AppServices.Sessions.CreateSession();
            session.Title = AppServices.Sessions.GenerateDefaultTitle();
            AppServices.Sessions.RenameSession(session.Id, session.Title);

            AddSessionItem(session, isNew: true);
            var item = _items[_items.Count - 1];
            // 新建的会话移到列表顶部（创建时间倒序置顶）
            SessionListPanel.Children.RemoveAt(SessionListPanel.Children.Count - 1);
            SessionListPanel.Children.Insert(0, item.Root);
            item.Root.Margin = new Thickness(0);
            _items.Remove(item);
            _items.Insert(0, item);
            SessionEmptyText.Visibility = Visibility.Collapsed;

            SelectSession(item, loadIfNew: false);
            BubblePanel.Children.Clear();
            _widthTargets.Clear();
            BubbleEmptyText.Visibility = Visibility.Visible;
            InputBox.Clear();
        }

        // ==================== 内联重命名 ====================

        private void StartInlineRename(SessionItem item)
        {
            if (item.Editing) return;
            item.Editing = true;
            item.Title.Visibility = Visibility.Collapsed;
            item.Buttons.Visibility = Visibility.Collapsed; // 编辑期间隐藏避免误触
            item.Editor.Visibility = Visibility.Visible;
            item.Editor.Text = item.Session.Title;
            item.Editor.Focus();
            item.Editor.SelectAll();
        }

        private void CommitRename(SessionItem item)
        {
            if (!item.Editing) return;
            _renameCommitting = true;
            var text = item.Editor.Text?.Trim() ?? "";
            item.Editing = false;
            item.Editor.Visibility = Visibility.Collapsed;
            item.Title.Visibility = Visibility.Visible;
            item.Buttons.Visibility = Visibility.Visible;
            if (!string.IsNullOrEmpty(text))
            {
                item.Session.Title = text;
                item.Title.Text = text;
                AppServices.Sessions.RenameSession(item.Session.Id, text);
                if (_current == item.Session) ChatTitleText.Text = text;
            }
            // 空标题：放弃修改恢复原标题（蓝图 5.2 规则 5）
            _renameCommitting = false;
        }

        private void CancelRename(SessionItem item)
        {
            if (!item.Editing) return;
            item.Editing = false;
            item.Editor.Visibility = Visibility.Collapsed;
            item.Title.Visibility = Visibility.Visible;
            item.Buttons.Visibility = Visibility.Visible;
        }

        // ==================== 删除会话 ====================

        private async Task DeleteSessionAsync(SessionItem item)
        {
            var dlg = new ConfirmDeleteDialog(item.Session.Title);
            var confirmed = await MainWindow.Current.ShowDialogAsync(dlg);
            if (!confirmed) return;

            AppServices.Sessions.DeleteSession(item.Session.Id);
            _items.Remove(item);
            SessionListPanel.Children.Remove(item.Root);
            SessionEmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (_current == item.Session)
            {
                if (_items.Count > 0)
                    SelectSession(_items[0], loadIfNew: true);
                else
                    ShowNoSession();
            }
        }

        // ==================== 消息渲染 ====================

        private void RenderAllMessages()
        {
            BubblePanel.Children.Clear();
            _widthTargets.Clear();
            if (_current == null) return;

            var msgs = _current.Messages;
            for (int i = 0; i < msgs.Count; i++)
            {
                bool newRound = i == 0 || msgs[i].Role == "user";
                double topGap = i == 0 ? 0 : (msgs[i].Role == msgs[i - 1].Role || msgs[i].Role == "user" ? 20 : 12);
                var block = BuildMessageBody(msgs[i].Role, msgs[i].Content, out var targets);
                block.Margin = new Thickness(0, topGap, 0, 0);
                BubblePanel.Children.Add(block);
                foreach (var t in targets) { t.MaxWidth = _bubbleMaxWidth; _widthTargets.Add(t); }
            }
            BubbleEmptyText.Visibility = msgs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (msgs.Count > 0) BubbleScroll.ScrollToEnd();
        }

        /// <summary>构建一条消息气泡（含代码块分段渲染），targets 返回需限制最大宽度的元素</summary>
        private FrameworkElement BuildMessageBody(string role, string content, out List<FrameworkElement> targets)
        {
            targets = new List<FrameworkElement>();
            bool isUser = role == "user";
            var bubble = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Background = isUser ? (Brush)FindResource("BrushAccent") : (Brush)FindResource("BrushCard2"),
                HorizontalAlignment = isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left
            };
            targets.Add(bubble);

            var segs = SplitSegments(content);
            var panel = new StackPanel();
            foreach (var (isCode, text) in segs)
                panel.Children.Add(BuildSegment(isCode, text));
            bubble.Child = panel;

            var wrap = new Grid();
            wrap.Children.Add(bubble);
            return wrap;
        }

        private UIElement BuildSegment(bool isCode, string text)
        {
            if (!isCode)
            {
                return new TextBlock
                {
                    Text = text,
                    FontSize = 13,
                    Foreground = (Brush)FindResource("BrushText"),
                    TextWrapping = TextWrapping.Wrap
                };
            }
            var code = new TextBlock
            {
                Text = text,
                FontFamily = (FontFamily)FindResource("FontMono"),
                FontSize = 12,
                Foreground = (Brush)FindResource("BrushText"),
                TextWrapping = TextWrapping.NoWrap
            };
            var sv = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = code
            };
            return new Border
            {
                Background = (Brush)FindResource("BrushBgMain"),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 4, 0, 4),
                Child = sv
            };
        }

        /// <summary>按成对三反引号分段；不解析其他 Markdown（蓝图 5.3.2）</summary>
        private List<(bool IsCode, string Text)> SplitSegments(string content)
        {
            var parts = new List<(bool, string)>();
            var chunks = (content ?? "").Split(new[] { "```" }, StringSplitOptions.None);
            for (int i = 0; i < chunks.Length; i++)
                parts.Add((i % 2 == 1, chunks[i]));
            return parts;
        }

        // ==================== 流式输出 ====================

        private void StartAiBubble()
        {
            var bubble = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10),
                Background = (Brush)FindResource("BrushCard2"),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            _widthTargets.Add(bubble);
            bubble.MaxWidth = _bubbleMaxWidth;

            var segments = new StackPanel();
            var cursor = new TextBlock
            {
                Text = "▌",
                FontSize = 13,
                Foreground = (Brush)FindResource("BrushText"),
                Visibility = Visibility.Visible
            };
            segments.Children.Add(cursor);
            bubble.Child = segments;

            var wrap = new Grid();
            wrap.Children.Add(bubble);
            wrap.Margin = new Thickness(0, BubblePanel.Children.Count == 0 ? 0 : 12, 0, 0);
            BubblePanel.Children.Add(wrap);
            BubbleEmptyText.Visibility = Visibility.Collapsed;

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (s, e) =>
            {
                cursor.Visibility = cursor.Visibility == Visibility.Visible ? Visibility.Hidden : Visibility.Visible;
            };
            timer.Start();

            // 流式节流刷新定时器：45ms 一批（硬性要求 45ms），只在这里（UI 线程）触发取缓冲渲染
            lock (_bufferLock) { _pendingBuffer.Clear(); }
            _firstChunkReceived = false;
            _flushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
            _flushTimer.Tick += (s, e) => FlushPendingDelta();
            _flushTimer.Start();

            _aiCtx = new AiStreamContext
            {
                Bubble = bubble,
                Segments = segments,
                Cursor = cursor,
                CursorTimer = timer
            };
        }

        /// <summary>
        /// UI 线程节流 flush：从后台缓冲取出（每批上限 300 字符，避免一大段瞬间蹦出），追加到当前气泡。
        /// 后台接收线程只写 _pendingBuffer，绝不触碰 UI（经验：禁止 UI 线程/后台线程频繁 Dispatcher 互相刷屏）。
        /// </summary>
        private void FlushPendingDelta()
        {
            if (_aiCtx == null) return;
            const int maxPerTick = 300; // 40ms 一批最多 300 字符 → 平滑打字机效果，又不拖慢整体速度
            string chunk;
            lock (_bufferLock)
            {
                if (_pendingBuffer.Length == 0) return;
                int take = Math.Min(_pendingBuffer.Length, maxPerTick);
                // 避免切断 UTF-16 代理对（emoji 等辅助平面字符）
                if (take < _pendingBuffer.Length && char.IsHighSurrogate(_pendingBuffer[take - 1]))
                    take--;
                chunk = _pendingBuffer.ToString(0, take);
                _pendingBuffer.Remove(0, take);
            }
            AppendAiDelta(chunk);
        }

        /// <summary>增量更新 AI 气泡：段结构变化时重建，纯文本增长时仅更新文本（性能考虑）；滚动走节流</summary>
        private void AppendAiDelta(string delta)
        {
            if (_aiCtx == null) return;
            Debug.WriteLine($"[UI] AppendAiDelta len={delta.Length} at {DateTime.Now:HH:mm:ss.fff}");
            _aiCtx.Full.Append(delta);
            RenderAiSegments(_aiCtx.Full.ToString());
            TryScrollToEnd();
        }

        /// <summary>自动跟随滚动节流：最多每 100ms 滚一次到底，避免每次文字更新都强制滚动造成抖动/CPU 浪费</summary>
        private void TryScrollToEnd()
        {
            if (!_autoFollow) return;
            var now = DateTime.UtcNow;
            if ((now - _lastScrollTime).TotalMilliseconds < ScrollThrottleMs) return;
            _lastScrollTime = now;
            BubbleScroll.ScrollToEnd();
        }

        private void RenderAiSegments(string full)
        {
            var ctx = _aiCtx;
            var parts = SplitSegments(full);
            // Segments 中 cursor 之外的元素数
            int existing = ctx.Segments.Children.Count - 1;
            if (existing != parts.Count)
            {
                // 段结构变化 → 重建（保留光标在末尾）
                ctx.Segments.Children.Clear();
                foreach (var (isCode, text) in parts)
                    ctx.Segments.Children.Add(BuildSegment(isCode, text));
                ctx.Segments.Children.Add(ctx.Cursor);
            }
            else
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    if (ctx.Segments.Children[i] is Border b && b.Child is ScrollViewer sv && sv.Content is TextBlock tb)
                        tb.Text = parts[i].Text;
                    else if (ctx.Segments.Children[i] is TextBlock tb2)
                        tb2.Text = parts[i].Text;
                }
            }
        }

        /// <summary>结束 AI 气泡：移除闪烁光标；stopped 时追加「（已停止）」</summary>
        private void FinishAiBubble(bool stopped, string error = null)
        {
            if (_aiCtx == null) return;
            var ctx = _aiCtx;
            // 先停止节流定时器并 flush 剩余缓冲（此时 _aiCtx 仍非空，FlushPendingDelta 才会生效），保证尾部内容完整上屏后再收尾
            try { _flushTimer?.Stop(); } catch { }
            _flushTimer = null;
            try { FlushPendingDelta(); } catch { }
            _aiCtx = null;
            ctx.CursorTimer.Stop();
            ctx.Segments.Children.Remove(ctx.Cursor);

            if (error != null)
            {
                ctx.Segments.Children.Add(new TextBlock
                {
                    Text = error,
                    FontSize = 13,
                    Foreground = (Brush)FindResource("BrushRed"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            else if (stopped)
            {
                ctx.Segments.Children.Add(new TextBlock
                {
                    Text = "（已停止）",
                    FontSize = 12,
                    Foreground = (Brush)FindResource("BrushText2"),
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }

            var hint = error ?? (stopped ? "（已停止）" : "");
            var msg = new ChatMessage("assistant", ctx.Full.ToString() + hint)
            {
                // 错误信息不持久化进正文（仅界面提示）；停止标记持久化
            };
            if (error == null)
                _current?.Messages.Add(new ChatMessage("assistant", ctx.Full.ToString() + (stopped ? "（已停止）" : "")));
            else
                _current?.Messages.Add(new ChatMessage("assistant", ctx.Full.ToString()));

            if (_current != null && error == null)
                AppServices.Sessions.SaveSessionMessages(_current);
        }

        // ==================== 发送 / 停止 ====================

        private async void BtnSend_Click(object sender, RoutedEventArgs e)
        {
            await SendAsync();
        }

        private async Task SendAsync()
        {
            if (_generating || _current == null) return;
            var text = InputBox.Text;
            if (string.IsNullOrWhiteSpace(text)) return;
            if (AppServices.ServiceConnected != true) return;

            // 立即清空输入框（蓝图 5.3.3 发送流程 1）
            InputBox.Clear();

            // 用户气泡
            var userMsg = new ChatMessage("user", text);
            var block = BuildMessageBody("user", text, out var targets);
            block.Margin = new Thickness(0, BubblePanel.Children.Count == 0 ? 0 : 20, 0, 0);
            BubblePanel.Children.Add(block);
            foreach (var t in targets) { t.MaxWidth = _bubbleMaxWidth; _widthTargets.Add(t); }
            BubbleEmptyText.Visibility = Visibility.Collapsed;
            _autoFollow = true;
            BubbleScroll.ScrollToEnd();

            _current.Messages.Add(userMsg);

            // AI 气泡 + 流式
            StartAiBubble();
            SetGenerating(true);

            _cts = new CancellationTokenSource();
            var cts = _cts;
            try
            {
                var history = _current.Messages
                    .Where(m => m.Role == "user" || m.Role == "assistant")
                    .Select(m => new ChatMessage(m.Role, m.Content))
                    .ToList();

                await AppServices.Ollama.ChatStreamAsync(
                    AppServices.Settings.Data.SelectedModel,
                    history,
                    AppServices.Parameters.Temperature,
                    AppServices.Parameters.MaxTokens,
                    AppServices.Parameters.ContextWindow,
                    // 后台接收线程只写缓冲（加锁保护 StringBuilder）；首个分片立即 flush 一次（缩短首字延迟），
                    // 其余由 45ms 定时器分批 flush，绝不在回调里频繁 Dispatcher 刷新
                    delta =>
                    {
                        Debug.WriteLine($"[UI] delta received '{delta}' at {DateTime.Now:HH:mm:ss.fff}");
                        lock (_bufferLock)
                        {
                            _pendingBuffer.Append(delta);
                            if (!_firstChunkReceived)
                            {
                                _firstChunkReceived = true;
                                Dispatcher.BeginInvoke(new Action(FlushPendingDelta));
                            }
                        }
                    },
                    cts.Token);

                FinishAiBubble(stopped: false);
            }
            catch (OperationCanceledException)
            {
                FinishAiBubble(stopped: true);
            }
            catch (Exception ex)
            {
                FinishAiBubble(stopped: false, error: "请求失败：" + ex.Message);
            }
            finally
            {
                _cts = null;
                SetGenerating(false);
                InputBox.Focus();
            }
        }

        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            try { _cts?.Cancel(); } catch { }
        }

        private void SetGenerating(bool generating)
        {
            _generating = generating;
            GeneratingHint.Visibility = generating ? Visibility.Visible : Visibility.Hidden;
            MainWindow.Current?.NotifyGenerating(generating);
            UpdateChatUiState();
        }

        // ==================== 气泡区滚动 ====================

        private void BubbleScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            double dist = e.ExtentHeight - (e.VerticalOffset + e.ViewportHeight);
            _autoFollow = dist <= 40; // 距底 ≤40px 才自动跟随（蓝图 5.3.2）
        }

        private void BubbleScroll_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            _bubbleMaxWidth = Math.Max(200, e.NewSize.Width * 0.7);
            foreach (var t in _widthTargets) t.MaxWidth = _bubbleMaxWidth;
        }

        // ==================== 输入区 ====================

        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (ctrl)
                return; // Ctrl + Enter：输入框内换行（默认行为）
            e.Handled = true; // Enter：发送
            _ = SendAsync();
        }

        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateChatUiState();
        }

        private void ResizeGrip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _gripStartY = e.GetPosition(this).Y;
            _gripStartHeight = InputBox.ActualHeight;
            ResizeGrip.CaptureMouse();
            GripBar.Fill = (Brush)FindResource("BrushAccent");
            e.Handled = true;
        }

        private void ResizeGrip_MouseMove(object sender, MouseEventArgs e)
        {
            if (!ResizeGrip.IsMouseCaptured) return;
            var y = e.GetPosition(this).Y;
            var h = Math.Max(60, Math.Min(160, _gripStartHeight + (y - _gripStartY)));
            InputBox.Height = h;
        }

        private void ResizeGrip_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            ResizeGrip.ReleaseMouseCapture();
            GripBar.Fill = (Brush)FindResource("BrushBorder");
        }

        private void ResizeGrip_MouseEnter(object sender, MouseEventArgs e)
        {
            if (!ResizeGrip.IsMouseCaptured)
                GripBar.Fill = (Brush)FindResource("BrushText2");
        }

        private void ResizeGrip_MouseLeave(object sender, MouseEventArgs e)
        {
            if (!ResizeGrip.IsMouseCaptured)
                GripBar.Fill = (Brush)FindResource("BrushBorder");
        }

        // ==================== 按钮状态矩阵 ====================

        private void UpdateChatUiState()
        {
            bool hasSession = _current != null;
            bool hasText = !string.IsNullOrWhiteSpace(InputBox.Text);
            bool connected = AppServices.ServiceConnected == true;

            BtnSend.IsEnabled = !_generating && hasSession && hasText && connected;
            BtnStop.IsEnabled = _generating;
            InputBox.IsEnabled = !_generating && hasSession;

            if (!hasSession)
                InputBox.Tag = "请先新建或选择一个会话";
            else if (!connected)
                InputBox.Tag = "输入消息，Enter 发送，Ctrl + Enter 换行（Ollama 未连接）";
            else
                InputBox.Tag = "输入消息，Enter 发送，Ctrl + Enter 换行";

            SessionEmptyText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ==================== 预置提示词填充入口（页面 3 调用） ====================

        /// <summary>B 方案：无会话自动新建；空则填入、有草稿末尾换行追加；聚焦光标至末尾</summary>
        public void FillFromPreset(string prompt)
        {
            if (_current == null)
                NewSession();

            var existing = InputBox.Text;
            InputBox.Text = string.IsNullOrEmpty(existing) ? prompt : existing + Environment.NewLine + prompt;
            InputBox.Focus();
            InputBox.CaretIndex = InputBox.Text.Length;
            InputBox.ScrollToEnd();
            UpdateChatUiState();
        }
    }
}
