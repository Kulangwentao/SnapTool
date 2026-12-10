using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shell;
using System.Windows.Threading;

namespace SnapTool
{
    /// <summary>
    /// OCR 结果窗口：识别出的文字在这里可以直接改。
    ///
    /// 布局：自绘标题栏（右上角 置顶 / 最小化 / 最大化 / 关闭）+ 工具条 + 文本框 + 状态栏。
    /// 工具条：撤销、下一步（重做）、合并多行、英文标点、汉语标点、复制。
    /// 撤销粒度：连续打字停顿 0.8 秒才算一步，撤销时一次退一段。
    /// </summary>
    internal sealed class OcrResultWindow : Window
    {
        private static OcrResultWindow _current;

        private readonly TextBox _editor;
        private readonly TextBlock _status;
        private readonly ToggleButton _pin;
        private readonly DispatcherTimer _commitTimer;

        private readonly Stack<string> _undo = new Stack<string>();
        private readonly Stack<string> _redo = new Stack<string>();
        private string _snapshot = string.Empty;   // 最后一次提交（可回退到）的状态
        private bool _internal;                    // 程序改文本时不要当成用户输入

        private const int CommitDelayMs = 800;

        // 窗口四周留给阴影的空白；最大化时收掉
        private const int ShadowPad = 12;

        private readonly Border _shell;

        // 标题栏跟随系统（资源管理器）配色，所以颜色是运行时算出来、可重算的
        private Grid _captionGrid;
        private Brush _captionHover = HoverBrush;

        // ---------- 配色 ----------
        // 这几个画刷是被大量元素共享的"可改色"实例：切主题时只改 Color，
        // 所有引用它们的控件会自动重绘，不用逐个元素去改属性。
        private static readonly SolidColorBrush WindowBg = new SolidColorBrush(Color.FromRgb(0xF7, 0xF8, 0xFA));
        private static readonly SolidColorBrush CaptionBg = new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        private static readonly SolidColorBrush LineBrush = new SolidColorBrush(Color.FromRgb(0xE3, 0xE5, 0xEA));
        private static readonly SolidColorBrush TextBrush = new SolidColorBrush(Color.FromRgb(0x1F, 0x23, 0x28));
        private static readonly SolidColorBrush SubTextBrush = new SolidColorBrush(Color.FromRgb(0x7A, 0x80, 0x89));
        private static readonly SolidColorBrush HoverBrush = new SolidColorBrush(Color.FromRgb(0xEE, 0xF1, 0xF6));
        private static readonly SolidColorBrush EdgeBrush = new SolidColorBrush(Colors.Black);
        private static readonly Brush AccentBrush = Frozen(Color.FromRgb(0x1E, 0x7B, 0xE8));

        public static OcrResultWindow GetOrCreate()
        {
            if (_current != null) return _current;
            _current = new OcrResultWindow();
            return _current;
        }

        private OcrResultWindow()
        {
            Title = "OCR 识别结果";
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            // 要画出窗口外的阴影，窗口本身必须允许透明（阴影落在四周留白里）
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Width = 760;
            Height = 540;
            MinWidth = 460;
            MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            // 保留系统的拖动、双击最大化、边缘缩放与贴边分屏
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 40,
                ResizeBorderThickness = new Thickness(6),
                CornerRadius = new CornerRadius(0),
                GlassFrameThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });

