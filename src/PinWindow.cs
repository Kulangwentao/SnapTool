using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>
    /// 贴在屏幕上的截图窗口。
    /// 左键拖动移动 / 滚轮缩放 / 双击关闭（关闭时把当前图放回剪贴板）/
    /// Ctrl+左键拖出为文件 / 右键出绘图工具。
    /// </summary>
    internal sealed class PinWindow : Window
    {
        private const double ShadowPad = 14;
        private const double Bw = 1;

        private readonly BitmapSource _image;
        private readonly Rect _initialRect;   // 选区在屏幕上的物理矩形（可能为空）
        private readonly PinCanvas _canvas;
        private readonly Border _frame;
        private static readonly DropShadowEffect _shadow = FreezeShadow();

        private static DropShadowEffect FreezeShadow()
        {
            var e = new DropShadowEffect
            {
                BlurRadius = 18,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.5,
                Color = Colors.Black
            };
            try { e.Freeze(); } catch { }
            return e;
        }

        private double _zoom = 1.0;
        private double _baseScale = 1.0;  // 1 图像像素 = 多少 DIP
        private double _baseScaleX = 1.0;

        private ToolKind _tool = ToolKind.None;
        private Brush _stroke = Frozen(Color.FromRgb(0xFF, 0x3B, 0x30));
        private double _thickness = 3;

        private bool _moving;
        private Native.POINT _moveStart;
        private double _moveStartLeft, _moveStartTop;

        private bool _drawing;
        private DrawShape _preview;
        private Point _drawStart;

        // 性能诊断用：拖动/关闭到底花了多少时间（只在 SNAPTOOL_LOG_DEBUG=1 时写日志）
        private int _moveCount;
        private long _moveCostMs;

        public PinWindow(BitmapSource image) : this(image, Rect.Empty)
        {
        }

        /// <param name="screenRect">选区在屏幕上的物理矩形，贴图会就地出现；传 Rect.Empty 则跟随光标。</param>
        public PinWindow(BitmapSource image, Rect screenRect)
        {
            _image = image;
            _initialRect = screenRect;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;
            FontFamily = new FontFamily("Microsoft YaHei UI");

            _canvas = new PinCanvas
            {
                Image = image,
                Cursor = Cursors.SizeAll,
                Focusable = true,
                SnapsToDevicePixels = true
            };
            // 缩放质量：1:1 时用 NearestNeighbor（不做任何插值，最省），放大缩小才用 Linear。
            // 之前恒定 HighQuality（Fant 滤镜），在软件合成的分层窗口上非常费，拖动时明显掉帧。
            RenderOptions.SetBitmapScalingMode(_canvas, BitmapScalingMode.Linear);

            _frame = new Border
            {
                Margin = new Thickness(ShadowPad),
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(Bw),
                Child = _canvas,
                Effect = _shadow
            };

            var root = new Grid { Background = Brushes.Transparent };
            root.Children.Add(_frame);
            Content = root;

            Loaded += OnLoadedHandler;
        }

        /// <summary>按当前缩放比例挑一个最省的位图缩放模式。</summary>
        private void UpdateScalingMode()
        {
            double dpi = 1;
            try { dpi = VisualTreeHelper.GetDpi(this).DpiScaleX; } catch { }
            double ratio = _baseScale * _zoom * dpi;      // 1 个图像像素最终占几个物理像素
            var mode = Math.Abs(ratio - 1.0) < 0.02 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.Linear;
            if (RenderOptions.GetBitmapScalingMode(_canvas) != mode)
                RenderOptions.SetBitmapScalingMode(_canvas, mode);
        }

        private static Brush Frozen(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        /// <summary>自检用：直接往贴图上加一条标注。</summary>
        internal void AddShapeForTest(DrawShape shape)
        {
            if (shape == null) return;
            _canvas.Shapes.Add(shape);
            _canvas.InvalidateVisual();
        }

        // ---------- 初始化 ----------

        private void OnLoadedHandler(object sender, RoutedEventArgs e)
        {
            var t = System.Diagnostics.Stopwatch.StartNew();

            double s = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (s <= 0) s = 1;

            // 有选区时，按选区所在显示器的缩放比例摆放，保证和原截图逐像素对齐
            bool anchored = !_initialRect.IsEmpty && _initialRect.Width > 0 && _initialRect.Height > 0;
            int anchorX, anchorY;
            double left, top;

            if (anchored)
            {
                anchorX = (int)Math.Round(_initialRect.X + _initialRect.Width / 2);
                anchorY = (int)Math.Round(_initialRect.Y + _initialRect.Height / 2);
                var monitorScale = Native.GetMonitorScale(
                    Native.MonitorFromPoint(new Native.POINT(anchorX, anchorY), Native.MONITOR_DEFAULTTONEAREST));
                if (monitorScale > 0) s = monitorScale;
            }
            else
            {
                var cur0 = Native.CursorPos();
                anchorX = cur0.X;
                anchorY = cur0.Y;
            }

            _baseScale = 1.0 / s;
            _baseScaleX = s;
            ApplySize();

            if (anchored)
            {
                // 就地贴在选区上：窗口内容区左上角 = 选区左上角
                left = _initialRect.X / s - ContentOffset;
                top = _initialRect.Y / s - ContentOffset;
            }
            else
            {
                // 没有选区信息时退回到跟随光标
                left = anchorX / s - Width / 2;
                top = anchorY / s - 30;
            }

            var work = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(anchorX, anchorY)).WorkingArea;
            double workLeft = work.Left / s, workTop = work.Top / s;
            double workW = work.Width / s, workH = work.Height / s;

            if (left + Width > workLeft + workW) left = workLeft + workW - Width;
            if (top + Height > workTop + workH) top = workTop + workH - Height;
            if (left < workLeft) left = workLeft;
            if (top < workTop) top = workTop;

            // 对齐到物理像素，避免贴图和原图之间出现半像素模糊
            Left = Math.Round(left * s) / s;
            Top = Math.Round(top * s) / s;

            // 截完立即进剪贴板：异步写，别让剪贴板把界面顶住
            long beforeClip = t.ElapsedMilliseconds;
            ClipboardService.SetImage(_image);
            long clipMs = t.ElapsedMilliseconds - beforeClip;

            _canvas.InvalidateVisual();
            Log.Debug(string.Format("贴图初始化: 总 {0} ms（文末 ApplySize 之前 {1} ms、投递剪贴板 {2} ms），DPI 缩放 {3}",
                t.ElapsedMilliseconds, beforeClip, clipMs, s));
            Log.Debug(string.Format("贴图诊断: canvas={0:0.##}x{1:0.##} 窗口={2:0.##}x{3:0.##} 图像={4} 格式={5} 画布图像={6}",
                _canvas.ActualWidth, _canvas.ActualHeight, ActualWidth, ActualHeight,
                _image != null ? _image.PixelWidth + "x" + _image.PixelHeight : "null",
                _image != null ? _image.Format.ToString() : "-",
                _canvas.Image != null ? "有" : "空"));
        }

        private void ApplySize()
        {
            double cw = Math.Max(1, _image.PixelWidth * _baseScale * _zoom);
            double ch = Math.Max(1, _image.PixelHeight * _baseScale * _zoom);
            _canvas.Width = cw;
            _canvas.Height = ch;
            Width = cw + ShadowPad * 2 + Bw * 2;
            Height = ch + ShadowPad * 2 + Bw * 2;
            if (_canvas.IsLoaded) UpdateScalingMode();
        }

        private double ContentOffset { get { return ShadowPad + Bw; } }

        // ---------- 鼠标 ----------

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();

            if (e.ClickCount == 2 && _tool == ToolKind.None)
            {
                CloseAndCopy();
                e.Handled = true;
                return;
            }

            // Ctrl + 左键拖动：随时可以把当前图拖出去落盘（优先于移动和绘图）
            if (Native.IsCtrlDown())
            {
                StartFileDrag();
                e.Handled = true;
                return;
            }

            if (_tool == ToolKind.None)
            {
                _moving = true;
                _moveStart = Native.CursorPos();
                _moveStartLeft = Left;
                _moveStartTop = Top;
                // 拖动期间先摘掉阴影：分层窗口 + 模糊效果每帧都要重算，是卡顿的主要来源，
                // 松手后再挂回来（静止时观感不变）
                if (_frame != null) _frame.Effect = null;
                CaptureMouse();
                e.Handled = true;
                return;
            }

            _drawing = true;
            _drawStart = ToImage(e.GetPosition(_canvas));
            _preview = CreateShape(_tool, _drawStart);
            _canvas.Preview = _preview;
            _canvas.InvalidateVisual();
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_moving)
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                var c = Native.CursorPos();
                double s = _baseScaleX > 0 ? _baseScaleX : 1;
                double newLeft = _moveStartLeft + (c.X - _moveStart.X) / s;
                double newTop = _moveStartTop + (c.Y - _moveStart.Y) / s;

                // 鼠标事件比屏幕刷新快得多，位置没实质变化就别动窗口，省掉大量无效重绘
                if (Math.Abs(newLeft - Left) >= 0.5 / s || Math.Abs(newTop - Top) >= 0.5 / s)
                {
                    Left = newLeft;
                    Top = newTop;
                }
                _moveCount++;
                _moveCostMs += t.ElapsedMilliseconds;
                e.Handled = true;
                return;
            }

            if (_drawing && _preview != null)
            {
                var p = ToImage(e.GetPosition(_canvas));
                var free = _preview as FreehandShape;
                if (free != null) free.Points.Add(p);
                else
                {
                    var line = _preview as LineShape;
                    if (line != null) { line.B = p; }
                    var rect = _preview as RectShape;
                    if (rect != null) { rect.B = p; }
                    var arrow = _preview as ArrowShape;
                    if (arrow != null) { arrow.B = p; }
                }
                _canvas.InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);

            if (_moving)
            {
                _moving = false;
                ReleaseMouseCapture();
                if (_frame != null) _frame.Effect = _shadow;      // 阴影挂回来
                Log.Debug(string.Format("贴图拖动结束：{0} 次移动事件，窗口定位累计 {1} ms",
                    _moveCount, _moveCostMs));
                _moveCount = 0;
                _moveCostMs = 0;
                e.Handled = true;
                return;
            }

            if (_drawing)
            {
                _drawing = false;
                ReleaseMouseCapture();
                if (_preview != null)
                {
                    _canvas.Shapes.Add(_preview);
                    _canvas.Preview = null;
                    _preview = null;
                }
                _canvas.InvalidateVisual();
                e.Handled = true;
            }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (e.Delta == 0) return;

            double s = _baseScaleX > 0 ? _baseScaleX : 1;
            var sp = PointToScreen(e.GetPosition(this));
            var screenDip = new Point(sp.X / s, sp.Y / s);

            ApplyZoomAt(e.Delta > 0 ? _zoom * 1.15 : _zoom / 1.15, screenDip);
            e.Handled = true;
        }

        /// <summary>
        /// 以屏幕上的某个点为中心缩放（保持该点下的图像内容不移动）。
        /// </summary>
        internal void ApplyZoomAt(double newZoom, Point screenDip)
        {
            double oldZoom = _zoom;
            newZoom = Math.Max(0.08, Math.Min(8.0, newZoom));
            if (Math.Abs(newZoom - oldZoom) < 1e-6) return;

            double localX = screenDip.X - Left - ContentOffset;
            double localY = screenDip.Y - Top - ContentOffset;
            double imgX = localX / (_baseScale * oldZoom);
            double imgY = localY / (_baseScale * oldZoom);

            _zoom = newZoom;
            ApplySize();

            Left = screenDip.X - ContentOffset - imgX * _baseScale * newZoom;
            Top = screenDip.Y - ContentOffset - imgY * _baseScale * newZoom;
        }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseRightButtonDown(e);
            var cm = BuildContextMenu();
            cm.PlacementTarget = _canvas;
            cm.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
            cm.IsOpen = true;
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Key == Key.Escape)
            {
                if (_drawing) { CancelDrawing(); }
                else { CloseAndCopy(); }
                e.Handled = true;
            }
            else if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                Undo();
                e.Handled = true;
            }
        }

        private void CancelDrawing()
        {
            _drawing = false;
            ReleaseMouseCapture();
            _preview = null;
            _canvas.Preview = null;
            _canvas.InvalidateVisual();
        }

        // ---------- 坐标与绘制 ----------

        private Point ToImage(Point dipInCanvas)
        {
            double k = _canvas.PixelRatio;
            if (k <= 0) k = 1;
            return new Point(dipInCanvas.X / k, dipInCanvas.Y / k);
        }

        private DrawShape CreateShape(ToolKind tool, Point p)
        {
            switch (tool)
            {
                case ToolKind.Pen:
                    var free = new FreehandShape { Stroke = _stroke, Thickness = _thickness };
                    free.Points.Add(p);
                    return free;
                case ToolKind.Line:
                    return new LineShape { Stroke = _stroke, Thickness = _thickness, A = p, B = p };
                case ToolKind.Rect:
                    return new RectShape { Stroke = _stroke, Thickness = _thickness, A = p, B = p };
                case ToolKind.Arrow:
                    return new ArrowShape { Stroke = _stroke, Thickness = _thickness, A = p, B = p };
            }
            return null;
        }

        private void SetTool(ToolKind tool)
        {
            _tool = tool;
            _canvas.Cursor = tool == ToolKind.None ? Cursors.SizeAll : Cursors.Cross;
        }

        private void Undo()
        {
            if (_canvas.Shapes.Count == 0) return;
            _canvas.Shapes.RemoveAt(_canvas.Shapes.Count - 1);
            _canvas.InvalidateVisual();
        }

        private void ClearShapes()
        {
            _canvas.Shapes.Clear();
            _canvas.InvalidateVisual();
        }

        // ---------- 输出 ----------

        /// <summary>把截图和标注合成一张位图（原图像素 1:1）。</summary>
        public BitmapSource RenderAnnotated()
        {
            int pw = _image.PixelWidth;
            int ph = _image.PixelHeight;

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(_image, new Rect(0, 0, pw, ph));
                foreach (var s in _canvas.Shapes) s.Render(dc);
                if (_canvas.Preview != null) _canvas.Preview.Render(dc);
            }

            var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        private void CloseAndCopy()
        {
            var t = System.Diagnostics.Stopwatch.StartNew();
            var img = RenderAnnotated();
            long renderMs = t.ElapsedMilliseconds;
            ClipboardService.SetImage(img);
            long clipMs = t.ElapsedMilliseconds - renderMs;
            Close();
            Log.Debug(string.Format("贴图关闭：合成标注 {0} ms、投递剪贴板 {1} ms、Close {2} ms",
                renderMs, clipMs, t.ElapsedMilliseconds - renderMs - clipMs));
        }

        private void StartFileDrag()
        {
            string temp = null;
            try
            {
                temp = ImageIO.SaveToTemp(RenderAnnotated());
                var data = new DataObject(DataFormats.FileDrop, new[] { temp });
                var effect = DragDrop.DoDragDrop(_canvas, data, DragDropEffects.Copy);
                if (effect == DragDropEffects.None)
                {
                    // 没有落在任何能接收文件的地方，退回到默认目录
                    ImageIO.SaveToDefaultFolder(RenderAnnotated());
                }
            }
            catch
            {
                try { ImageIO.SaveToDefaultFolder(RenderAnnotated()); } catch { }
            }
            finally
            {
                ImageIO.TryDelete(temp);
            }
        }

        private void SaveAs()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG 图片 (*.png)|*.png",
                DefaultExt = ".png",
                FileName = "截图_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png",
                InitialDirectory = ImageIO.DefaultFolder
            };
            if (dlg.ShowDialog(this) == true)
            {
                try { ImageIO.SavePng(RenderAnnotated(), dlg.FileName); }
                catch (Exception ex) { MessageBox.Show("保存失败：" + ex.Message, "SnapTool"); }
            }
        }

        // ---------- 右键菜单 ----------

        private ContextMenu BuildContextMenu()
        {
            var cm = new ContextMenu();

            cm.Items.Add(MakeToolItem("移动 / 选择", ToolKind.None));
            cm.Items.Add(MakeToolItem("画笔", ToolKind.Pen));
            cm.Items.Add(MakeToolItem("直线", ToolKind.Line));
            cm.Items.Add(MakeToolItem("方框", ToolKind.Rect));
            cm.Items.Add(MakeToolItem("箭头", ToolKind.Arrow));
            cm.Items.Add(new Separator());

            var colorMenu = new MenuItem { Header = "颜色" };
            AddColor(colorMenu, "红", Color.FromRgb(0xFF, 0x3B, 0x30));
            AddColor(colorMenu, "黄", Color.FromRgb(0xFF, 0xCC, 0x00));
            AddColor(colorMenu, "绿", Color.FromRgb(0x34, 0xC7, 0x59));
            AddColor(colorMenu, "蓝", Color.FromRgb(0x0A, 0x84, 0xFF));
            AddColor(colorMenu, "白", Colors.White);
            AddColor(colorMenu, "黑", Colors.Black);
            cm.Items.Add(colorMenu);

            var widthMenu = new MenuItem { Header = "线宽" };
            AddWidth(widthMenu, "细", 2);
            AddWidth(widthMenu, "中", 3.5);
            AddWidth(widthMenu, "粗", 6);
            cm.Items.Add(widthMenu);
            cm.Items.Add(new Separator());

            var undo = new MenuItem { Header = "撤销 (Ctrl+Z)", IsEnabled = _canvas.Shapes.Count > 0 };
            undo.Click += (s, e) => Undo();
            cm.Items.Add(undo);

            var clear = new MenuItem { Header = "清空标注", IsEnabled = _canvas.Shapes.Count > 0 };
            clear.Click += (s, e) => ClearShapes();
            cm.Items.Add(clear);
            cm.Items.Add(new Separator());

            var copy = new MenuItem { Header = "复制到剪贴板" };
            copy.Click += (s, e) => ClipboardService.SetImage(RenderAnnotated());
            cm.Items.Add(copy);

            var save = new MenuItem { Header = "另存为…" };
            save.Click += (s, e) => SaveAs();
            cm.Items.Add(save);
            cm.Items.Add(new Separator());

            var close = new MenuItem { Header = "关闭（并复制）" };
            close.Click += (s, e) => CloseAndCopy();
            cm.Items.Add(close);

            return cm;
        }

        private MenuItem MakeToolItem(string header, ToolKind kind)
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = _tool == kind };
            item.Click += (s, e) => SetTool(kind);
            return item;
        }

        private void AddColor(MenuItem parent, string name, Color color)
        {
            var swatch = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(color),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0)),
                BorderThickness = new Thickness(1)
            };
            var item = new MenuItem
            {
                Header = name,
                Icon = swatch,
                IsCheckable = true,
                IsChecked = ColorsEqual(((SolidColorBrush)_stroke).Color, color)
            };
            item.Click += (s, e) =>
            {
                _stroke = Frozen(color);
                SetTool(_tool == ToolKind.None ? ToolKind.Pen : _tool); // 选了颜色就默认用画笔
            };
            parent.Items.Add(item);
        }

        private void AddWidth(MenuItem parent, string name, double value)
        {
            var item = new MenuItem
            {
                Header = name,
                IsCheckable = true,
                IsChecked = Math.Abs(_thickness - value) < 0.01
            };
            item.Click += (s, e) => _thickness = value;
            parent.Items.Add(item);
        }

        private static bool ColorsEqual(Color a, Color b)
        {
            return a.R == b.R && a.G == b.G && a.B == b.B;
        }
    }
}