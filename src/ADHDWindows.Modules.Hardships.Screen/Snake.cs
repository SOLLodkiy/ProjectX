using ADHDWindows.Core.Display;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Screen;

/// <summary>
/// Хвост змейки: точки пути курсора через равные промежутки. Со временем хвост длиннее, после столкновения — вдвое
/// короче. Потоками управляет владелец.
/// </summary>
public sealed class SnakeTail
{
    /// <summary>Расстояние между точками хвоста в пикселях. Мелкая дрожь руки внутри него точек не добавляет.</summary>
    public const int Spacing = 14;

    /// <summary>Сколько ближних точек не считаются препятствием: иначе нельзя было бы даже чуть вернуться назад.</summary>
    public const int Neck = 8;

    /// <summary>Не меньше половины диагонали между точками: хвост нельзя проскочить насквозь.</summary>
    public const double HitRadius = 10;

    public const double StartLength = 14;
    public const double MaxLength = 140;

    /// <summary>Сколько секунд курсор оглушён после столкновения.</summary>
    public const double StunSeconds = 2.5;

    /// <summary>Секунды после оглушения, когда новые столкновения не считаются: можно спокойно отойти от хвоста.</summary>
    public const double Grace = 1.5;

    private readonly List<ScreenPoint> _points = [];
    private readonly double _growth;
    private double _length = StartLength;
    private double _grace;
    private bool _touching;

    /// <param name="growth">На сколько точек хвост растёт за секунду.</param>
    public SnakeTail(double growth) => _growth = growth;

    /// <summary>Точки хвоста от кончика к курсору.</summary>
    public IReadOnlyList<ScreenPoint> Points => _points;

    /// <summary>Наибольшая длина хвоста сейчас, в точках.</summary>
    public double Length => _length;

    public int Hits { get; private set; }

    /// <summary>Шаг: курсор переместился в <paramref name="cursor"/>. Возвращает true, если он только что врезался в хвост.</summary>
    public bool Step(double seconds, ScreenPoint cursor)
    {
        _length = Math.Min(MaxLength, _length + (_growth * seconds));
        _grace = Math.Max(0, _grace - seconds);
        if (_points.Count == 0)
        {
            _points.Add(cursor);
        }

        // Быстрое движение делится на точки, поэтому рывок сквозь хвост тоже считается.
        var from = _points[^1];
        var dx = (double)cursor.X - from.X;
        var dy = (double)cursor.Y - from.Y;
        var distance = Math.Sqrt((dx * dx) + (dy * dy));
        var hit = false;
        for (var i = 1; i <= (int)(distance / Spacing); i++)
        {
            var part = i * Spacing / distance;
            hit |= Advance(new ScreenPoint((int)Math.Round(from.X + (dx * part)), (int)Math.Round(from.Y + (dy * part))));
        }

        Trim();
        return hit;
    }

    private bool Advance(ScreenPoint head)
    {
        _points.Add(head);
        Trim();
        var touching = false;
        for (var i = 0; i < _points.Count - 1 - Neck && !touching; i++)
        {
            double dx = _points[i].X - head.X;
            double dy = _points[i].Y - head.Y;
            touching = (dx * dx) + (dy * dy) < HitRadius * HitRadius;
        }

        // Движение вдоль хвоста — одно столкновение, пока курсор с него не сойдёт.
        var hit = touching && !_touching && _grace <= 0;
        _touching = touching;
        if (hit)
        {
            Hits++;
            _grace = StunSeconds + Grace;
            _length = Math.Max(StartLength, _length / 2);
        }

        return hit;
    }

    private void Trim()
    {
        var extra = _points.Count - (int)_length;
        if (extra > 0)
        {
            _points.RemoveRange(0, extra);
        }
    }
}

/// <summary>
/// Курсор-змейка: за курсором тянется растущий хвост. Врезался в него — курсор на пару секунд оглушён и стоит
/// на месте, а хвост короче вдвое. Кнопки мыши при этом работают.
/// </summary>
public sealed class SnakeHardship : OverlayHardship
{
    public const uint LightColor = 0x5FD068;
    public const uint DarkColor = 0x2C8F59;
    public const uint HitColor = 0xFF5A5F;
    public const double Growth = 1;

    private const int Size = 12;
    private const double FlashSeconds = 0.5;
    private const int StarsScale = 3;

    // Ближние точки не рисуются: стрелка курсора закрывает их.
    private const int Hidden = 2;

    private readonly List<ScreenRect> _lightRects = [];
    private readonly List<ScreenRect> _darkRects = [];
    private readonly Lock _lock = new();
    private SnakeTail _tail = new(Growth);
    private MouseMoveFilter? _filter;
    private RegionOverlay? _light;
    private RegionOverlay? _dark;
    private RegionOverlay? _red;
    private SpriteOverlay? _stars;
    private double _flash;
    private double _stun;
    private ScreenPoint _held;