            _commitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(CommitDelayMs) };
            _commitTimer.Tick += (s, e) => Commit();

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });

            // ---- 标题栏 ----
            var caption = new Grid();
            _captionGrid = caption;
            var captionBorder = new Border
            {
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            caption.Children.Add(captionBorder);

            var titleArea = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };
            titleArea.Children.Add(new TextBlock
            {
                Text = "OCR 识别结果",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextBrush,
                VerticalAlignment = VerticalAlignment.Center
            });
            caption.Children.Add(titleArea);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 4, 0)
            };

            // 置顶按钮：在最小化左边，默认不按下
            _pin = new ToggleButton
            {
                Width = 42,
                Height = 30,
                Margin = new Thickness(0, 0, 2, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = "前端显示（窗口置顶）",
                Content = Glyph("\uE718", 14)
            };
            StyleCaptionToggle(_pin);
            WindowChrome.SetIsHitTestVisibleInChrome(_pin, true);
            _pin.Checked += (s, e) => { Topmost = true; _pin.Content = Glyph("\uE718", 14, AccentBrush); };
            _pin.Unchecked += (s, e) => { Topmost = false; _pin.Content = Glyph("\uE718", 14, SubTextBrush); };
            buttons.Children.Add(_pin);

            buttons.Children.Add(CaptionButton("\uE921", "最小化", () => WindowState = WindowState.Minimized));
            buttons.Children.Add(CaptionButton("\uE922", "最大化", () => ToggleMaximize(this)));
            buttons.Children.Add(CaptionButton("\uE8BB", "关闭", Close, true));

            caption.Children.Add(buttons);
            Grid.SetRow(caption, 0);
            root.Children.Add(caption);

            // ---- 工具条 ----
            var toolbar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(10, 8, 10, 8)
            };
            toolbar.Children.Add(ToolButton("撤销", "撤销上一步修改（Ctrl+Z）", () => Undo()));
            toolbar.Children.Add(ToolButton("下一步", "恢复到撤销之前（Ctrl+Y）", () => Redo()));
            toolbar.Children.Add(Separator());
            toolbar.Children.Add(ToolButton("合并多行", "把所有文字重排成一行", () => ApplyTransform(MergeLines)));
            toolbar.Children.Add(Separator());
            toolbar.Children.Add(ToolButton("英文标点", "把全角标点换成英文半角", () => ApplyTransform(ToEnglishPunctuation)));
            toolbar.Children.Add(ToolButton("汉语标点", "把英文标点换成中文全角", () => ApplyTransform(ToChinesePunctuation)));
            toolbar.Children.Add(Separator());
            toolbar.Children.Add(ToolButton("复制", "复制全部文字到剪贴板", CopyAll));

            var toolbarBorder = new Border
            {
                Background = CaptionBg,
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = toolbar
            };
            Grid.SetRow(toolbarBorder, 1);
            root.Children.Add(toolbarBorder);

            // ---- 文本框 ----
            _editor = new TextBox
            {
                AcceptsReturn = true,
                AcceptsTab = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                BorderThickness = new Thickness(0),
                Background = WindowBg,
                Foreground = TextBrush,
                FontSize = 14.5,
                Padding = new Thickness(16, 12, 16, 12),
                VerticalContentAlignment = VerticalAlignment.Top,
                SpellCheck = { IsEnabled = false }
            };
            TextOptions.SetTextFormattingMode(_editor, TextFormattingMode.Ideal);
            _editor.TextChanged += (s, e) =>
            {
                if (_internal) return;
                _commitTimer.Stop();
                _commitTimer.Start();
            };
            _editor.PreviewKeyDown += OnEditorKeyDown;

            var editorBorder = new Border
            {
                Background = CaptionBg,
                Margin = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(6),
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(1),
                Child = _editor
            };
            Grid.SetRow(editorBorder, 2);
            root.Children.Add(editorBorder);

            // ---- 状态栏 ----
            _status = new TextBlock
            {
                FontSize = 11.5,
                Foreground = SubTextBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };
            var statusBar = new Border
            {
                Background = CaptionBg,
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = _status
            };
            Grid.SetRow(statusBar, 3);
            root.Children.Add(statusBar);

            // 外壳：外面一圈透明留白放阴影，边框是一条黑色细线，
            // 这样白底窗口压在白色背景上也能看清边界。
            _shell = new Border
            {
                Margin = new Thickness(ShadowPad),
                Background = WindowBg,
                BorderBrush = EdgeBrush,
                BorderThickness = new Thickness(1),
                Child = root,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 18,
                    ShadowDepth = 3,
                    Direction = 270,
                    Opacity = 0.5,
                    Color = Colors.Black
                }
            };

            // 留白区域填近乎全透明的画刷（alpha=1），否则这一圈在分层窗口里是"点击穿透"，
            // 窗口边缘就拖不动、也缩放不了。
            var outer = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
            outer.Children.Add(_shell);
            Content = outer;

            // 最大化时去掉留白和边框，否则屏幕四周会漏出阴影空隙
            StateChanged += (s, e) => UpdateShellChrome();

            PreviewKeyDown += OnWindowKeyDown;
            Loaded += (s, e) => { ApplySystemCaptionColor(); _editor.Focus(); };
            SourceInitialized += (s, e) =>
            {
                ApplySystemCaptionColor();
                var src = PresentationSource.FromVisual(this) as System.Windows.Interop.HwndSource;
                if (src != null) src.AddHook(SystemHook);
            };
            Closed += (s, e) =>
            {
                if (ReferenceEquals(_current, this)) _current = null;
                MemoryTrim.Schedule();
            };
        }

        // ---------- 标题栏配色（跟随系统） ----------

        /// <summary>
        /// 让窗口跟资源管理器一个配色：
        /// 标题栏——系统开了"在标题栏上显示强调色"就用强调色，否则按浅色/深色主题取标准标题栏色；
        /// 正文/工具条/状态栏——跟着浅色/深色主题走。
        /// </summary>
        private void ApplySystemCaptionColor()
        {
            if (_captionGrid == null) return;

            bool dark = IsDarkTheme();
            uint packed = 0;
            bool accent = IsAccentOnTitleBar() && Native.DwmGetColorizationColor(out packed, out _) == 0;

            ApplyBodyPalette(dark);

            Color bg, fg, hover;

            if (accent)
            {
                // DWM 返回 0xAARRGGBB
                bg = Color.FromArgb(0xFF, (byte)((packed >> 16) & 0xFF), (byte)((packed >> 8) & 0xFF), (byte)(packed & 0xFF));
                fg = IsLight(bg) ? Color.FromRgb(0x1F, 0x23, 0x28) : Colors.White;
                hover = fg == Colors.White
                    ? Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0x1F, 0x00, 0x00, 0x00);
            }
            else if (dark)
            {
                bg = Color.FromRgb(0x20, 0x20, 0x20);     // Win10/11 深色标题栏
                fg = Colors.White;
                hover = Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
            }
            else
            {
                bg = Color.FromRgb(0xF3, 0xF3, 0xF3);     // 浅色标题栏
                fg = Color.FromRgb(0x1F, 0x23, 0x28);
                hover = Color.FromArgb(0x14, 0x00, 0x00, 0x00);
            }

            _captionGrid.Background = Frozen(bg);
            _captionHover = Frozen(hover);
            foreach (var tb in FindTextBlocks(_captionGrid))
                tb.Foreground = Frozen(fg);
        }

        /// <summary>
        /// 正文、工具条、状态栏、文本框的底色/文字色。这些画刷是共享实例，改 Color 即可全局生效。
        /// </summary>
        private void ApplyBodyPalette(bool dark)
        {
            if (dark)
            {
                WindowBg.Color = Color.FromRgb(0x1E, 0x1E, 0x1E);   // 正文底
                CaptionBg.Color = Color.FromRgb(0x27, 0x27, 0x27);  // 工具条 / 状态栏 / 文本框底
                LineBrush.Color = Color.FromRgb(0x3A, 0x3A, 0x3A);  // 分隔线
                TextBrush.Color = Color.FromRgb(0xEC, 0xEC, 0xEC);
                SubTextBrush.Color = Color.FromRgb(0x9C, 0x9C, 0x9C);
                HoverBrush.Color = Color.FromRgb(0x33, 0x33, 0x33);
                EdgeBrush.Color = Color.FromRgb(0x4A, 0x4A, 0x4A);  // 深色下黑边看不见，换成深灰细线
            }
            else
            {
                WindowBg.Color = Color.FromRgb(0xF7, 0xF8, 0xFA);
                CaptionBg.Color = Color.FromRgb(0xFF, 0xFF, 0xFF);
                LineBrush.Color = Color.FromRgb(0xE3, 0xE5, 0xEA);
                TextBrush.Color = Color.FromRgb(0x1F, 0x23, 0x28);
                SubTextBrush.Color = Color.FromRgb(0x7A, 0x80, 0x89);
                HoverBrush.Color = Color.FromRgb(0xEE, 0xF1, 0xF6);
                EdgeBrush.Color = Colors.Black;
            }
        }

        /// <summary>系统设置变化时重算标题栏颜色。</summary>
        private IntPtr SystemHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x001A          // WM_SETTINGCHANGE（改主题/强调色都会来）
                || msg == 0x031A       // WM_THEMECHANGED
                || msg == 0x0320)      // WM_DWMCOLORIZATIONCOLORCHANGED
            {
                ApplySystemCaptionColor();
            }
            return IntPtr.Zero;
        }

        private static bool IsAccentOnTitleBar()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (k == null) return false;
                    var v = k.GetValue("ColorPrevalence");
                    return v is int && (int)v == 1;
                }
            }
            catch { return false; }
        }

        private static bool IsDarkTheme()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k == null) return false;
                    var v = k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        /// <summary>判断颜色是否偏亮，亮的底用深色字。</summary>
        private static bool IsLight(Color c)
        {
            return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) > 150;
        }

        private static IEnumerable<TextBlock> FindTextBlocks(DependencyObject root)
        {
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                var tb = child as TextBlock;
                if (tb != null) yield return tb;
                foreach (var inner in FindTextBlocks(child)) yield return inner;
            }
        }

        // ---------- 对外接口 ----------

        /// <summary>
        /// 最大化时收掉阴影留白，还原时再放回来。
        /// 透明窗口最大化会比屏幕大出 WindowChrome 的 6 像素边框，这里补回来，
        /// 否则标题栏按钮会被挤到屏幕外。
        /// </summary>
        private void UpdateShellChrome()
        {
            if (_shell == null) return;
            bool max = WindowState == WindowState.Maximized;
            _shell.Margin = max ? new Thickness(6) : new Thickness(ShadowPad);
            _shell.BorderThickness = max ? new Thickness(0) : new Thickness(1);
            _shell.Effect = max ? null : new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.5,
                Color = Colors.Black
            };
        }

        /// <summary>刚开始识别：先给个占位提示。</summary>
        public void SetPending(string message)
        {
            _internal = true;
            _editor.Text = message;
            _internal = false;
            _editor.IsReadOnly = true;
            _undo.Clear();
            _redo.Clear();
            _snapshot = message;
            _status.Text = "正在识别…";
        }

        /// <summary>识别完成，填入结果。</summary>
        public void SetResult(OcrOutcome outcome)
        {
            string text = outcome != null ? outcome.BuildText() : string.Empty;

            _internal = true;
            _editor.Text = text;
            _internal = false;
            _editor.IsReadOnly = false;

            _undo.Clear();
            _redo.Clear();
            _snapshot = text;
            _commitTimer.Stop();

            if (outcome == null) { _status.Text = "识别失败"; return; }

            float sum = 0;
            foreach (var l in outcome.Lines) sum += l.Score;
            float avg = outcome.Lines.Count > 0 ? sum / outcome.Lines.Count : 0;

            _status.Text = string.Format("{0} 行 · 用时 {1} ms · 平均置信度 {2:P0} · 双击文本框可全选，Ctrl+Z 撤销",
                outcome.Lines.Count, outcome.ElapsedMs, avg);

            _editor.CaretIndex = _editor.Text.Length;
        }

        public void SetError(string message)
        {
            _internal = true;
            _editor.Text = message;
            _internal = false;
            _editor.IsReadOnly = false;
            _undo.Clear();
            _redo.Clear();
            _snapshot = message;
            _status.Text = "识别失败";
        }

        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        // ---------- 撤销 / 重做 ----------

        /// <summary>把"当前文本"作为一步记进撤销栈（连续输入会合并成一步）。</summary>
        private void Commit()
        {
            _commitTimer.Stop();
            string cur = _editor.Text;
            if (cur == _snapshot) return;
            _undo.Push(_snapshot);
            _redo.Clear();
            _snapshot = cur;
        }

        private void Undo()
        {
            Commit();
            if (_undo.Count == 0) { _status.Text = "没有可撤销的修改"; return; }
            _redo.Push(_snapshot);
            string text = _undo.Pop();
            SetTextInternal(text);
            _status.Text = "已撤销（可撤销 " + _undo.Count + " 步，可重做 " + _redo.Count + " 步）";
        }

        private void Redo()
        {
            Commit();
            if (_redo.Count == 0) { _status.Text = "没有可重做的修改"; return; }
            _undo.Push(_snapshot);
            string text = _redo.Pop();
            SetTextInternal(text);
            _status.Text = "已重做（可撤销 " + _undo.Count + " 步，可重做 " + _redo.Count + " 步）";
        }

        private void SetTextInternal(string text)
        {
            _internal = true;
            _editor.Text = text;
            _internal = false;
            _snapshot = text;
            _editor.CaretIndex = text.Length;
            _editor.ScrollToEnd();
        }

        /// <summary>执行一次整体替换类操作（合并多行、切换标点），并记入撤销栈。</summary>
        private void ApplyTransform(Func<string, string> transform)
        {
            _commitTimer.Stop();
            string before = _editor.Text;
            string after = transform(before);
            if (after == before) { _status.Text = "没有需要转换的内容"; return; }

            _undo.Push(before);
            _redo.Clear();
            SetTextInternal(after);
            _status.Text = "已处理（可撤销 " + _undo.Count + " 步）";
        }

        private void CopyAll()
        {
            if (_editor.Text.Length == 0) { _status.Text = "没有可复制的内容"; return; }
            try
            {
                Clipboard.SetText(_editor.Text);
                _status.Text = "已复制 " + _editor.Text.Length + " 个字符到剪贴板";
            }
            catch (Exception ex)
            {
                _status.Text = "复制失败：" + ex.Message;
            }
        }

        // ---------- 文本处理 ----------

        private static bool IsCjk(char c)
        {
            return (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF)
                || (c >= 0x3000 && c <= 0x303F) || (c >= 0xFF00 && c <= 0xFFEF);
        }

        /// <summary>把所有行拼成一行：中文直接接，英文补一个空格，行尾连字符去掉。</summary>
        private static string MergeLines(string text)
        {
            var parts = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var sb = new StringBuilder(text.Length);

            foreach (var raw in parts)
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;

                if (sb.Length > 0)
                {
                    char last = sb[sb.Length - 1];
                    char first = line[0];
                    if (last == '-')
                    {
                        sb.Length--;                       // 英文换行连字符：直接拼上
                    }
                    else if (!IsCjk(last) && !IsCjk(first))
                    {
                        sb.Append(' ');                    // 英文单词之间补个空格
                    }
                }
                sb.Append(line);
            }

            // 压掉连续空格
            var result = new StringBuilder(sb.Length);
            bool prevSpace = false;
            foreach (char c in sb.ToString())
            {
                bool isSpace = c == ' ' || c == '\t';
                if (isSpace && prevSpace) continue;
                result.Append(isSpace ? ' ' : c);
                prevSpace = isSpace;
            }
            return result.ToString().Trim();
        }

        /// <summary>中文全角标点 → 英文半角。</summary>
        private static string ToEnglishPunctuation(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '，': sb.Append(','); break;
                    case '。': sb.Append('.'); break;
                    case '、': sb.Append(','); break;
                    case '；': sb.Append(';'); break;
                    case '：': sb.Append(':'); break;
                    case '？': sb.Append('?'); break;
                    case '！': sb.Append('!'); break;
                    case '“': sb.Append('"'); break;
                    case '”': sb.Append('"'); break;
                    case '‘': sb.Append('\''); break;
                    case '’': sb.Append('\''); break;
                    case '（': sb.Append('('); break;
                    case '）': sb.Append(')'); break;
                    case '《': sb.Append('<'); break;
                    case '》': sb.Append('>'); break;
                    case '【': sb.Append('['); break;
                    case '】': sb.Append(']'); break;
                    case '「': sb.Append('"'); break;
                    case '」': sb.Append('"'); break;
                    case '『': sb.Append('"'); break;
                    case '』': sb.Append('"'); break;
                    case '—': sb.Append('-'); break;
                    case '～': sb.Append('~'); break;
                    case '％': sb.Append('%'); break;
                    case '＃': sb.Append('#'); break;
                    case '　': sb.Append(' '); break;
                    default:
                        // 全角数字/字母转半角
                        if (c >= '０' && c <= '９') sb.Append((char)('0' + (c - '０')));
                        else if (c >= 'Ａ' && c <= 'Ｚ') sb.Append((char)('A' + (c - 'Ａ')));
                        else if (c >= 'ａ' && c <= 'ｚ') sb.Append((char)('a' + (c - 'ａ')));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        /// <summary>英文半角标点 → 中文全角（引号自动配对；数字之间的小数点、千分位不动）。</summary>
        private static string ToChinesePunctuation(string s)
        {
            var sb = new StringBuilder(s.Length);
            bool doubleQuoteOpen = false, singleQuoteOpen = false;

            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                char prev = i > 0 ? s[i - 1] : '\0';
                char next = i + 1 < s.Length ? s[i + 1] : '\0';
                bool betweenDigits = char.IsDigit(prev) && char.IsDigit(next);

                switch (c)
                {
                    case ',':
                        sb.Append(betweenDigits ? ',' : '，');
                        break;
                    case '.':
                        sb.Append(betweenDigits ? '.' : '。');
                        break;
                    case ';': sb.Append('；'); break;
                    case ':': sb.Append('：'); break;
                    case '?': sb.Append('？'); break;
                    case '!': sb.Append('！'); break;
                    case '(': sb.Append('（'); break;
                    case ')': sb.Append('）'); break;
                    case '"':
                        sb.Append(doubleQuoteOpen ? '”' : '“');
                        doubleQuoteOpen = !doubleQuoteOpen;
                        break;
                    case '\'':
                        sb.Append(singleQuoteOpen ? '’' : '‘');
                        singleQuoteOpen = !singleQuoteOpen;
                        break;
                    case ' ':
                        sb.Append('　');   // 半角空格 → 全角空格
                        break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        // ---------- 界面零件 ----------

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static TextBlock Glyph(string code, double size)
        {
            return Glyph(code, size, SubTextBrush);
        }

        private static TextBlock Glyph(string code, double size, Brush brush)
        {
            return new TextBlock
            {
                Text = code,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = size,
                Foreground = brush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        private Button CaptionButton(string code, string tooltip, Action onClick, bool isClose = false)
        {
            var btn = new Button
            {
                Width = 46,
                Height = 30,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = tooltip,
                Content = Glyph(code, 10),
                Focusable = false
            };
            btn.Template = FlatTemplate();
            btn.MouseEnter += (s, e) => btn.Background = isClose
                ? new SolidColorBrush(Color.FromRgb(0xE8, 0x11, 0x23))
                : _captionHover;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            btn.Click += (s, e) => onClick();
            WindowChrome.SetIsHitTestVisibleInChrome(btn, true);
            return btn;
        }

        private void StyleCaptionToggle(ToggleButton btn)
        {
            btn.Template = FlatTemplate();
            btn.Cursor = Cursors.Hand;
            btn.MouseEnter += (s, e) => btn.Background = _captionHover;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
        }

        private Button ToolButton(string text, string tooltip, Action onClick)
        {
            var btn = new Button
            {
                Content = new TextBlock { Text = text, FontSize = 12.5, Foreground = TextBrush },
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = tooltip,
                Cursor = Cursors.Hand,
                Focusable = false
            };
            btn.Template = FlatTemplate();
            btn.MouseEnter += (s, e) => btn.Background = HoverBrush;
            btn.MouseLeave += (s, e) => btn.Background = Brushes.Transparent;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private static Border Separator()
        {
            return new Border
            {
                Width = 1,
                Margin = new Thickness(6, 6, 6, 6),
                Background = LineBrush
            };
        }

        /// <summary>无边框、圆角、带按下的极简按钮模板。</summary>
        private static ControlTemplate FlatTemplate()
        {
            var template = new ControlTemplate(typeof(ButtonBase));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetBinding(Border.BackgroundProperty,
                new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetValue(Border.PaddingProperty,
                new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            template.VisualTree = border;
            return template;
        }

        private static void ToggleMaximize(Window w)
        {
            w.WindowState = w.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void ToggleMaximize()
        {
            ToggleMaximize(this);
        }

        private void OnEditorKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
            if (!ctrl) return;

            if (e.Key == Key.Z && !shift)
            {
                Undo();
                e.Handled = true;
            }
            else if (e.Key == Key.Y || (e.Key == Key.Z && shift))
            {
                Redo();
                e.Handled = true;
            }
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }
    }
}