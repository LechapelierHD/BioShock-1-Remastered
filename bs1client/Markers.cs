using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Bs1.AP.Client;

/* Holos monde façon RE8 ([AP] Xm au-dessus de l'item) — pas de radar. */
static class Markers
{
    const int GwlExstyle = -20;
    const int WsExTransparent = 0x20;
    const int WsExToolWindow = 0x80;
    const int WsExLayered = 0x80000;
    const int WsExNoActivate = 0x08000000;
    const uint SwpNoActivate = 0x0010;
    const uint SwpShowWindow = 0x0040;
    const int GwOwner = 4;

    static int HoloMax = 16;
    static float HoloRange = 2000f;   /* unites ; le mod n'envoie rien au-dela de ~2000 */
    static double _maxAngle = 90;      /* demi-angle de vue (degres) */
    static bool _edgeHints = true;
    const float HoloLift = 35f;
    const float UnitsPerMeter = 50f;
    const float EyeHeight = 64f;
    const float AnchorStick = 80f;
    /* Hor+ : FOV 90° @ 16:9 → vFOV fixe, hFOV suit l'aspect (ultrawide). */
    static float _fovH = 90f;   /* FOV horizontal du jeu a 16:9 (reglable : sert a caler les marqueurs sur leur check) */
    const float RefAspect = 16f / 9f;
    const double ApIconSize = 22.0; /* icon AP brillant */

    static readonly IntPtr Topmost = new(-1);
    static readonly EnumProc Enum = OnEnum;
    static readonly object Gate = new();
    static readonly ImageSource ApIcon = LoadApIcon();

    static Window? _window;
    static Canvas? _canvas;
    static long _marksAt;
    static DispatcherTimer? _placeTimer;
    static DispatcherTimer? _paintTimer;
    static int _pid;
    static IntPtr _best;
    static int _bestArea;
    static bool _closed;
    static bool _enabled = true;
    static bool _linked;
    static bool _gameHolo;
    static Catalog? _catalog;
    static Session? _session;
    static HashSet<long>? _done;
    static HashSet<long>? _open;
    static List<PipeMark> _marks = [];
    static readonly Dictionary<string, (float X, float Y, float Z)> _anchors = new(StringComparer.Ordinal);
    static string _anchorMap = "";
    static float _camX, _camY, _camZ, _camYaw, _camPitch;
    static bool _poseReady;
    static int _poseBusy;
    static bool _placed;

    sealed record Row(long Id, string Text, string Who, string Kind, double Dist, double Rise, double Forward, double Right, double WorldDz = 0, bool Ap = false, bool Hint = false);

