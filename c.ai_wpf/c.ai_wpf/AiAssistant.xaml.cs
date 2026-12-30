using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using c_ai_console;

namespace c.ai_wpf
{
    /// <summary>
    /// 右下角浮動按鈕 + C.ai 對話窗。
    /// 放進任何視窗的根 Grid（跨所有列/欄）即可：&lt;local:AiAssistant ProgramCode="MR006"/&gt;
    /// 流程同 console 專案：Windows SSO 登入 → 建立對話 → DirectLine 問答。
    /// </summary>
    public partial class AiAssistant : UserControl
    {
        // 整個應用程式共用一個登入（ARCMIS 開多個程式視窗也只登入一次）
        private static GaiAgentClient _client;
        private static Task _loginTask;

        private readonly ObservableCollection<ChatMessage> _messages = new ObservableCollection<ChatMessage>();
        private bool _conversationStarted;
        private bool _busy;
        private CancellationTokenSource _cts = new CancellationTokenSource();

        /// <summary>目前所在的 ERP 程式代號，用於快捷問題。</summary>
        public string ProgramCode { get; set; } = "MR006";

        public AiAssistant()
        {
            InitializeComponent();
            MessageList.ItemsSource = _messages;
            _messages.CollectionChanged += (s, e) =>
                Dispatcher.BeginInvoke(new Action(() => Scroller.ScrollToEnd()), DispatcherPriority.Background);

            Loaded += async (s, e) =>
            {
                if (_messages.Count == 0) AddWelcome();
                try { await EnsureLoginAsync(); }   // 開啟視窗時就在背景先登入
                catch { /* 錯誤已顯示在對話窗，送出問題時會再重試 */ }
            };
            Unloaded += (s, e) => _cts.Cancel();
            // 視窗縮放時，按鈕與對話窗保持在畫面內
            SizeChanged += (s, e) => MoveButton(FloatButton.Margin.Right, FloatButton.Margin.Bottom);
        }

        // ================================================================
        // 開啟 / 關閉
        // ================================================================

        public bool IsOpen => ChatPanel.Visibility == Visibility.Visible;

        public void Toggle()
        {
            if (IsOpen) Close(); else Open();
        }

        public void Open()
        {
            if (IsOpen) { InputBox.Focus(); return; }
            ChatPanel.Visibility = Visibility.Visible;
            PlacePanel();
            var dur = TimeSpan.FromMilliseconds(180);
            ChatPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, dur));
            PanelShift.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(16, 0, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            Dispatcher.BeginInvoke(new Action(() => InputBox.Focus()), DispatcherPriority.Input);
        }

        public void Close()
        {
            ChatPanel.Visibility = Visibility.Collapsed;
        }

        // ================================================================
        // 調整對話窗大小
        // ================================================================

        private void ResizeLeft_DragDelta(object sender, DragDeltaEventArgs e) => ResizePanel(-e.HorizontalChange, 0);
        private void ResizeTop_DragDelta(object sender, DragDeltaEventArgs e) => ResizePanel(0, -e.VerticalChange);
        private void ResizeCorner_DragDelta(object sender, DragDeltaEventArgs e) => ResizePanel(-e.HorizontalChange, -e.VerticalChange);

        private void ResizePanel(double dw, double dh)
        {
            // 右下角固定，往左上長；上限是不超出視窗左邊、上邊
            var m = ChatPanel.Margin;
            double w = ChatPanel.Width, h = ChatPanel.Height;
            double nw = Clamp(w + dw, ChatPanel.MinWidth, w + m.Left - Edge);
            double nh = Clamp(h + dh, ChatPanel.MinHeight, h + m.Top - Edge);
            ChatPanel.Width = nw;
            ChatPanel.Height = nh;
            ChatPanel.Margin = new Thickness(m.Left - (nw - w), m.Top - (nh - h), 0, 0);
        }

        // ================================================================
        // 浮動按鈕拖曳 & 對話窗跟隨
        // ================================================================

        private const double Edge = 8;      // 與視窗邊緣保留的距離
        private const double Gap = 12;      // 對話窗與按鈕的間距
        private Point _dragStart;
        private Thickness _dragStartMargin;
        private bool _pressed, _dragMoved, _suppressClick;

