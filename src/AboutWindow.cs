using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SnapTool
{
    /// <summary>程序自身的固定信息（名称 / 版本 / 路径），集中一处，避免各处硬编码。</summary>
    internal static class AppInfo
    {
        public const string Name = "SnapTool";

        /// <summary>形如 2.1.2 的版本号，取自程序集（AssemblyInfo.cs 里那一处就是唯一来源）。</summary>
        public static string Version
        {
            get
            {
                try
                {
                    var asm = Assembly.GetExecutingAssembly();
                    var info = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                        asm, typeof(AssemblyInformationalVersionAttribute));
                    if (info != null && !string.IsNullOrEmpty(info.InformationalVersion))
                        return info.InformationalVersion;
                    var v = asm.GetName().Version;
                    return v == null ? "未知" : string.Format("{0}.{1}.{2}", v.Major, v.Minor, v.Build);
                }
                catch { return "未知"; }
            }
        }

        /// <summary>当前 exe 的完整路径。</summary>
        public static string ExePath
        {
            get
            {
                try { return Process.GetCurrentProcess().MainModule.FileName; }
                catch
                {
                    try { return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SnapTool.exe"); }
                    catch { return "未知"; }
                }
            }
        }

        public const string GitHubUrl = "https://github.com/Kulangwentao/SnapTool";
    }

    /// <summary>
    /// 「关于」窗口：显示版本号、程序位置、运行日志位置。
    /// 用系统原生标题栏（会自动跟随深色/浅色主题），不用自绘，保持简单。
    /// </summary>
    internal sealed class AboutWindow : Window
    {
        private static AboutWindow _current;

        public static void ShowAbout()
        {
            if (_current != null)
            {
                try { _current.Activate(); return; } catch { _current = null; }
            }
            _current = new AboutWindow();
            _current.Show();
        }

        private AboutWindow()
        {
            bool dark = IsDarkTheme();
            Color bg = dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xFA, 0xFA, 0xFA);
            Color fg = dark ? Color.FromRgb(0xEC, 0xEC, 0xEC) : Color.FromRgb(0x1F, 0x23, 0x28);
            Color sub = dark ? Color.FromRgb(0xA0, 0xA0, 0xA0) : Color.FromRgb(0x6B, 0x70, 0x75);
            Color line = dark ? Color.FromRgb(0x3A, 0x3A, 0x3A) : Color.FromRgb(0xE2, 0xE2, 0xE2);

            Title = "关于 " + AppInfo.Name;
            Width = 520;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            Background = new SolidColorBrush(bg);
            SnapsToDevicePixels = true;
            UseLayoutRounding = true;

            var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };

            // ---- 顶部：图标 + 名称 + 版本 ----
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = LoadExeIcon();
            if (icon != null)
            {
                head.Children.Add(new Image
                {
                    Source = icon,
                    Width = 48,
                    Height = 48,
                    Margin = new Thickness(0, 0, 14, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            var titleBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleBox.Children.Add(new TextBlock
            {
                Text = AppInfo.Name,
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(fg)
            });
            titleBox.Children.Add(new TextBlock
            {
                Text = "版本 " + AppInfo.Version,
                FontSize = 13,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = new SolidColorBrush(sub)
            });
            head.Children.Add(titleBox);
            root.Children.Add(head);

            root.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 16, 0, 14),
                Background = new SolidColorBrush(line)
            });

            root.Children.Add(InfoRow("功能", "Ctrl+右键 截图 / 贴图 / 离线 OCR", fg, sub));
            root.Children.Add(InfoRow("联系邮箱", "kulangwentao@126.com", fg, sub));
            root.Children.Add(InfoRow("项目主页", AppInfo.GitHubUrl, fg, sub));

            // ---- 底部按钮 ----
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };

            var logBtn = MakeButton("打开日志", dark);
            logBtn.Click += (s, e) =>
            {
                try
                {
                    Log.Info("用户从『关于』窗口打开了日志目录");
                    // 优先选中当天那个文件，用户一眼就能找到
                    string file = Log.CurrentFile;
                    if (!string.IsNullOrEmpty(file) && System.IO.File.Exists(file))
                    {
                        try { Process.Start("explorer.exe", "/select,\"" + file + "\""); return; }
                        catch { }
                    }
                    Process.Start("explorer.exe", Log.Dir);
                }
                catch (Exception ex) { Log.Ex("从关于窗口打开日志目录失败", ex); }
            };
            buttons.Children.Add(logBtn);

            var okBtn = MakeButton("确定", dark, true);
            okBtn.IsDefault = true;
            okBtn.Click += (s, e) => Close();
            buttons.Children.Add(okBtn);

            root.Children.Add(buttons);
            Content = root;

            KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Close(); };
            Closed += (s, e) => { if (ReferenceEquals(_current, this)) _current = null; };
        }

        /// <summary>一行“标签 + 值”，值可以自动换行。</summary>
        private static FrameworkElement InfoRow(string label, string value, Color fg, Color sub)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var lb = new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = new SolidColorBrush(sub),
                Margin = new Thickness(0, 1, 0, 0)
            };
            Grid.SetColumn(lb, 0);
            g.Children.Add(lb);

            var vb = new TextBlock
            {
                Text = value,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(fg)
            };
            Grid.SetColumn(vb, 1);
            g.Children.Add(vb);
            return g;
        }

        private static Button MakeButton(string text, bool dark, bool primary = false)
        {
            var b = new Button
            {
                Content = text,
                MinWidth = 82,
                Height = 30,
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 12.5,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            Color bg = primary
                ? (dark ? Color.FromRgb(0x2D, 0x5B, 0x9E) : Color.FromRgb(0x00, 0x67, 0xC0))
                : (dark ? Color.FromRgb(0x33, 0x33, 0x33) : Color.FromRgb(0xEC, 0xEC, 0xEC));
            Color fg = primary ? Colors.White : (dark ? Color.FromRgb(0xE8, 0xE8, 0xE8) : Color.FromRgb(0x1F, 0x23, 0x28));

            b.Background = new SolidColorBrush(bg);
            b.Foreground = new SolidColorBrush(fg);
            b.BorderBrush = new SolidColorBrush(dark ? Color.FromRgb(0x44, 0x44, 0x44) : Color.FromRgb(0xCC, 0xCC, 0xCC));
            b.BorderThickness = new Thickness(1);

            // 去掉 WPF 默认按钮的蓝底/立体感，保证深浅色下都是平铺色块
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border), "bd");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            border.SetBinding(Border.BackgroundProperty,
                new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty,
                new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty,
                new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            template.VisualTree = border;
            b.Template = template;

            // 悬停/按下时给一点点反馈（用透明度最简单，深浅色都成立）
            b.MouseEnter += (s, e) => b.Opacity = 0.86;
            b.MouseLeave += (s, e) => b.Opacity = 1.0;
            b.PreviewMouseLeftButtonDown += (s, e) => b.Opacity = 0.72;
            b.PreviewMouseLeftButtonUp += (s, e) => b.Opacity = 0.86;

            return b;
        }

        /// <summary>从 exe 里取出图标，作为“关于”窗口的头像。</summary>
        private static ImageSource LoadExeIcon()
        {
            try
            {
                using (var ico = System.Drawing.Icon.ExtractAssociatedIcon(AppInfo.ExePath))
                {
                    if (ico == null) return null;
                    var bmp = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { return null; }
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
    }
}
