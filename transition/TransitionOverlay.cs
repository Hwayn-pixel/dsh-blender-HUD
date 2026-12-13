using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using Rectangle = System.Windows.Shapes.Rectangle;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using Path = System.IO.Path;
using Brush = System.Windows.Media.Brush;

using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BlenderModeTransition
{
    internal static class Win32
    {
        public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int max);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, uint flags);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr hWnd, bool altTab);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
        [DllImport("gdi32.dll")] public static extern int GetDeviceCaps(IntPtr hdc, int index);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        public const int SW_MINIMIZE = 6;
        public const int SW_RESTORE = 9;
        public const int SM_XVIRTUALSCREEN = 76;
        public const int SM_YVIRTUALSCREEN = 77;
        public const int SM_CXVIRTUALSCREEN = 78;
        public const int SM_CYVIRTUALSCREEN = 79;
        public const uint PW_RENDERFULLCONTENT = 2;
    }

    internal sealed class Options
    {
        public string Base = "http://127.0.0.1:64591";
        public string Session = "";
        public int Duration = 1600;
        public string BlenderExe = @"D:\blender.exe";
        public string HudExe = "";
        public string ReadyFile = Path.Combine(Path.GetTempPath(), "blender-mode-transition.ready");
        public string TestDsh = "";
        public string TestBlender = "";
        public string ShotDir = "";
        public bool NoClose = false;
        public bool AutoStart = true;
        public bool Sound = false;
        public double ScaleOverride = 0;

        private static string NextArg(string[] args, ref int index)
        {
            if (index + 1 >= args.Length) return "";
            index++;
            return args[index];
        }

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                switch (a)
                {
                    case "--base": o.Base = NextArg(args, ref i); break;
                    case "--session": o.Session = NextArg(args, ref i); break;
                    case "--duration": int.TryParse(NextArg(args, ref i), out o.Duration); break;
                    case "--blender-exe": o.BlenderExe = NextArg(args, ref i); break;
                    case "--hud-exe": o.HudExe = NextArg(args, ref i); break;
                    case "--ready-file": o.ReadyFile = NextArg(args, ref i); break;
                    case "--test-dsh": o.TestDsh = NextArg(args, ref i); break;
                    case "--test-blender": o.TestBlender = NextArg(args, ref i); break;
                    case "--shot-dir": o.ShotDir = NextArg(args, ref i); break;
                    case "--no-close": o.NoClose = true; break;
                    case "--no-autostart": o.AutoStart = false; break;
                    case "--sound": o.Sound = true; break;
                    case "--scale": double.TryParse(NextArg(args, ref i), out o.ScaleOverride); break;
                }
            }
            if (o.Duration < 500) o.Duration = 1600;
            if (string.IsNullOrEmpty(o.HudExe))
                o.HudExe = FindHudExe();
            return o;
        }

        private static string FindHudExe()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < 4 && dir != null; i++)
            {
                string candidate = Path.Combine(dir.FullName, "hud", "src", "HudShell.exe");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            return Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "hud", "src", "HudShell.exe"));
        }
    }

    internal sealed class Scene
    {
        public BitmapSource DshShot;
        public BitmapSource BlenderShot;
        public Rect DshRect;
        public Rect BlenderRect;
        public Rect HudRect;
        public Rect ComposerRect;
        public int SplitX;
        public IntPtr DshHwnd;
        public IntPtr BlenderHwnd;
        public int BlenderPid;
        public bool TestMode;
    }

    internal sealed class OverlayWindow : Window
    {
        private readonly Options _opt;
        private readonly Scene _scene;
        private readonly Canvas _root = new Canvas();
        private readonly Stopwatch _clock = new Stopwatch();

        private Image _dshBg;
        private Image _dshSide;
        private Image _dshChat;
        private Image _blender;
        private readonly List<Shard> _shards = new List<Shard>();
        private Border _hud;
        private Border _composer;
        private Rectangle _flash;
        private bool _finished;
        private SoundPlayer _click;
        private bool _clicked1;
        private bool _clicked2;
        private bool _dshMinimized;
        private bool _focusStarted;
        private bool _readyWritten;
        private Window _black;
        private bool _blackShown;
        private bool _shellActivation;
        private double _scale = 1;

        private sealed class Shard
        {
            public Image Image;
            public Rect Target;
            public double Dx;
            public double Dy;
            public double Start;
        }

        public OverlayWindow(Options opt, Scene scene)
        {
            _opt = opt;
            _scene = scene;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;

            _scale = opt.ScaleOverride > 0 ? opt.ScaleOverride : DetectScale();
            int vx = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
            int vy = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
            int vw = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
            int vh = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);
            Left = vx / _scale;
            Top = vy / _scale;
            Width = vw / _scale;
            Height = vh / _scale;

            if (opt.Sound)
            {
                try
                {
                    _click = new SoundPlayer(EnsureClickWav());
                    _click.Load();
                }
                catch { }
            }

            _root.Width = Width;
            _root.Height = Height;
            _root.Background = new SolidColorBrush(Color.FromRgb(20, 21, 26));
            Content = _root;

            _black = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Black,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                ResizeMode = ResizeMode.NoResize,
                Left = Left,
                Top = Top,
                Width = Width,
                Height = Height,
                Opacity = 0,
            };

            Build();
        }

        private static double DetectScale()
        {
            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    return g.DpiX / 96.0;
            }
            catch { return 1.0; }
        }

        private Rect Dip(Rect screen)
        {
            double ox = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN) / _scale;
            double oy = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN) / _scale;
            return new Rect(screen.X / _scale - ox, screen.Y / _scale - oy,
                screen.Width / _scale, screen.Height / _scale);
        }

        private static BitmapImage Load(string path)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }

        private static CroppedBitmap Crop(BitmapSource source, int x, int y, int w, int h)
        {
            int width = source.PixelWidth;
            int height = source.PixelHeight;
            x = Math.Max(0, Math.Min(x, width - 1));
            y = Math.Max(0, Math.Min(y, height - 1));
            w = Math.Max(1, Math.Min(w, width - x));
            h = Math.Max(1, Math.Min(h, height - y));
            return new CroppedBitmap(source, new Int32Rect(x, y, w, h));
        }

        private void Build()
        {
            Rect dsh = Dip(_scene.DshRect);
            Rect blender = Dip(_scene.BlenderRect);
            Rect hud = Dip(_scene.HudRect);
            Rect composer = Dip(_scene.ComposerRect);

            // DSH background plate
            _dshBg = new Image { Source = _scene.DshShot, Stretch = Stretch.Fill };
            SetRect(_dshBg, dsh);
            _root.Children.Add(_dshBg);

            int split = Math.Max(1, Math.Min(_scene.SplitX, _scene.DshShot.PixelWidth - 1));
            var sideCrop = Crop(_scene.DshShot, 0, 0, split, _scene.DshShot.PixelHeight);
            var chatCrop = Crop(_scene.DshShot, split, 0, _scene.DshShot.PixelWidth - split, _scene.DshShot.PixelHeight);

            _dshSide = new Image { Source = sideCrop, Stretch = Stretch.Fill };
            SetRect(_dshSide, dsh);
            _root.Children.Add(_dshSide);

            _dshChat = new Image { Source = chatCrop, Stretch = Stretch.Fill };
            SetRect(_dshChat, new Rect(dsh.X + dsh.Width * split / _scene.DshShot.PixelWidth,
                dsh.Y, dsh.Width * (1 - (double)split / _scene.DshShot.PixelWidth), dsh.Height));
            _root.Children.Add(_dshChat);

            // Blender full frame (base)
            _blender = new Image { Source = _scene.BlenderShot, Stretch = Stretch.Fill, Opacity = 0 };
            SetRect(_blender, blender);
            _root.Children.Add(_blender);

            BuildShards(blender);

            _hud = BuildHudPlaceholder(hud);
            _root.Children.Add(_hud);

            _composer = BuildComposerPlaceholder(composer);
            _root.Children.Add(_composer);

            _flash = new Rectangle { Fill = Brushes.White, Opacity = 0, IsHitTestVisible = false };
            SetRect(_flash, new Rect(0, 0, Width, Height));
            _root.Children.Add(_flash);
        }

        private void BuildShards(Rect blender)
        {
            int w = _scene.BlenderShot.PixelWidth;
            int h = _scene.BlenderShot.PixelHeight;
            double topH = Math.Max(26, h * 0.036);
            double statusH = Math.Max(28, h * 0.040);
            double propsW = w * 0.20;
            double timelineH = Math.Max(110, h * 0.155);
            double leftW = w * 0.12;

            AddShard(blender, 0, 0, w, (int)topH, -60, 0, 0.18);                                   // top bar
            AddShard(blender, 0, h - (int)statusH, w, (int)statusH, 0, 50, 0.20);                   // status
            AddShard(blender, w - (int)propsW, (int)topH, (int)propsW, h - (int)topH - (int)statusH, 70, 0, 0.26); // props
            AddShard(blender, 0, (int)topH, (int)leftW, h - (int)topH - (int)statusH, -50, 20, 0.24); // left rail
            AddShard(blender, (int)leftW, (int)(h - statusH - timelineH), (int)(w - leftW - propsW), (int)timelineH, 0, 80, 0.30); // timeline
            AddShard(blender, (int)leftW, (int)topH, (int)(w - leftW - propsW), (int)(h - topH - statusH - timelineH), 0, 60, 0.22); // viewport
        }

        private void AddShard(Rect blender, int x, int y, int w, int h, double dx, double dy, double start)
        {
            var crop = Crop(_scene.BlenderShot, x, y, w, h);
            var image = new Image { Source = crop, Stretch = Stretch.Fill, Opacity = 0 };
            double sx = blender.Width / _scene.BlenderShot.PixelWidth;
            double sy = blender.Height / _scene.BlenderShot.PixelHeight;
            var target = new Rect(blender.X + x * sx, blender.Y + y * sy, w * sx, h * sy);
            SetRect(image, target);
            _root.Children.Add(image);
            _shards.Add(new Shard { Image = image, Target = target, Dx = dx, Dy = dy, Start = start });
        }

        private Border BuildHudPlaceholder(Rect hud)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(32, 255, 255, 255)),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            var gradient = new LinearGradientBrush();
            gradient.StartPoint = new Point(0, 0);
            gradient.EndPoint = new Point(0, 1);
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(246, 30, 31, 38), 0));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(240, 13, 14, 18), 1));
            border.Background = gradient;

            var panel = new StackPanel();
            panel.Margin = new Thickness(14, 14, 14, 12);
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            tabs.Children.Add(Pill("对话", true));
            tabs.Children.Add(Pill("轨迹", false));
            panel.Children.Add(tabs);

            var line = new Border
            {
                Height = 1,
                Margin = new Thickness(0, 14, 0, 12),
                Background = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
            };
            panel.Children.Add(line);

            panel.Children.Add(TextLine(0.92));
            panel.Children.Add(TextLine(0.78));
            panel.Children.Add(TextLine(0.55));
            panel.Children.Add(Box(70));
            panel.Children.Add(TextLine(0.44));

            border.Child = panel;
            SetRect(border, hud);
            border.RenderTransformOrigin = new Point(0.5, 0.5);
            border.RenderTransform = new ScaleTransform(0.94, 0.94);
            return border;
        }

        private static Border Pill(string text, bool active)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 2, 0),
                Background = active ? new SolidColorBrush(Color.FromArgb(26, 255, 255, 255)) : Brushes.Transparent,
            };
            border.Child = new TextBlock
            {
                Text = text,
                FontSize = 12,
                Foreground = new SolidColorBrush(active ? Color.FromRgb(236, 236, 241) : Color.FromRgb(154, 154, 166)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            };
            return border;
        }

        private static Border TextLine(double widthFactor)
        {
            return new Border
            {
                Height = 9,
                Margin = new Thickness(0, 6, 0, 0),
                CornerRadius = new CornerRadius(4),
                HorizontalAlignment = HorizontalAlignment.Left,
                Width = 260 * widthFactor,
                Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            };
        }

        private static Border Box(double height)
        {
            return new Border
            {
                Height = height,
                Margin = new Thickness(0, 12, 0, 0),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(10, 255, 255, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(22, 255, 255, 255)),
                BorderThickness = new Thickness(1),
            };
        }

        private Border BuildComposerPlaceholder(Rect composer)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(18),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)),
                Opacity = 0,
                IsHitTestVisible = false,
                Padding = new Thickness(16, 14, 14, 10),
            };
            var gradient = new LinearGradientBrush();
            gradient.StartPoint = new Point(0, 0);
            gradient.EndPoint = new Point(0, 1);
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(238, 30, 31, 38), 0));
            gradient.GradientStops.Add(new GradientStop(Color.FromArgb(232, 15, 16, 20), 1));
            border.Background = gradient;

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

            var placeholder = new TextBlock
            {
                Text = "描述你想让 Blender 做什么…",
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(134, 134, 148)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            grid.Children.Add(placeholder);

            var row = new DockPanel { LastChildFill = false };
            var pill = new Border
            {
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(11, 5, 11, 5),
                Background = new SolidColorBrush(Color.FromArgb(41, 125, 151, 255)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(82, 125, 151, 255)),
                BorderThickness = new Thickness(1),
            };
            pill.Child = new TextBlock
            {
                Text = "Blender 模式",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromRgb(223, 229, 255)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            };
            DockPanel.SetDock(pill, Dock.Left);
            row.Children.Add(pill);

            var send = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Color.FromRgb(125, 151, 255)),
                Child = new TextBlock
                {
                    Text = "↑",
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(11, 13, 22)),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            DockPanel.SetDock(send, Dock.Right);
            row.Children.Add(send);

            Grid.SetRow(row, 1);
            grid.Children.Add(row);
            border.Child = grid;
            SetRect(border, composer);
            return border;
        }

        private static void SetRect(FrameworkElement element, Rect rect)
        {
            Canvas.SetLeft(element, rect.X);
            Canvas.SetTop(element, rect.Y);
            element.Width = rect.Width;
            element.Height = rect.Height;
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (!string.IsNullOrEmpty(_opt.ShotDir))
            {
                RenderFrames();
                return;
            }
            _clock.Start();
            CompositionTarget.Rendering += Tick;
        }

        private void RenderFrames()
        {
            Directory.CreateDirectory(_opt.ShotDir);
            const int frames = 56;
            for (int i = 0; i < frames; i++)
            {
                double p = frames <= 1 ? 1 : (double)i / (frames - 1);
                Update(p);
                _root.UpdateLayout();
                var bitmap = new RenderTargetBitmap(
                    (int)Math.Ceiling(_root.Width), (int)Math.Ceiling(_root.Height),
                    96, 96, PixelFormats.Pbgra32);
                bitmap.Render(_root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var stream = File.Create(Path.Combine(_opt.ShotDir, "f" + i.ToString("000") + ".png")))
                    encoder.Save(stream);
            }
            Application.Current.Shutdown();
        }

        private static double Clamp(double value, double min, double max)
        {
            return Math.Max(min, Math.Min(max, value));
        }

        private static double EaseInOut(double t)
        {
            return t < 0.5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        }

        private static double EaseOut(double t)
        {
            return 1 - Math.Pow(1 - t, 3);
        }

        private static double BackOut(double t)
        {
            const double c = 1.70158;
            return 1 + (c + 1) * Math.Pow(t - 1, 3) + c * Math.Pow(t - 1, 2);
        }

        private static double Lerp(double a, double b, double t)
        {
            return a + (b - a) * t;
        }

        private void Tick(object sender, EventArgs e)
        {
            double p = Clamp(_clock.Elapsed.TotalMilliseconds / _opt.Duration, 0, 1);
            Update(p);

            if (p >= 1 && !_finished)
            {
                _finished = true;
                CompositionTarget.Rendering -= Tick;
                Finish();
            }
        }

        private void Update(double p)
        {
            Rect dsh = Dip(_scene.DshRect);
            Rect blender = Dip(_scene.BlenderRect);
            Rect hud = Dip(_scene.HudRect);
            Rect composer = Dip(_scene.ComposerRect);

            double press = Clamp(p / 0.18, 0, 1);
            double stageScale = 1 - 0.012 * EaseOut(press) * (1 - Clamp((p - 0.55) / 0.45, 0, 1));
            _root.RenderTransformOrigin = new Point(0.5, 0.5);
            _root.RenderTransform = new ScaleTransform(stageScale, stageScale);

            double bgT = EaseInOut(Clamp((p - 0.10) / 0.32, 0, 1));
            _root.Background = new SolidColorBrush(Color.FromRgb(
                (byte)Lerp(20, 47, bgT), (byte)Lerp(21, 47, bgT), (byte)Lerp(26, 47, bgT)));

            double dshFade = 1 - EaseInOut(Clamp((p - 0.72) / 0.22, 0, 1));
            _dshBg.Opacity = dshFade;

            double sideT = EaseInOut(Clamp((p - 0.12) / 0.34, 0, 1));
            var sideTarget = new Rect(hud.X, hud.Y, hud.Width, hud.Height * 0.09);
            SetRect(_dshSide, MixRect(dsh, sideTarget, sideT));
            _dshSide.Opacity = Clamp(1 - sideT * 1.45, 0, 1);

            double chatT = EaseInOut(Clamp((p - 0.16) / 0.36, 0, 1));
            SetRect(_dshChat, MixRect(ChatRect(dsh), hud, chatT));
            _dshChat.Opacity = Clamp(1 - chatT * 1.35, 0, 1);

            double blenderT = EaseOut(Clamp((p - 0.24) / 0.34, 0, 1));
            _blender.Opacity = blenderT;
            double zoom = Lerp(1.035, 1.0, BackOut(Clamp((p - 0.24) / 0.42, 0, 1)));
            _blender.RenderTransformOrigin = new Point(0.5, 0.5);
            _blender.RenderTransform = new ScaleTransform(zoom, zoom);

            foreach (var shard in _shards)
            {
                double t = Clamp((p - shard.Start) / 0.20, 0, 1);
                double ease = BackOut(t);
                double opacity = Clamp(t * 2.4, 0, 1) * (1 - Clamp((p - 0.72) / 0.16, 0, 1));
                shard.Image.Opacity = opacity;
                shard.Image.RenderTransformOrigin = new Point(0.5, 0.5);
                shard.Image.RenderTransform = new ScaleTransform(Lerp(0.965, 1, ease), Lerp(0.965, 1, ease));
                SetRect(shard.Image, new Rect(
                    shard.Target.X + shard.Dx * (1 - ease) * _scale,
                    shard.Target.Y + shard.Dy * (1 - ease) * _scale,
                    shard.Target.Width,
                    shard.Target.Height));
            }

            double hudT = Clamp((p - 0.50) / 0.26, 0, 1);
            double hudHandoff = _scene.TestMode ? 0 : Clamp((p - 0.93) / 0.07, 0, 1);
            _hud.Opacity = EaseOut(hudT) * (1 - hudHandoff);
            double hudScale = Lerp(0.94, 1, BackOut(hudT));
            _hud.RenderTransform = new ScaleTransform(hudScale, hudScale);
            SetRect(_hud, hud);

            double compT = Clamp((p - 0.62) / 0.22, 0, 1);
            _composer.Opacity = EaseOut(compT) * (1 - hudHandoff);
            _composer.RenderTransform = new TranslateTransform(0, 14 * (1 - BackOut(compT)));
            SetRect(_composer, composer);

            if (!_scene.TestMode && !_blackShown && p > 0.96)
            {
                _blackShown = true;
                _black.Show();
                _black.BeginAnimation(OpacityProperty,
                    new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(90)));
            }

            if (!_scene.TestMode)
            {
                if (!_dshMinimized && p > 0.45)
                {
                    _dshMinimized = true;
                    try { if (_scene.DshHwnd != IntPtr.Zero) Win32.ShowWindow(_scene.DshHwnd, Win32.SW_MINIMIZE); } catch { }
                }
                if (!_shellActivation && p > 0.84)
                {
                    _shellActivation = true;
                    Program.ActivateViaPowerShell(_scene.BlenderPid);
                }
                if (!_focusStarted && p > 0.60)
                {
                    _focusStarted = true;
                    IntPtr blenderHwnd = _scene.BlenderHwnd;
                    Task.Run(delegate
                    {
                        try
                        {
                            if (blenderHwnd != IntPtr.Zero)
                            {
                                Win32.ShowWindow(blenderHwnd, Win32.SW_MINIMIZE);
                                System.Threading.Thread.Sleep(220);
                                Win32.ShowWindow(blenderHwnd, Win32.SW_RESTORE);
                                System.Threading.Thread.Sleep(220);
                                ForceForeground(blenderHwnd);
                            }
                        }
                        catch { }
                    });
                }
                if (!_readyWritten && p > 0.94)
                {
                    _readyWritten = true;
                    try
                    {
                        if (!string.IsNullOrEmpty(_opt.ReadyFile))
                            File.WriteAllText(_opt.ReadyFile, "1");
                    }
                    catch { }
                }
            }

            if (_click != null)
            {
                if (!_clicked1 && p > 0.34) { _clicked1 = true; try { _click.Play(); } catch { } }
                if (!_clicked2 && p > 0.74) { _clicked2 = true; try { _click.Play(); } catch { } }
            }

            double flashIn = Clamp((p - 0.72) / 0.06, 0, 1);
            double flashOut = Clamp((p - 0.79) / 0.08, 0, 1);
            _flash.Opacity = flashIn > 0 && flashOut < 1 ? 0.05 * (1 - flashOut) : 0;
        }

        private static Rect ChatRect(Rect dsh)
        {
            return dsh;
        }

        private static Rect MixRect(Rect a, Rect b, double t)
        {
            return new Rect(
                Lerp(a.X, b.X, t), Lerp(a.Y, b.Y, t),
                Lerp(a.Width, b.Width, t), Lerp(a.Height, b.Height, t));
        }

        private static void ForceForeground(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            try
            {
                Win32.ShowWindow(hwnd, Win32.SW_RESTORE);
                IntPtr foreground = Win32.GetForegroundWindow();
                uint foregroundThread = 0;
                if (foreground != IntPtr.Zero)
                    Win32.GetWindowThreadProcessId(foreground, out foregroundThread);
                uint currentThread = Win32.GetCurrentThreadId();
                bool attached = foregroundThread != 0 && foregroundThread != currentThread
                    && Win32.AttachThreadInput(currentThread, foregroundThread, true);
                Win32.keybd_event(0x12, 0, 0, UIntPtr.Zero);
                Win32.keybd_event(0x12, 0, 2, UIntPtr.Zero);
                Win32.BringWindowToTop(hwnd);
                Win32.SwitchToThisWindow(hwnd, true);
                Win32.SetForegroundWindow(hwnd);
                if (attached)
                    Win32.AttachThreadInput(currentThread, foregroundThread, false);
            }
            catch { }
        }

        private static string EnsureClickWav()
        {
            string path = Path.Combine(Path.GetTempPath(), "blender-mode-transition-click.wav");
            if (File.Exists(path)) return path;
            const int rate = 44100;
            const double seconds = 0.13;
            int samples = (int)(rate * seconds);
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new[] { 'R', 'I', 'F', 'F' });
                writer.Write(36 + samples * 2);
                writer.Write(new[] { 'W', 'A', 'V', 'E' });
                writer.Write(new[] { 'f', 'm', 't', ' ' });
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)1);
                writer.Write(rate);
                writer.Write(rate * 2);
                writer.Write((short)2);
                writer.Write((short)16);
                writer.Write(new[] { 'd', 'a', 't', 'a' });
                writer.Write(samples * 2);
                for (int i = 0; i < samples; i++)
                {
                    double t = (double)i / rate;
                    double envelope = Math.Exp(-t * 28.0);
                    double frequency = 720 - 260 * (t / seconds);
                    double value = Math.Sin(2 * Math.PI * frequency * t) * envelope * 0.22;
                    writer.Write((short)(value * short.MaxValue));
                }
            }
            return path;
        }

        private void Finish()
        {
            if (_opt.NoClose)
            {
                return;
            }
            if (_scene.TestMode)
            {
                var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160));
                fade.Completed += delegate
                {
                    Close();
                    Application.Current.Shutdown();
                };
                BeginAnimation(Window.OpacityProperty, fade);
                return;
            }

            // The black cover is already opaque (shown at p>0.96). Close the
            // transition underneath it, move focus to Blender, then reveal.
            Close();
            Program.ActivateViaShell(_scene.BlenderPid);
            try
            {
                if (!string.IsNullOrEmpty(_opt.ReadyFile))
                    File.WriteAllText(_opt.ReadyFile, "1");
            }
            catch { }

            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220))
            {
                BeginTime = TimeSpan.FromMilliseconds(60),
            };
            fadeOut.Completed += delegate
            {
                try { _black.Close(); } catch { }
                Program.ActivateViaShell(_scene.BlenderPid);
                var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                wait.Tick += delegate
                {
                    wait.Stop();
                    Application.Current.Shutdown();
                };
                wait.Start();
            };
            _black.BeginAnimation(OpacityProperty, fadeOut);
        }
    }

    internal sealed class CoverWindow : Window
    {
        public CoverWindow(BitmapSource shot, Rect screenRect)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;

            double scale = 1;
            try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96.0; } catch { }
            int vx = Win32.GetSystemMetrics(Win32.SM_XVIRTUALSCREEN);
            int vy = Win32.GetSystemMetrics(Win32.SM_YVIRTUALSCREEN);
            int vw = Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN);
            int vh = Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN);
            Left = vx / scale;
            Top = vy / scale;
            Width = vw / scale;
            Height = vh / scale;

            var root = new Canvas { Background = new SolidColorBrush(Color.FromRgb(20, 21, 26)) };
            var image = new Image { Source = shot, Stretch = Stretch.Fill };
            Canvas.SetLeft(image, screenRect.X / scale - vx / scale);
            Canvas.SetTop(image, screenRect.Y / scale - vy / scale);
            image.Width = screenRect.Width / scale;
            image.Height = screenRect.Height / scale;
            root.Children.Add(image);

            var hint = new TextBlock
            {
                Text = "正在进入 Blender 模式…",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(160, 236, 236, 241)),
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI"),
            };
            hint.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(hint, (Width - hint.DesiredSize.Width) / 2);
            Canvas.SetTop(hint, Height - 58);
            var pulse = new DoubleAnimation(0.35, 0.85, TimeSpan.FromMilliseconds(700))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
            };
            hint.BeginAnimation(OpacityProperty, pulse);
            root.Children.Add(hint);

            Content = root;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Win32.SetProcessDPIAware();
            var opt = Options.Parse(args);

            if (opt.TestDsh.Length > 0 && opt.TestBlender.Length > 0)
            {
                RunScene(opt, BuildTestScene(opt));
                return;
            }

            IntPtr dsh = FindLargest("DeepSeek Harness", null);
            if (dsh == IntPtr.Zero)
            {
                WriteError("DSH window not found");
                return;
            }
            if (Win32.IsIconic(dsh))
            {
                Win32.ShowWindow(dsh, Win32.SW_RESTORE);
                System.Threading.Thread.Sleep(180);
                dsh = FindLargest("DeepSeek Harness", null);
            }

            var dshShot = Capture(dsh);
            if (dshShot == null)
            {
                WriteError("DSH capture failed");
                return;
            }
            Rect dshRect = GetRect(dsh);
            int split = DetectSidebarSplit(dshShot);

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += delegate
            {
                var cover = new CoverWindow(dshShot, dshRect);
                cover.Show();
                cover.Activate();

                System.Threading.Tasks.Task.Run(delegate
                {
                    Scene scene = null;
                    try { scene = PrepareLiveScene(opt, dsh, dshShot, dshRect, split); }
                    catch (Exception ex) { WriteError(ex.ToString()); }

                    app.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (scene == null)
                        {
                            cover.Close();
                            app.Shutdown();
                            return;
                        }
                        var window = new OverlayWindow(opt, scene);
                        window.Show();
                        window.Activate();
                        cover.Close();
                    }));
                });
            };
            app.Run();
        }

        private static void RunScene(Options opt, Scene scene)
        {
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.Startup += delegate
            {
                var window = new OverlayWindow(opt, scene);
                window.Show();
            };
            app.Run();
        }

        private static void WriteError(string message)
        {
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "blender-mode-transition.error"),
                    DateTime.Now + " " + message);
            }
            catch { }
        }

        private static Scene BuildTestScene(Options opt)
        {
            var dsh = LoadBitmap(opt.TestDsh);
            var blender = LoadBitmap(opt.TestBlender);
            return new Scene
            {
                TestMode = true,
                DshShot = dsh,
                BlenderShot = blender,
                DshRect = new Rect(0, 0,
                    Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN),
                    Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN)),
                BlenderRect = new Rect(0, 0,
                    Win32.GetSystemMetrics(Win32.SM_CXVIRTUALSCREEN),
                    Win32.GetSystemMetrics(Win32.SM_CYVIRTUALSCREEN)),
                HudRect = new Rect(40, 90, 360, 650),
                ComposerRect = new Rect(420, 780, 900, 100),
                SplitX = DetectSidebarSplit(dsh),
            };
        }

        private static int BlenderPidOf(IntPtr hwnd)
        {
            try
            {
                uint pid;
                Win32.GetWindowThreadProcessId(hwnd, out pid);
                return (int)pid;
            }
            catch { return 0; }
        }

        internal static void ActivateViaPowerShell(int pid)
        {
            if (pid <= 0) return;
            try
            {
                var info = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -WindowStyle Hidden -Command \"(New-Object -ComObject WScript.Shell).AppActivate(" + pid + ")\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                Process.Start(info);
            }
            catch { }
        }

        internal static void ActivateViaShell(int pid)
        {
            if (pid <= 0) return;
            try
            {
                Type type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) return;
                object shell = Activator.CreateInstance(type);
                type.InvokeMember("AppActivate", BindingFlags.InvokeMethod, null, shell,
                    new object[] { pid });
            }
            catch { }
        }

        private static Scene PrepareLiveScene(Options opt, IntPtr dshHwnd, BitmapSource dshShot,
            Rect dshRect, int split)
        {
            IntPtr blender = FindLargest(null, "GHOST_WindowClass");
            if (blender == IntPtr.Zero)
            {
                if (!opt.AutoStart) throw new Exception("Blender is not running (auto-start disabled)");
                Process.Start(new ProcessStartInfo(opt.BlenderExe) { UseShellExecute = true });
                var wait = Stopwatch.StartNew();
                while (blender == IntPtr.Zero && wait.Elapsed.TotalSeconds < 40)
                {
                    System.Threading.Thread.Sleep(400);
                    blender = FindLargest(null, "GHOST_WindowClass");
                }
                if (blender == IntPtr.Zero) throw new Exception("Blender window not found after launch");
                System.Threading.Thread.Sleep(2500);
            }
            if (Win32.IsIconic(blender)) Win32.ShowWindow(blender, Win32.SW_RESTORE);
            System.Threading.Thread.Sleep(400);

            var blenderShot = Capture(blender);
            if (blenderShot == null) throw new Exception("Blender capture failed");
            Rect blenderRect = GetRect(blender);

            int panelWidth = 400;
            int panelHeight = (int)Math.Max(320, blenderRect.Height - 300);
            var panel = new Rect(blenderRect.X + 24, blenderRect.Y + 70, panelWidth, panelHeight);
            int composerWidth = (int)Math.Max(520, blenderRect.Width - 80);
            var composer = new Rect(blenderRect.X + 40, blenderRect.Y + blenderRect.Height - 154,
                composerWidth, 120);

            LaunchHud(opt, blender);

            return new Scene
            {
                TestMode = false,
                DshShot = dshShot,
                BlenderShot = blenderShot,
                DshRect = dshRect,
                BlenderRect = blenderRect,
                HudRect = panel,
                ComposerRect = composer,
                SplitX = split,
                DshHwnd = dshHwnd,
                BlenderHwnd = blender,
                BlenderPid = BlenderPidOf(blender),
            };
        }

        private static Process LaunchHud(Options opt, IntPtr blender)
        {
            string args = "--process blender --hold --base " + opt.Base;
            if (!string.IsNullOrEmpty(opt.Session)) args += " --session " + opt.Session;
            args += " --ready-file \"" + opt.ReadyFile + "\"";
            var info = new ProcessStartInfo(opt.HudExe, args) { UseShellExecute = false };
            return Process.Start(info);
        }

        private static Rect GetRect(IntPtr hwnd)
        {
            Win32.RECT r;
            Win32.GetWindowRect(hwnd, out r);
            return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        }

        private static IntPtr FindLargest(string title, string cls)
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            Win32.EnumWindows((h, l) =>
            {
                if (!Win32.IsWindowVisible(h)) return true;
                var t = new StringBuilder(512);
                var cl = new StringBuilder(256);
                Win32.GetWindowText(h, t, 512);
                Win32.GetClassName(h, cl, 256);
                string tt = t.ToString();
                string cc = cl.ToString();
                bool titleOk = string.IsNullOrEmpty(title) || tt.IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0;
                bool classOk = string.IsNullOrEmpty(cls) || cc.IndexOf(cls, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!(titleOk && classOk)) return true;
                Win32.RECT r;
                if (!Win32.GetWindowRect(h, out r)) return true;
                long area = (long)(r.Right - r.Left) * (r.Bottom - r.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = h;
                }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        private static BitmapSource Capture(IntPtr hwnd)
        {
            Win32.RECT r;
            if (!Win32.GetWindowRect(hwnd, out r)) return null;
            int width = r.Right - r.Left;
            int height = r.Bottom - r.Top;
            if (width <= 0 || height <= 0) return null;
            using (var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr hdc = graphics.GetHdc();
                    Win32.PrintWindow(hwnd, hdc, Win32.PW_RENDERFULLCONTENT);
                    graphics.ReleaseHdc(hdc);
                }
                var info = Imaging.CreateBitmapSourceFromHBitmap(
                    bitmap.GetHbitmap(), IntPtr.Zero, Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                info.Freeze();
                return info;
            }
        }

        private static BitmapSource LoadBitmap(string path)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path, UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }

        private static int DetectSidebarSplit(BitmapSource source)
        {
            try
            {
                int w = source.PixelWidth;
                int h = source.PixelHeight;
                int stride = w * 4;
                var pixels = new byte[stride * h];
                source.CopyPixels(pixels, stride, 0);
                int start = Math.Max(80, w / 8);
                int end = Math.Min(w - 80, w / 2);
                int bestX = Math.Max(1, (int)(w * 0.19));
                double bestDelta = 0;
                for (int x = start; x < end; x++)
                {
                    double delta = 0;
                    int samples = 0;
                    for (int y = h / 8; y < h * 5 / 8; y += 12)
                    {
                        int i1 = (y * w + x) * 4;
                        int i2 = (y * w + Math.Min(w - 1, x + 2)) * 4;
                        delta += Math.Abs(pixels[i1] - pixels[i2])
                               + Math.Abs(pixels[i1 + 1] - pixels[i2 + 1])
                               + Math.Abs(pixels[i1 + 2] - pixels[i2 + 2]);
                        samples++;
                    }
                    delta = samples > 0 ? delta / samples : 0;
                    if (delta > bestDelta)
                    {
                        bestDelta = delta;
                        bestX = x;
                    }
                }
                return bestDelta > 4 ? bestX : Math.Max(1, (int)(w * 0.19));
            }
            catch
            {
                return Math.Max(1, (int)(source.PixelWidth * 0.19));
            }
        }

        private static void StartFrameSaver(Window window, Options opt)
        {
            Directory.CreateDirectory(opt.ShotDir);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(42) };
            int frame = 0;
            timer.Tick += delegate
            {
                try
                {
                    Win32.RECT rect;
                    Win32.GetWindowRect(new WindowInteropHelper(window).Handle, out rect);
                    int width = Math.Max(1, rect.Right - rect.Left);
                    int height = Math.Max(1, rect.Bottom - rect.Top);
                    using (var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (var graphics = Graphics.FromImage(bitmap))
                            graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(width, height));
                        bitmap.Save(Path.Combine(opt.ShotDir, "f" + frame.ToString("000") + ".png"),
                            System.Drawing.Imaging.ImageFormat.Png);
                    }
                    frame++;
                }
                catch { }
            };
            timer.Start();
        }
    }
}
