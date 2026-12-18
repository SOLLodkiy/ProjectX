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

    /// <summary>Секунды после столкновения, когда новые не считаются.</summary>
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
            _grace = Grace;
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
/// Курсор-змейка: за курсором тянется растущий хвост. Врезался в него — минус монетка, хвост короче вдвое.
/// На пустом балансе столкновение ничего не стоит.
/// </summary>
public sealed class SnakeHardship : OverlayHardship
{
    /// <summary>Причина траты за столкновение.</summary>
    public const string SpendReason = "hardship:snake";

    public const uint LightColor = 0x5FD068;
    public const uint DarkColor = 0x2C8F59;
    public const uint HitColor = 0xFF5A5F;
    public const long Price = 1;
    public const double Growth = 1;

    private const int Size = 12;
    private const double FlashSeconds = 0.5;

    // Ближние точки не рисуются: стрелка курсора закрывает их.
    private const int Hidden = 2;

    private readonly List<ScreenRect> _lightRects = [];
    private readonly List<ScreenRect> _darkRects = [];
    private SnakeTail _tail = new(Growth);
    private RegionOverlay? _light;
    private RegionOverlay? _dark;
    private RegionOverlay? _red;
    private double _flash;
    private int _paid;

    public override HardshipInfo Info { get; } = new("snake", HardshipLevel.Medium, HardshipResources.Screen);

    protected override void Create()
    {
        _tail = new SnakeTail(Growth * (0.85 + (Random.Shared.NextDouble() * 0.3)));
        _flash = 0;
        _paid = 0;
        _light = Overlay.CreateRegion(LightColor, 255);
        _dark = Overlay.CreateRegion(DarkColor, 255);
        _red = Overlay.CreateRegion(HitColor, 255);
    }

    protected override void Tick(double seconds)
    {
        _flash = Math.Max(0, _flash - seconds);
        if (_tail.Step(seconds, CursorControl.Position()))
        {
            _flash = FlashSeconds;

            // Кошелёк не уходит ниже нуля: если монеток нет, он ничего не списывает.
            if (Context.Economy.TrySpend(Price, SpendReason))
            {
                _paid++;
            }
        }

        Draw();
    }

    protected override void Finish()
    {
        Context.Log.Info($"Курсор-змейка: столкновений {_tail.Hits}, списано {_paid * Price}");
        _light = null;
        _dark = null;
        _red = null;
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