    static ImageSource LoadApIcon()
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri("pack://application:,,,/assets/holo_ap.png");
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            try
            {
                var path = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "holo_ap.png");
                if (!System.IO.File.Exists(path))
                    path = System.IO.Path.Combine(AppContext.BaseDirectory, "holo_ap.png");
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch
            {
                return new BitmapImage(new Uri("pack://application:,,,/assets/mark.png"));
            }
        }
    }

    public static void Bind(Catalog catalog) => _catalog = catalog;

    public static void BindSession(Session session) => _session = session;

    public static void SetDone(IEnumerable<long> ids) => _done = new HashSet<long>(ids);

    public static void SetOpen(IEnumerable<long> ids) => _open = new HashSet<long>(ids);

    public static void SetEnabled(bool on)
    {
        _enabled = on;
        if (!on)
            Hide();
    }

    public static void SetLinked(bool on) => _linked = on;

    /* reglages joueur : distance (m, 10-40), nombre max, demi-angle de vue (degres), opacite (%), indices au bord */
    public static void Configure(int rangeMeters, int max, int halfAngle, int opacityPercent, bool edgeHints, int fov = 90)
    {
        _fovH = Math.Clamp(fov, 60, 120);
        HoloRange = Math.Clamp(rangeMeters, 10, 40) * UnitsPerMeter;
        HoloMax = Math.Clamp(max, 1, 16);
        _maxAngle = Math.Clamp(halfAngle, 15, 90);
        _edgeHints = edgeHints;
        var op = Math.Clamp(opacityPercent, 20, 100) / 100.0;
        var canvas = _canvas;
        if (canvas != null)
            canvas.Dispatcher.BeginInvoke(() => canvas.Opacity = op);
        _opacity = op;
    }

    static double _opacity = 1.0;

    /* Pose avec date et vitesse : a l'affichage on la prolonge de quelques ms (la lecture passe par le pipe),
       sinon les marqueurs trainent derriere leur check quand la camera tourne. */
    static long _poseT;
    static double _vX, _vY, _vZ, _vYaw, _vPitch;   /* par milliseconde */

    static double NowMs() => System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    static double AngleDelta(double a, double b)
    {
        var d = (a - b) % 360.0;
        if (d > 180) d -= 360;
        if (d < -180) d += 360;
        return d;
    }

    static void ApplyPose(PipeReply reply, bool fromPoll = false)
    {
        if (float.IsNaN(reply.PlayerX) || float.IsNaN(reply.PlayerY))
            return;
        var now = NowMs();
        lock (Gate)
        {
            /* la pose du poll est plus ancienne que celle de la lecture rapide : elle ne la remplace pas */
            if (fromPoll && _poseReady && now - _poseT < 200)
                return;
            var z = reply.PlayerZ + EyeHeight;
            var dt = now - _poseT;
            if (_poseReady && dt >= 4 && dt <= 250)
            {
                _vX = (reply.PlayerX - _camX) / dt;
                _vY = (reply.PlayerY - _camY) / dt;
                _vZ = (z - _camZ) / dt;
                _vYaw = AngleDelta(reply.PlayerYaw, _camYaw) / dt;
                _vPitch = AngleDelta(reply.PlayerPitch, _camPitch) / dt;
            }
            else if (dt > 250 || !_poseReady)
                _vX = _vY = _vZ = _vYaw = _vPitch = 0;
            _camX = reply.PlayerX;
            _camY = reply.PlayerY;
            _camZ = z;
            _camYaw = reply.PlayerYaw;
            _camPitch = reply.PlayerPitch;
            _poseT = (long)now;
            _poseReady = true;
        }
    }

    /* XYZ figés par check (RE8 item_position) — évite le jitter du read Location. */
    static List<PipeMark> FreezeMarks(string map, List<PipeMark> incoming)
    {
        if (!string.Equals(map, _anchorMap, StringComparison.Ordinal))
        {
            _anchors.Clear();
            _anchorMap = map ?? "";
        }
        var stick2 = AnchorStick * AnchorStick;
        var fresh = new List<PipeMark>(incoming.Count);
        foreach (var m in incoming)
        {
            var key = m.Map + "\n" + m.Path;
            if (_anchors.TryGetValue(key, out var a))
            {
                var dx = m.X - a.X;
                var dy = m.Y - a.Y;
                var dz = m.Z - a.Z;
                if (dx * dx + dy * dy + dz * dz <= stick2)
                {
                    fresh.Add(new PipeMark { Map = m.Map, Path = m.Path, Kind = m.Kind, X = a.X, Y = a.Y, Z = a.Z });
                    continue;
                }
            }
            _anchors[key] = (m.X, m.Y, m.Z);
            fresh.Add(m);
        }
        return fresh;
    }

    public static void Update(PipeReply reply)
    {
        if (_closed || !_enabled || !reply.Ok)
            return;
        try
        {
            if (float.IsNaN(reply.PlayerX) || float.IsNaN(reply.PlayerY))
                return;

            Open();
            _placed = Place() || _placed;
            ApplyPose(reply, true);

            lock (Gate)
            {
                if (reply.Markers.Count > 0)
                {
                    _marks = FreezeMarks(reply.Map, reply.Markers);
                    _marksAt = Environment.TickCount64;
                }
                else if (_marks.Count > 0 && Environment.TickCount64 - _marksAt > 2500)
                    _marks = [];   /* plus de marqueur apres 2,5 s (changement de niveau, tout fait) */
                _gameHolo = reply.Holo;
            }
        }
        catch
        {
        }
    }

    public static void Close()
    {
        _closed = true;
        Hide();
    }

    static void Hide()
    {
        try
        {
            _placeTimer?.Stop();
            _paintTimer?.Stop();
            _placeTimer = null;
            _paintTimer = null;
            if (_window != null)
            {
                _window.Close();
                _window = null;
            }
            _canvas = null;
            lock (Gate)
            {
                _marks = [];
                _anchors.Clear();
                _anchorMap = "";
                _poseReady = false;
                _placed = false;
            }
        }
        catch
        {
        }
    }

    static string ShortName(long id)
    {
        var name = _catalog?.PlaceName(id) ?? "";
        var cut = name.IndexOf(" - ", StringComparison.Ordinal);
        if (cut >= 0)
            name = name[(cut + 3)..];
        if (name.EndsWith("_Pickup", StringComparison.Ordinal))
            name = name[..^7];
        if (name.EndsWith("_Station", StringComparison.Ordinal))
            name = name[..^8];
        return name.Length == 0 ? "?" : name;
    }

    static bool IsPickupKind(string kind) => kind switch
    {
        "door" or "vending" or "sister" or "station"
            or "health" or "vita" or "gene" or "bot" or "upgrade" => false,
        _ => true,
    };

    static string RawLabel(PipeMark mark)
    {
        var path = mark.Path ?? "?";
        if (path.EndsWith("_Pickup", StringComparison.Ordinal))
            path = path[..^7];
        return path.Length == 0 ? "?" : path;
    }

    static void TickPose()
    {
        if (_closed || !_enabled || _gameHolo)
            return;
        if (System.Threading.Interlocked.CompareExchange(ref _poseBusy, 1, 0) != 0)
            return;
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var reply = GamePipe.Pose();
                if (reply.Ok)
                    ApplyPose(reply);
            }
            catch
            {
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _poseBusy, 0);
            }
        });
    }

    static void TickPaint()
    {
        if (_closed || _window == null || _canvas == null)
            return;
        try
        {
            if (Place())
                _placed = true;
            TickPose();
            if (!GameInFront())
            {
                /* une autre fenetre est devant (Alt+Tab, client, navigateur...) : rien n'est dessine, l'overlay est transparent */
                _canvas.Children.Clear();
                return;
            }
            if (!_placed || !_poseReady)
            {
                if (_placed && _canvas != null)
                    _canvas.Children.Clear();
                return;
            }
            Paint();
        }
        catch
        {
        }
    }

    static void Open()
    {
        if (_window != null)
            return;
        _canvas = new Canvas { IsHitTestVisible = false };
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            IsHitTestVisible = false,
            Focusable = false,
            Content = _canvas,
        };
        _window.SourceInitialized += (_, _) => MakeClickThrough();
        _window.Closed += (_, _) =>
        {
            _window = null;
            _canvas = null;
            _placed = false;
        };
        _canvas.Opacity = _opacity;
        _window.Show();

        _placeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _placeTimer.Tick += (_, _) =>
        {
            try { if (Place()) _placed = true; }
            catch { }
        };
        _placeTimer.Start();

        _paintTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _paintTimer.Tick += (_, _) => TickPaint();
        _paintTimer.Start();
    }

    static void Paint()
    {
        if (_canvas == null || _window == null)
            return;
        var w = _window.Width;
        var h = _window.Height;
        if (w < 400 || h < 300 || double.IsNaN(w) || double.IsNaN(h))
            return;

        _canvas.Children.Clear();
        if (!_gameHolo)
            DrawHologramsLive(w, h);
    }

    /* Hors AP : la distance seule, les noms techniques (Script_213.Container) sont masqués. */
    static string NormalText(Row row)
    {
        var meters = (int)Math.Floor(row.Dist / UnitsPerMeter + 0.5);
        if (meters < 1)
            meters = 1;
        return meters + "m";
    }

    /* AP → icon et libellé ; hors AP → distance. */
    static void DrawHologramsLive(double w, double h)
    {
        if (!_poseReady)
            return;
        List<PipeMark> marks;
        HashSet<long>? open;
        HashSet<long>? done;
        Catalog? catalog;
        Session? session;
        float lx, ly, lz, yaw, pitch;
        lock (Gate)
        {
            marks = _marks;
            open = _open;
            done = _done;
            catalog = _catalog;
            session = _session;
            /* pose prolongee de l'age de la derniere lecture (60 ms max) */
            var age = Math.Clamp(NowMs() - _poseT, 0.0, 60.0);
            lx = _camX + (float)(_vX * age);
            ly = _camY + (float)(_vY * age);
            lz = _camZ + (float)(_vZ * age);
            yaw = _camYaw + (float)(_vYaw * age);
            pitch = Math.Clamp(_camPitch + (float)(_vPitch * age), -89f, 89f);
        }
        if (marks.Count == 0)
            return;
        var yawR = yaw * Math.PI / 180.0;
        var pitchR = pitch * Math.PI / 180.0;
        var cyaw = Math.Cos(yawR);
        var syaw = Math.Sin(yawR);
        var cp = Math.Cos(pitchR);
        var sp = Math.Sin(pitchR);
        var cx = w * 0.5;
        var cy = h * 0.5;
        var vHalf = Math.Atan(Math.Tan(_fovH * Math.PI / 360.0) / RefAspect);
        var focal = (h * 0.5) / Math.Tan(vHalf);
        var live = new List<Row>(24);
        var seen = new HashSet<long>();
        var seenPath = new HashSet<string>(StringComparer.Ordinal);

        foreach (var mark in marks)
        {
            if (!IsPickupKind(mark.Kind))
                continue;

            var key = mark.Map + "\n" + mark.Path;
            if (!seenPath.Add(key))
                continue;

            long id = -seenPath.Count;
            var isAp = false;
            var text = RawLabel(mark);
            var who = "";

            if (catalog != null
                && (catalog.TryPlaceStrict(mark.Map, mark.Path, out id)
                    || catalog.TryPlaceStrict(mark.Map, mark.Path, out id)))
            {
                if (_linked)
                {
                    if (done != null && done.Contains(id))
                        continue;
                    if (open != null && open.Count > 0 && !open.Contains(id))
                        continue;
                    if (!seen.Add(id))
                        continue;
                    isAp = true;
                    text = ShortName(id);
                    if (session != null && session.TryScout(id, out var scout))
                    {
                        text = session.ItemTitleForPlayer(scout.Player, scout.Item);
                        who = session.PlayerName(scout.Player);
                    }
                }
                else if (done != null && done.Contains(id))
                    continue;
            }

            /* seuls les checks Archipelago sont affiches (pas de boites de distance seules) */
            if (!isAp)
                continue;

            var dx = mark.X - lx;
            var dy = mark.Y - ly;
            var dz = (mark.Z + HoloLift) - lz;
            var horiz = Math.Sqrt(dx * dx + dy * dy);
            var hinted = session != null && session.IsHinted(id);
            /* l'indice peut porter sur le meuble ("X") alors que le marqueur est "X.Container" */
            var dot = mark.Path.LastIndexOf('.');
            if (!hinted && session != null && dot > 0 && catalog != null
                && catalog.TryPlaceStrict(mark.Map, mark.Path[..dot], out var parentId) && session.IsHinted(parentId))
                hinted = true;
            /* un check indique se voit de beaucoup plus loin */
            if ((!hinted && horiz > HoloRange) || horiz < 30)
                continue;
            var forward = (dx * cyaw + dy * syaw) * cp + dz * sp;
            var right = -dx * syaw + dy * cyaw;
            var up = -(dx * cyaw + dy * syaw) * sp + dz * cp;
            if (forward < 60 && !hinted)
                continue;
            if (!hinted && _maxAngle < 89.5 && Math.Abs(Math.Atan2(right, forward)) * 180.0 / Math.PI > _maxAngle)
                continue;

            var worldDz = mark.Z - (lz - EyeHeight);
            live.Add(new Row(id, text, who, mark.Kind, horiz, up, forward, right, worldDz, isAp, hinted));
        }

        live.Sort((a, b) => a.Hint != b.Hint ? b.Hint.CompareTo(a.Hint) : a.Dist.CompareTo(b.Dist));
        var shown = 0;
        foreach (var row in live)
        {
            if (shown >= HoloMax)
                break;
            var sx = cx + focal * (row.Right / row.Forward);
            var sy = cy - focal * (row.Rise / row.Forward);
            if (double.IsNaN(sx) || double.IsNaN(sy))
                continue;
            /* un indice hors de l'ecran ou derriere reste affiche au bord, du cote ou tourner */
            if (row.Hint && _edgeHints && (row.Forward < 60 || sx < 160 || sx > w - 160 || sy < 90 || sy > h * 0.85))
            {
                var side = row.Forward < 60 ? (row.Right >= 0 ? w - 170 : 170) : Math.Clamp(sx, 170, Math.Max(170, w - 170));
                sy = row.Forward < 60 ? cy : Math.Clamp(sy, 90, Math.Max(90, h * 0.85));
                sx = side;
            }
            if (sx < 40 || sx > w - 40 || sy < 28 || sy > h * 0.88)
                continue;
            var fade = Math.Clamp(1.0 - row.Dist / (HoloRange + 400), 0.40, 1.0);
            DrawHoloMark(sx, sy, row, fade);
            shown++;
        }
    }

    /* AP : nom d'item (scout) ; joueur en suffixe si foreign. */
    static string ApNameText(Row row)
    {
        var item = row.Text;
        /* [Joueur] - [Objet] quand le scout a donné le destinataire. */
        var name = row.Who.Length > 0 ? row.Who + " - " + item : item;
        return row.Hint ? "★ " + Lang.T("INDICE") + " · " + name : name;
    }

    static Border NamePlate(string body, double fade, Color fg)
    {
        var aPlate = (byte)Math.Clamp(150 * fade, 40, 200);
        var probe = Label(body, 12, FontWeights.SemiBold, fg);
        probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Border
        {
            Width = probe.DesiredSize.Width + 12,
            Height = probe.DesiredSize.Height + 4,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(Color.FromArgb(aPlate, 8, 10, 12)),
            BorderBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(aPlate * 0.7, 20, 160), 180, 140, 60)),
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = body,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI"),
                Foreground = new SolidColorBrush(fg),
                Margin = new Thickness(6, 1, 6, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 2,
                    ShadowDepth = 0,
                    Opacity = 0.85,
                },
            },
        };
    }

    /* AP = nom au-dessus + icon brillant ; normal = texte seul. */
    static void DrawHoloMark(double sx, double sy, Row row, double fade)
    {
        var aText = (byte)Math.Clamp(245 * fade, 80, 255);
        var white = Color.FromArgb(aText, 245, 245, 245);
        var gold = row.Hint ? Color.FromArgb(255, 255, 90, 220) : Color.FromArgb(aText, 240, 200, 90);
        if (row.Hint)
            fade = 1.0;

        if (row.Ap)
        {
            var bright = Math.Clamp(fade * 1.15, 0.55, 1.0);
            var glowR = ApIconSize * 1.55;
            _canvas!.Children.Add(new Ellipse
            {
                Width = glowR,
                Height = glowR,
                Opacity = bright * 0.55,
                Fill = new RadialGradientBrush(
                    row.Hint ? Color.FromArgb(255, 255, 60, 210) : Color.FromArgb(200, 255, 210, 90),
                    row.Hint ? Color.FromArgb(0, 255, 60, 210) : Color.FromArgb(0, 255, 180, 40)),
            }.At(sx - glowR * 0.5, sy - glowR * 0.5));

            var icon = new Image
            {
                Source = ApIcon,
                Width = ApIconSize,
                Height = ApIconSize,
                Opacity = bright,
                Stretch = Stretch.Uniform,
                SnapsToDevicePixels = true,
                Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    Color = row.Hint ? Color.FromRgb(255, 60, 210) : Color.FromRgb(255, 200, 80),
                    BlurRadius = 14,
                    ShadowDepth = 0,
                    Opacity = 0.95,
                },
            };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(icon, sx - ApIconSize * 0.5);
            Canvas.SetTop(icon, sy - ApIconSize * 0.5);
            _canvas.Children.Add(icon);

            var plate = NamePlate(ApNameText(row), fade, gold);
            Canvas.SetLeft(plate, sx - plate.Width * 0.5);
            Canvas.SetTop(plate, sy - ApIconSize * 0.5 - plate.Height - 4);
            _canvas.Children.Add(plate);
            return;
        }

        var body = NormalText(row);
        var plateN = NamePlate(body, fade, white);
        Canvas.SetLeft(plateN, sx - plateN.Width * 0.5);
        Canvas.SetTop(plateN, sy - plateN.Height - 6);
        _canvas!.Children.Add(plateN);
    }

    static TextBlock Label(string text, double size, FontWeight weight, Color color) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        FontFamily = new FontFamily("Segoe UI"),
        Foreground = new SolidColorBrush(color),
        Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 3,
            ShadowDepth = 0,
            Opacity = 0.75,
        },
    };

    static void MakeClickThrough()
    {
        if (_window == null)
            return;
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero)
            return;
        var style = GetWindowLong(hwnd, GwlExstyle);
        SetWindowLong(hwnd, GwlExstyle, style | WsExTransparent | WsExToolWindow | WsExLayered | WsExNoActivate);
    }

    static bool Place()
    {
        if (_window == null)
            return false;
        _pid = 0;
        foreach (var proc in Process.GetProcessesByName("BioshockHD"))
        {
            try
            {
                if (!proc.HasExited)
                {
                    _pid = proc.Id;
                    break;
                }
            }
            catch
            {
            }
        }
        if (_pid == 0)
            return false;

        _best = IntPtr.Zero;
        _bestArea = 0;
        EnumWindows(Enum, IntPtr.Zero);
        if (_best == IntPtr.Zero || !GetClientRect(_best, out var client))
            return false;

        var pt = new Point { X = 0, Y = 0 };
        if (!ClientToScreen(_best, ref pt))
            return false;

        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        if (width < 320 || height < 240)
            return false;

        var dpi = GetDpiForWindow(_best);
        if (dpi == 0)
            dpi = 96;
        var scale = dpi / 96.0;
        var left = pt.X / scale;
        var top = pt.Y / scale;
        var dipW = width / scale;
        var dipH = height / scale;

        if (Math.Abs(_window.Left - left) > 2 || Math.Abs(_window.Top - top) > 2
            || Math.Abs(_window.Width - dipW) > 2 || Math.Abs(_window.Height - dipH) > 2)
        {
            _window.Left = left;
            _window.Top = top;
            _window.Width = dipW;
            _window.Height = dipH;
        }

        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd != IntPtr.Zero)
            SetWindowPos(hwnd, Topmost, 0, 0, 0, 0, SwpNoActivate | SwpShowWindow | 0x0002 | 0x0001);
        return true;
    }

    static bool GameInFront()
    {
        if (_pid == 0 || _best == IntPtr.Zero || IsIconic(_best))
            return false;
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
            return false;
        GetWindowThreadProcessId(fg, out var pid);
        return pid == _pid;
    }

    static bool OnEnum(IntPtr hwnd, IntPtr l)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid != _pid || GetWindow(hwnd, GwOwner) != IntPtr.Zero || !IsWindowVisible(hwnd))
            return true;
        if (!GetWindowRect(hwnd, out var rect))
            return true;
        var area = Math.Max(0, rect.Right - rect.Left) * Math.Max(0, rect.Bottom - rect.Top);
        if (area > _bestArea)
        {
            _bestArea = area;
            _best = hwnd;
        }
        return true;
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc lp, IntPtr l);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr h, int cmd);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr h, out Rect r);

    [DllImport("user32.dll")]
    static extern bool GetClientRect(IntPtr h, out Rect r);

    [StructLayout(LayoutKind.Sequential)]
    struct Point
    {
        public int X, Y;
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool ClientToScreen(IntPtr h, ref Point p);

    [DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr h, int n);

    [DllImport("user32.dll")]
    static extern int SetWindowLong(IntPtr h, int n, int v);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr insert, int x, int y, int cx, int cy, uint flags);
}

static class MarkerUi
{
    public static T At<T>(this T el, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
        return el;
    }
}
