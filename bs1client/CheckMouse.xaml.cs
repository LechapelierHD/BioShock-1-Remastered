using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Bs1.AP.Client;

public partial class CheckMouse : UserControl
{
    const int CrumbCap = 8;

    readonly DispatcherTimer _clock;
    readonly Canvas _sprite = new() { Width = 48, Height = 30, IsHitTestVisible = false };
    readonly ScaleTransform _face = new(1, 1);
    readonly List<Ellipse> _crumbs = [];
    readonly List<Ellipse> _holes = [];
    int _taken;
    int _waiting;
    string _spot = "";
    bool _built;
    bool _chase;
    double _x = 36;
    double _y;
    double _tx = 120;
    double _ty;
    double _phase;

    public CheckMouse()
    {
        InitializeComponent();
        Lang.Skip(Caption);
        _sprite.RenderTransformOrigin = new Point(0.5, 0.5);
        _sprite.RenderTransform = _face;
        BuildSprite();
        _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _clock.Tick += (_, _) => Step();
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => _clock.Stop();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Start();
            else
                _clock.Stop();
        };
        Lang.Changed += Paint;
    }

    public void Note(int count, string? spot)
    {
        if (count < 1)
            return;
        _taken += count;
        if (!string.IsNullOrWhiteSpace(spot))
            _spot = spot.Length > 48 ? spot[..48] : spot;
        var room = CrumbCap - _crumbs.Count;
        var add = count < room ? count : room;
        var placed = 0;
        for (var i = 0; i < add; i++)
        {
            if (!DropCrumb())
                break;
            placed++;
        }
        _waiting += count - placed;
        Paint();
        if (IsVisible)
            _clock.Start();
    }

    void Start()
    {
        if (Yard.ActualWidth > 40)
            EnsureScene();
        Paint();
        _clock.Start();
    }

    void EnsureScene()
    {
        if (_built)
            return;
        var w = Yard.ActualWidth;
        var h = Yard.ActualHeight;
        if (w < 40 || h < 40)
            return;
        var floor = new Rectangle
        {
            Width = w,
            Height = 22,
            Fill = new SolidColorBrush(Color.FromRgb(0x0A, 0x2F, 0x3A)),
        };
        Canvas.SetLeft(floor, 0);
        Canvas.SetTop(floor, h - 22);
        Yard.Children.Add(floor);
        for (var i = 0; i < 5; i++)
        {
            var hole = new Ellipse
            {
                Width = 26,
                Height = 16,
                Fill = new SolidColorBrush(Color.FromRgb(0x04, 0x10, 0x16)),
            };
            Canvas.SetLeft(hole, 24 + i * ((w - 48) / 5));
            Canvas.SetTop(hole, 18);
            _holes.Add(hole);
            Yard.Children.Add(hole);
        }
        Yard.Children.Add(_sprite);
        _y = h - 40;
        _ty = _y;
        _tx = w * 0.55;
        _built = true;
        while (_waiting > 0 && _crumbs.Count < CrumbCap && DropCrumb())
            _waiting--;
    }

    void BuildSprite()
    {
        var tail = new Path
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x8D, 0x7B, 0x72)),
            StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Data = Geometry.Parse("M 6,18 C 0,10 2,6 8,8"),
        };
        var body = new Ellipse
        {
            Width = 24,
            Height = 14,
            Fill = new SolidColorBrush(Color.FromRgb(0xD7, 0xC6, 0xB4)),
        };
        Canvas.SetLeft(body, 10);
        Canvas.SetTop(body, 12);
        var head = new Ellipse
        {
            Width = 16,
            Height = 13,
            Fill = new SolidColorBrush(Color.FromRgb(0xE4, 0xD5, 0xC4)),
        };
        Canvas.SetLeft(head, 26);
        Canvas.SetTop(head, 10);
        var ear = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = new SolidColorBrush(Color.FromRgb(0xC9, 0x8E, 0x96)),
        };
        Canvas.SetLeft(ear, 28);
        Canvas.SetTop(ear, 4);
        var eye = new Ellipse
        {
            Width = 3,
            Height = 3,
            Fill = Brushes.Black,
        };
        Canvas.SetLeft(eye, 35);
        Canvas.SetTop(eye, 14);
        var nose = new Ellipse
        {
            Width = 3,
            Height = 3,
            Fill = new SolidColorBrush(Color.FromRgb(0xE0, 0x7A, 0x86)),
        };
        Canvas.SetLeft(nose, 40);
        Canvas.SetTop(nose, 17);
        _sprite.Children.Add(tail);
        _sprite.Children.Add(body);
        _sprite.Children.Add(ear);
        _sprite.Children.Add(head);
        _sprite.Children.Add(eye);
        _sprite.Children.Add(nose);
    }

    bool DropCrumb()
    {
        var w = Yard.ActualWidth;
        var h = Yard.ActualHeight;
        if (w < 40 || h < 40)
            return false;
        var crumb = new Ellipse
        {
            Width = 10,
            Height = 8,
            Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xC2, 0x6A)),
        };
        var x = 20 + Random.Shared.NextDouble() * (w - 50);
        Canvas.SetLeft(crumb, x);
        Canvas.SetTop(crumb, h - 36);
        _crumbs.Add(crumb);
        Yard.Children.Add(crumb);
        return true;
    }

    void Step()
    {
        if (!IsVisible)
            return;
        EnsureScene();
        if (!_built)
            return;
        var w = Yard.ActualWidth;
        var h = Yard.ActualHeight;
        _phase += _chase ? 0.28 : 0.12;
        if (_crumbs.Count > 0)
        {
            _tx = Canvas.GetLeft(_crumbs[0]) + 5;
            _ty = Canvas.GetTop(_crumbs[0]) + 2;
            _chase = true;
        }
        else if (Math.Abs(_x - _tx) < 4 && Math.Abs(_y - _ty) < 4)
        {
            _chase = false;
            _tx = 28 + Random.Shared.NextDouble() * Math.Max(20, w - 70);
            _ty = h - 40;
        }

        var dx = _tx - _x;
        var dy = _ty - _y;
        var dist = Math.Sqrt(dx * dx + dy * dy);
        if (dist > 1.2)
        {
            var step = _chase ? 3.4 : 1.2;
            if (step > dist)
                step = dist;
            _x += dx / dist * step;
            _y += dy / dist * step;
            if (Math.Abs(dx) > 1.5)
                _face.ScaleX = dx < 0 ? -1 : 1;
        }
        else if (_chase && _crumbs.Count > 0)
        {
            var eaten = _crumbs[0];
            _crumbs.RemoveAt(0);
            Yard.Children.Remove(eaten);
            while (_waiting > 0 && _crumbs.Count < CrumbCap)
            {
                _waiting--;
                DropCrumb();
            }
            _chase = _crumbs.Count > 0;
        }

        var bob = Math.Sin(_phase) * (_chase ? 1.6 : 0.7);
        Canvas.SetLeft(_sprite, _x - 24);
        Canvas.SetTop(_sprite, _y - 16 + bob);
    }

    void Paint()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Paint);
            return;
        }
        var line = _taken == 1
            ? Phrase.Of("Souris · {0} check", _taken).Show()
            : Phrase.Of("Souris · {0} checks", _taken).Show();
        Caption.Text = _spot.Length == 0 ? line : line + " · " + _spot;
    }
}