        private void FloatButton_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _pressed = true;
            _dragMoved = false;
            _suppressClick = false;
            _dragStart = e.GetPosition(this);
            _dragStartMargin = FloatButton.Margin;
        }

        private void FloatButton_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_pressed || e.LeftButton != MouseButtonState.Pressed) return;
            var p = e.GetPosition(this);
            double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
            if (!_dragMoved && Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;   // 小於 4px 視為點擊
            _dragMoved = true;
            if (!FloatButton.IsMouseCaptured) FloatButton.CaptureMouse();
            MoveButton(_dragStartMargin.Right - dx, _dragStartMargin.Bottom - dy);
        }

        private void FloatButton_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            _pressed = false;
            _suppressClick = _dragMoved;     // 拖曳結束不要觸發開關
        }

        /// <summary>以距離右邊、下邊的值設定按鈕位置（限制在視窗內），並讓對話窗跟著移動。</summary>
        private void MoveButton(double right, double bottom)
        {
            double bw = ButtonSize(FloatButton.ActualWidth, FloatButton.Width);
            double bh = ButtonSize(FloatButton.ActualHeight, FloatButton.Height);
            right = Clamp(right, 0, ActualWidth - bw);
            bottom = Clamp(bottom, 0, ActualHeight - bh);
            FloatButton.Margin = new Thickness(0, 0, right, bottom);
            if (IsOpen) PlacePanel();
        }

        /// <summary>對話窗放在按鈕左邊（空間不夠改放右邊），底部對齊按鈕，並限制在視窗內。</summary>
        private void PlacePanel()
        {
            double aw = ActualWidth, ah = ActualHeight;
            if (aw <= 0 || ah <= 0) return;

            // 視窗變小時，對話窗也跟著縮
            ChatPanel.Width = Clamp(ChatPanel.Width, ChatPanel.MinWidth, aw - Edge * 2);
            ChatPanel.Height = Clamp(ChatPanel.Height, ChatPanel.MinHeight, ah - Edge * 2);
            double w = ChatPanel.Width, h = ChatPanel.Height;

            double bw = ButtonSize(FloatButton.ActualWidth, FloatButton.Width);
            double bh = ButtonSize(FloatButton.ActualHeight, FloatButton.Height);
            double btnLeft = aw - FloatButton.Margin.Right - bw;
            double btnTop = ah - FloatButton.Margin.Bottom - bh;

            double left = btnLeft - Gap - w;
            if (left < Edge) left = btnLeft + bw + Gap;
            left = Clamp(left, Edge, aw - w - Edge);
            double top = Clamp(btnTop + bh - h, Edge, ah - h - Edge);
            ChatPanel.Margin = new Thickness(left, top, 0, 0);
        }

        private static double ButtonSize(double actual, double declared) => actual > 0 ? actual : declared;
        private static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(hi, v));

        // ================================================================
        // 分頁切換：操作面（C.ai 對話）/ 資料面（建置中）
        // ================================================================

        private void Tab_Checked(object sender, RoutedEventArgs e)
        {
            if (DataPage == null) return;   // InitializeComponent 期間 IsChecked="True" 會先觸發
            bool op = TabOperation.IsChecked == true;
            Scroller.Visibility = op ? Visibility.Visible : Visibility.Collapsed;
            InputArea.Visibility = op ? Visibility.Visible : Visibility.Collapsed;
            DataPage.Visibility = op ? Visibility.Collapsed : Visibility.Visible;
            if (op) InputBox.Focus();
        }

        private void FloatButton_Click(object sender, RoutedEventArgs e)
        {
            if (_suppressClick) { _suppressClick = false; return; }
            Toggle();
        }
        private void Minimize_Click(object sender, RoutedEventArgs e) => Close();

        private void NewChat_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _messages.Clear();
            _conversationStarted = false;   // 下一個問題送出時才建立新對話
            AddWelcome();
            InputBox.Focus();
        }

        // ================================================================
        // 登入
        // ================================================================

        private async Task EnsureLoginAsync()
        {
            if (_loginTask == null || _loginTask.IsFaulted)
            {
                _client = _client ?? new GaiAgentClient();
                _loginTask = _client.LoginAsync();
            }
            SetStatus("連線中...", "#FBBF24");
            try
            {
                await _loginTask;
                SetStatus("在線（" + _client.UserName + "）", "#4ADE80");
            }
            catch (Exception ex)
            {
                SetStatus("離線", "#F87171");
                AddError("無法以 Windows 身分登入 C.ai：" + ex.Message);
                throw;
            }
        }

        private void SetStatus(string text, string color)
        {
            StatusText.Text = text;
            StatusDot.Fill = (Brush)new BrushConverter().ConvertFromString(color);
        }

        // ================================================================
        // 送出與接收
        // ================================================================

        private void Send_Click(object sender, RoutedEventArgs e) => SendFromInput();

        private void InputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                // Shift+Enter 換行
                int i = InputBox.CaretIndex;
                InputBox.Text = InputBox.Text.Insert(i, Environment.NewLine);
                InputBox.CaretIndex = i + Environment.NewLine.Length;
            }
            else
            {
                SendFromInput();
            }
            e.Handled = true;
        }

        private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            Placeholder.Visibility = InputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Choice_Click(object sender, RoutedEventArgs e)
        {
            var value = (sender as Button)?.Tag as string;
            if (!string.IsNullOrWhiteSpace(value)) _ = SendAsync(value);
        }

        private void SendFromInput()
        {
            string text = InputBox.Text.Trim();
            if (text.Length == 0 || _busy) return;
            InputBox.Clear();
            _ = SendAsync(text);
        }

        /// <summary>送出問題並把回覆加入對話窗。全程在 UI 執行緒上 await，不會卡住畫面。</summary>
        public async Task SendAsync(string text)
        {
            if (_busy) return;
            SetBusy(true);
            _messages.Add(new ChatMessage { IsMe = true, Text = text });
            try
            {
                await EnsureLoginAsync();
                if (!_conversationStarted)
                {
                    // 和網頁版一樣，用第一個問題當對話名稱
                    await _client.StartConversationAsync(text.Length > 30 ? text.Substring(0, 30) : text);
                    _conversationStarted = true;
                }

                await _client.AskAsync(text, a =>
                {
                    if (a.Type == "typing") { TypingText.Visibility = Visibility.Visible; return; }
                    if (a.Type != "message") return;
                    TypingText.Visibility = Visibility.Collapsed;
                    var msg = new ChatMessage { Sender = _client.BotName, Text = FormatAnswer(a.Text) };
                    foreach (var c in a.Choices.Concat(a.SuggestedActions).Where(x => !string.IsNullOrEmpty(x)))
                        msg.Choices.Add(new ChatChoice(c));
                    _messages.Add(msg);
                }, ct: _cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (_messages.LastOrDefault()?.IsError != true) AddError("發生錯誤：" + ex.Message);
            }
            finally
            {
                TypingText.Visibility = Visibility.Collapsed;
                SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            SendButton.IsEnabled = !busy;
            if (!busy) InputBox.Focus();
        }

        // ================================================================
        // 訊息內容
        // ================================================================

        private void AddWelcome()
        {
            var msg = new ChatMessage
            {
                Sender = "ERP智慧助理",
                Text = "您好！我是您的 ERP智慧助理 2.0，很高興為您服務。請問今天想查詢或處理什麼業務？"
            };
            msg.Choices.Add(new ChatChoice("📊 查詢物料清單", ProgramCode + " 如何查詢物料清單 (BOM)？"));
            msg.Choices.Add(new ChatChoice("📥 導出Excel報表", ProgramCode + " 如何把查詢結果導出 Excel 報表？"));
            msg.Choices.Add(new ChatChoice("⚙️ 系統功能說明", "如何操作" + ProgramCode + "？"));
            _messages.Add(msg);
        }

        private void AddError(string text)
        {
            _messages.Add(new ChatMessage { Sender = "系統", Text = text, IsError = true });
        }

        /// <summary>「資料來源」之後是引用原文（網頁版是收合的），只保留來源檔名。</summary>
        private static string FormatAnswer(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            int idx = text.IndexOf("\n資料來源", StringComparison.Ordinal);
            if (idx < 0) return text;
            var sources = text.Substring(idx).Split('\n')
                .Select(l => l.Trim()).Where(l => l.StartsWith("📄")).Distinct();
            return text.Substring(0, idx).TrimEnd() + Environment.NewLine + "資料來源：" + string.Join("、", sources);
        }
    }
}