    public override HardshipInfo Info { get; } = new("snake", HardshipLevel.Medium, HardshipResources.CursorMotion | HardshipResources.Screen);

    /// <summary>Решение фильтра движения без хука, для проверок: оглушённый курсор стоит, остальное пропускается.</summary>
    internal ScreenPoint? Filter(ScreenPoint current, ScreenPoint target)
    {
        lock (_lock)
        {
            return _stun > 0 ? _held : null;
        }
    }

    protected override void Begin()
    {
        lock (_lock)
        {
            _stun = 0;
        }

        base.Begin();
        _filter = new MouseMoveFilter(Filter, Context.Log);
        if (!_filter.Start())
        {
            throw new InvalidOperationException("Фильтр мыши для змейки не поставлен");
        }
    }

    protected override void End()
    {
        _filter?.Dispose();
        _filter = null;
        base.End();
    }

    protected override void Create()
    {
        _tail = new SnakeTail(Growth * (0.85 + (Random.Shared.NextDouble() * 0.3)));
        _flash = 0;
        _light = Overlay.CreateRegion(LightColor, 255);
        _dark = Overlay.CreateRegion(DarkColor, 255);
        _red = Overlay.CreateRegion(HitColor, 255);
        _stars = Overlay.CreateSprite(null);
    }

    protected override void Tick(double seconds)
    {
        _flash = Math.Max(0, _flash - seconds);
        var stun = HoldStunned(seconds);
        var cursor = CursorControl.Position();
        if (_tail.Step(seconds, cursor))
        {
            _flash = FlashSeconds;
            stun = SnakeTail.StunSeconds;
            lock (_lock)
            {
                _held = cursor;
                _stun = stun;
            }
        }

        Draw();
        if (stun > 0)
        {
            var picture = StunStars.Render(SnakeTail.StunSeconds - stun);
            _stars?.Show(picture.Pixels, picture.Width, picture.Height, StarsScale, new ScreenPoint(cursor.X - (picture.Width * StarsScale / 2) + 6, cursor.Y - (picture.Height * StarsScale) - 2));
        }
        else
        {
            _stars?.Hide();
        }
    }

    protected override void Finish()
    {
        Context.Log.Info($"Курсор-змейка: столкновений {_tail.Hits}");
        _light = null;
        _dark = null;
        _red = null;
        _stars = null;
    }

    /// <summary>Сколько ещё длится оглушение. Пока оно идёт, курсор возвращается на место, даже если его подвинула программа.</summary>
    private double HoldStunned(double seconds)
    {
        ScreenPoint held;
        double left;
        lock (_lock)
        {
            if (_stun <= 0)
            {
                return 0;
            }

            _stun = Math.Max(0, _stun - seconds);
            (held, left) = (_held, _stun);
        }

        if (CursorControl.Position() != held)
        {
            CursorControl.MoveTo(held);
        }

        return left;
    }

    private void Draw()
    {
        _lightRects.Clear();
        _darkRects.Clear();
        var points = _tail.Points;
        for (var i = 0; i < points.Count - Hidden; i++)
        {
            // Кончик хвоста сужается.
            var size = Math.Min(Size, 4 + (i * 2));
            var rect = new ScreenRect(points[i].X - (size / 2), points[i].Y - (size / 2), size, size);

            // Полосы считаются от курсора, по два звена.
            ((points.Count - i) / 2 % 2 == 0 ? _lightRects : _darkRects).Add(rect);
        }

        if (_flash > 0)
        {
            _lightRects.AddRange(_darkRects);
            _darkRects.Clear();
            _red?.SetShape(_lightRects);
            _light?.SetShape([]);
            _dark?.SetShape([]);
            return;
        }

        _red?.SetShape([]);
        _light?.SetShape(_lightRects);
        _dark?.SetShape(_darkRects);
    }
}

/// <summary>Звёздочки, которые кружат над оглушённым курсором.</summary>
public static class StunStars
{
    public const int Count = 3;

    /// <summary>Кадр через <paramref name="time"/> секунд после удара.</summary>
    public static Picture Render(double time)
    {
        var picture = new Picture(21, 11);

        // Дальние звёзды рисуются раньше ближних и тусклее.
        foreach (var angle in Enumerable.Range(0, Count).Select(i => (time * 5) + (i * Math.PI * 2 / Count)).OrderBy(Math.Sin))
        {
            var near = Math.Sin(angle) > -0.2;
            var x = 10 + (int)Math.Round(Math.Cos(angle) * 8);
            var y = 5 + (int)Math.Round(Math.Sin(angle) * 3);
            var color = near ? Colors.Gold : Colors.Amber;
            picture.Fill(x - 1, y, 3, 1, color);
            picture.Fill(x, y - 1, 1, 3, color);
            picture[x, y] = near ? Colors.White : Colors.Gold;
        }

        return picture;
    }
}
