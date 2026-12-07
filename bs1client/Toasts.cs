using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Bs1.AP.Client;

static class Toasts
{
    const int GwlExstyle = -20;
    const int WsExTransparent = 0x20;
    const int WsExToolWindow = 0x80;
    const int WsExLayered = 0x80000;
    const int WsExNoActivate = 0x08000000;
    const uint SwpNoMove = 0x0002;
    const uint SwpNoSize = 0x0001;
    const uint SwpNoActivate = 0x0010;
    const uint SwpShowWindow = 0x0040;
    const int GwOwner = 4;

    static readonly IntPtr Topmost = new(-1);
    static readonly EnumProc Enum = OnEnum;
    static readonly List<Note> Notes = [];

    static Window? _window;
    static StackPanel? _stack;
    static DispatcherTimer? _timer;
    static int _pid;
    static IntPtr _best;
    static int _bestArea;
    static bool _closed;

    sealed class Note
    {
        public bool Check;
        public Phrase Title;
        public string Body = "";
        public DateTime Until;
    }

    public static void Push(bool check, Phrase title, string body)
    {
        if (_closed)
            return;
        Open();
        Notes.Add(new Note
        {
            Check = check,
            Title = title,
            Body = body,
            Until = DateTime.UtcNow.AddSeconds(8),
        });
        while (Notes.Count > 6)
            Notes.RemoveAt(0);
        Draw();
        Place();
    }

    /* Important message, large and in the middle of the game screen (level keys). */
    static Window? _center;
    static DispatcherTimer? _centerTimer;

    public static void Center(string body)
    {
        if (_closed)
            return;
        _center?.Close();
        _centerTimer?.Stop();
        _center = CenterWindow(body);
        _centerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _centerTimer.Tick += (_, _) =>
        {
            _centerTimer?.Stop();
            _center?.Close();
            _center = null;
        };
        _centerTimer.Start();
    }

    /* Stays on screen until called again with null (player left the exit, or got the key). */
    static Window? _zone;

    public static void Zone(string? body)
    {
        _zone?.Close();
        _zone = null;
        if (!_closed && body != null)
            _zone = CenterWindow(body);
    }

    static Window CenterWindow(string body)
    {
        var window = new Window
        {
            Width = 620,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Content = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x06, 0x18, 0x20)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xC1, 0x6C)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(24, 18, 24, 18),
                Child = new TextBlock
                {
                    Text = body,
                    Foreground = Brushes.White,
                    FontSize = 24,
                    FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                },
            },
        };
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            var style = GetWindowLongPtr(handle, GwlExstyle);
            SetWindowLongPtr(handle, GwlExstyle, style | WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate);
        };
        window.Show();
        window.UpdateLayout();
        var game = GameWindow();
        if (game != 0 && GetWindowRect(game, out var rect) && rect.Right - rect.Left > 200)
        {
            var dpi = GetDpiForWindow(game);
            var scale = dpi > 0 ? dpi / 96.0 : 1.0;
            window.Left = (rect.Left + rect.Right) / 2.0 / scale - window.ActualWidth / 2;
            window.Top = (rect.Top + rect.Bottom) / 2.0 / scale - window.ActualHeight / 2;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            window.Left = area.Left + (area.Width - window.ActualWidth) / 2;
            window.Top = area.Top + (area.Height - window.ActualHeight) / 2;
        }
        return window;
    }

    public static void Close()
    {
        _closed = true;
        _centerTimer?.Stop();
        _center?.Close();
        _center = null;
        _zone?.Close();
        _zone = null;
        _timer?.Stop();
        if (_window != null)
        {
            _window.Close();
            _window = null;
        }
        Notes.Clear();
    }

    static void Open()
    {
        if (_window != null)
            return;
        _stack = new StackPanel { Width = 340 };
        _window = new Window
        {
            Width = 340,
            SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Content = _stack,
        };
        _window.SourceInitialized += (_, _) => MakeClickThrough();
        _window.Show();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    static void MakeClickThrough()
    {
        if (_window == null)
            return;
        var hwnd = new WindowInteropHelper(_window).Handle;
        var ex = GetWindowLongPtr(hwnd, GwlExstyle);
        SetWindowLongPtr(hwnd, GwlExstyle, ex | WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate);
    }

    static void Tick()
    {
        if (_window == null)
            return;
        var now = DateTime.UtcNow;
        if (Notes.RemoveAll(note => note.Until <= now) > 0)
            Draw();
        if (Notes.Count == 0)
        {
            _window.Hide();
            return;
        }
        Place();
    }

    static void Draw()
    {
        if (_stack == null || _window == null)
            return;
        _stack.Children.Clear();
        foreach (var note in Notes)
            _stack.Children.Add(Card(note));
        _stack.Measure(new Size(340, 800));
        _window.SizeToContent = SizeToContent.Manual;
        _window.Width = 340;
        _window.Height = Math.Max(48, _stack.DesiredSize.Height);
    }

    static Border Card(Note note)
    {
        var accent = new SolidColorBrush(note.Check ? Color.FromRgb(0x4A, 0xDE, 0x80) : Color.FromRgb(0xF5, 0xC1, 0x6C));
        accent.Freeze();
        var title = new TextBlock
        {
            Text = note.Title.Show(),
            Foreground = accent,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
        };
        var body = new TextBlock
        {
            Text = note.Body,
            Foreground = Brushes.White,
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };
        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0) };
        text.Children.Add(title);
        if (note.Body.Length > 0)
            text.Children.Add(body);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var bar = new System.Windows.Shapes.Rectangle { Fill = accent };
        Grid.SetColumn(text, 1);
        grid.Children.Add(bar);
        grid.Children.Add(text);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE8, 0x06, 0x18, 0x20)),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = grid,
        };
    }

    static void Place()
    {
        if (_window == null)
            return;
        _window.Show();
        var width = _window.ActualWidth > 1 ? _window.ActualWidth : _window.Width;
        var height = _window.ActualHeight > 1 ? _window.ActualHeight : 80;
        var game = GameWindow();
        if (game != 0 && GetWindowRect(game, out var rect) && rect.Right - rect.Left > 200)
        {
            _window.Left = rect.Right - width - 24;
            _window.Top = rect.Top + 24;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            _window.Left = area.Right - width - 24;
            _window.Top = area.Top + 24;
        }
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd != 0)
            SetWindowPos(hwnd, Topmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
    }

    static IntPtr GameWindow()
    {
        _best = 0;
        _bestArea = 0;
        var procs = Process.GetProcessesByName("BioshockHD");
        try
        {
            foreach (var proc in procs)
            {
                _pid = proc.Id;
                EnumWindows(Enum, 0);
            }
        }
        finally
        {
            foreach (var proc in procs)
                proc.Dispose();
        }
        return _best;
    }

    static bool OnEnum(IntPtr hwnd, IntPtr param)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != _pid || !IsWindowVisible(hwnd) || GetWindow(hwnd, GwOwner) != 0)
            return true;
        if (!GetWindowRect(hwnd, out var rect))
            return true;
        var area = (rect.Right - rect.Left) * (rect.Bottom - rect.Top);
        if (area > _bestArea)
        {
            _bestArea = area;
            _best = hwnd;
        }
        return true;
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc proc, IntPtr param);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(IntPtr hwnd, ref Point point);

    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    static extern nint GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    static extern nint SetWindowLongPtr(IntPtr hwnd, int index, nint value);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
