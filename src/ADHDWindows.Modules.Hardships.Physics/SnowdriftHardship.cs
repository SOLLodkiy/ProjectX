using ADHDWindows.Core.Display;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Modules.Hardships.Basic;
using ADHDWindows.Modules.Hardships.Screen;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Сугроб с лопатой: непрозрачный снег засыпает все мониторы, кроме места вокруг курсора. Курсор не заходит в снег,
/// даже если его переставила программа, а клики в снег не доходят до программ и не приносят монеток. Рядом лежит лопата: её берут зажатой левой
/// кнопкой за ручку, водят и бросают, и штык расчищает снег.
/// </summary>
public sealed class SnowdriftHardship : OverlayHardship
{
    public const int Cell = 4;
    public const double BaseRadius = 120;
    public const double BaseShovel = 120;
    public const uint SnowColor = 0xF4F8FF;

    /// <summary>Снег непрозрачный: под ним ничего не видно.</summary>
    public const byte SnowAlpha = 255;

    public const int ArtScale = 2;

    private const int LeftDown = 0x0201;
    private const int LeftUp = 0x0202;

    private readonly Lock _lock = new();
    private readonly HashSet<int> _swallowedUps = [];
    private readonly List<ScreenRect> _chunks = [];
    private SnowField? _snow;
    private Shovel? _shovel;
    private MouseMoveFilter? _filter;
    private CursorCage? _cage;
    private SnowArt? _art;
    private SnowSpray? _spray;
    private RegionOverlay? _snowWindow;
    private RegionOverlay? _sprayWindow;
    private SpriteOverlay? _shovelSprite;
    private ScreenRect _area;
    private int _shownVersion = -1;
    private int _blockedClicks;
    private int _cleared;

    public override HardshipInfo Info { get; } = new(
        "snowdrift",
        HardshipLevel.Medium,
        HardshipResources.CursorMotion | HardshipResources.Screen | HardshipResources.MouseButtons);

    /// <summary>Сугроб, для проверок.</summary>
    internal SnowField? Snow
    {
        get
        {
            lock (_lock)
            {
                return _snow;
            }
        }
    }

    /// <summary>Лопата, для проверок.</summary>
    internal Shovel? Shovel
    {
        get
        {
            lock (_lock)
            {
                return _shovel;
            }
        }
    }

    /// <summary>Сколько кликов упёрлось в снег.</summary>
    internal int BlockedClicks
    {
        get
        {
            lock (_lock)
            {
                return _blockedClicks;
            }
        }
    }

    /// <summary>Возвращать ли курсор из снега каждый кадр. Проверки выключают, чтобы кликнуть в снег.</summary>
    internal bool HoldCursor { get; set; } = true;

    /// <summary>Картинка снега, для проверок.</summary>
    internal SnowArt? Art => _art;

    protected override void Begin()
    {
        var random = new Random();
        var spread = new Spread(random);
        var cursor = Vec.From(CursorControl.Position());
        lock (_lock)
        {
            _area = PhysicsArea.All();
            _snow = new SnowField(_area, Cell);
            var radius = spread.Vary(BaseRadius);
            _snow.ClearCircle(cursor, radius * 0.94);

            // Неровный край: ровный круг не похож на протаявший снег.
            for (var angle = 0.0; angle < Math.PI * 2; angle += 0.35)
            {
                _snow.ClearCircle(cursor + (Vec.FromAngle(angle) * (radius * 0.86)), 12 + (random.NextDouble() * 16));
            }

            _cage = new CursorCage(_snow.IsSnow, (from, to) => _snow.Reach(from, to), cursor.ToPoint());
            _art = new SnowArt(_snow, random);
            _spray = new SnowSpray(random);
            var length = spread.Vary(BaseShovel);
            _shovel = new Shovel(
                PhysicsArea.Clamp(_area, cursor + new Vec(-length / 10, length * 0.45)),
                0,
                length,
                bladeLength: length / 3,
                bladeWidth: length * 0.38);
            _swallowedUps.Clear();
            _blockedClicks = 0;
            _cleared = 0;
            _shownVersion = -1;
        }

        base.Begin();
        _filter = new MouseMoveFilter(Confine, Context.Log) { Buttons = OnButton };
        if (!_filter.Start())
        {
            throw new InvalidOperationException("Фильтр мыши для сугроба не поставлен");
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
        _snowWindow = Overlay.CreateRegion(SnowColor, SnowAlpha);
        _snowWindow.SetTexture(_art!.Width, _art.Height, SnowArt.Scale);
        _snowWindow.Draw(_art.Pixels, new ScreenRect(0, 0, _art.Width, _art.Height));
        _sprayWindow = Overlay.CreateRegion(SnowColor, SnowAlpha);
        _shovelSprite = Overlay.CreateSprite(null);
    }

    protected override void Tick(double seconds)
    {
        List<ScreenRect>? shape = null;
        ScreenRect? redrawn = null;
        Shovel shovel;
        lock (_lock)
        {
            if (_snow is null || _shovel is null)
            {
                return;
            }

            if (HoldCursor && _cage?.Check(CursorControl.Position()) is { } back)
            {
                CursorControl.MoveTo(back);
            }

            var cleared = _shovel.Step(seconds, Vec.From(CursorControl.Position()), _snow, _area);
            _cleared += cleared;
            if (cleared > 0)
            {
                _spray?.Throw(_shovel.BladeCenter, _shovel.Velocity, cleared);
            }

            if (_snow.TakeCleared() is { } place)
            {
                redrawn = _art?.Update(place);
            }

            if (_snow.Version != _shownVersion)
            {
                _shownVersion = _snow.Version;
                shape = _snow.Rects();
            }

            shovel = _shovel;
        }

        if (redrawn is { } part)
        {
            _snowWindow?.Draw(_art!.Pixels, part);
        }

        if (shape is not null)
        {
            _snowWindow?.SetShape(shape);
        }

        _chunks.Clear();
        _spray?.Step(seconds, _chunks);
        _sprayWindow?.SetShape(_chunks);

        var (picture, origin) = ShovelArt.Render(shovel, ArtScale);
        _shovelSprite?.Show(picture.Pixels, picture.Width, picture.Height, ArtScale, origin);
    }

    protected override void Finish()
    {
        lock (_lock)
        {
            Context.Log.Info($"Сугроб: расчищено клеток {_cleared}, кликов в снег {_blockedClicks}");
            _snow = null;
            _shovel = null;
            _cage = null;
        }

        _art = null;
        _spray = null;
        _snowWindow = null;
        _sprayWindow = null;
        _shovelSprite = null;
    }

    /// <summary>Решение фильтра движения без хука, для проверок.</summary>
    internal ScreenPoint? Confine(ScreenPoint current, ScreenPoint target)
    {
        lock (_lock)
        {
            return _cage?.Move(current, target);
        }
    }

    /// <summary>
    /// Решение фильтра кнопок без хука, для проверок: true — событие проглочено. Отпускание глотается, только если
    /// проглочено последнее нажатие той же кнопки: так кнопка не может «залипнуть» в системе.
    /// </summary>
    internal bool OnButton(int message, ScreenPoint point)
    {
        lock (_lock)
        {
            if (_snow is null || _shovel is null)
            {
                return false;
            }

            if (message is not (LeftDown or 0x0204 or 0x0207))
            {
                if (message == LeftUp && _shovel.IsHeld)
                {
                    _shovel.Release();
                }

                return _swallowedUps.Remove(message);
            }

            if (message == LeftDown && _shovel.HitsHandle(Vec.From(point)))
            {
                _shovel.Grab(Vec.From(point));
                _swallowedUps.Add(LeftUp);
                return true;
            }

            if (_snow.IsSnow(point))
            {
                _blockedClicks++;
                _swallowedUps.Add(message + 1);
                return true;
            }

            // Нажатие прошло к программе — его отпускание тоже должно пройти.
            _swallowedUps.Remove(message + 1);
            return false;
        }
    }
}

/// <summary>Пиксельная лопата, повёрнутая на свой угол.</summary>
public static class ShovelArt
{
    /// <summary>Картинка лопаты в точках арта (точка арта = <paramref name="scale"/> пикселей) и левый верхний угол на экране.</summary>
    public static (Picture Picture, ScreenPoint Origin) Render(Shovel shovel, int scale)
    {
        var reach = (shovel.Length / 2) + shovel.BladeWidth;
        var size = (int)Math.Ceiling(reach * 2 / scale) + 2;
        var picture = new Picture(size, size);
        var origin = new Vec(shovel.Position.X - (size * scale / 2.0), shovel.Position.Y - (size * scale / 2.0));
        var edge = scale * 1.0;
        var handleEnd = (shovel.Length / 2) - shovel.BladeLength;
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var local = shovel.ToLocal(origin + new Vec((x + 0.5) * scale, (y + 0.5) * scale));
                picture[x, y] = Color(local, shovel, handleEnd, edge);
            }
        }

        return (picture, origin.ToPoint());
    }

    private static uint Color(Vec local, Shovel shovel, double handleEnd, double edge)
    {
        var halfBlade = shovel.BladeWidth / 2;
        var halfHandle = shovel.HandleWidth / 2;
        var tip = shovel.Length / 2;
        var back = -shovel.Length / 2;

        // Штык: металл с тёмным краем и светлой полосой у кромки.
        if (local.X >= handleEnd && local.X <= tip && Math.Abs(local.Y) <= halfBlade)
        {
            if (local.X > tip - edge || local.X < handleEnd + edge || Math.Abs(local.Y) > halfBlade - edge)
            {
                return Colors.Ink;
            }

            return local.X > tip - (edge * 3) ? Colors.White : Colors.Mist;
        }

        // Поперечная рукоятка на конце ручки.
        var gripLength = shovel.Length * 0.08;
        var gripHalf = halfHandle * 2.6;
        if (local.X >= back && local.X <= back + gripLength && Math.Abs(local.Y) <= gripHalf)
        {
            return local.X < back + edge || local.X > back + gripLength - edge || Math.Abs(local.Y) > gripHalf - edge
                ? Colors.Ink
                : Colors.RedDark;
        }

        // Деревянная ручка.
        if (local.X >= back && local.X <= handleEnd && Math.Abs(local.Y) <= halfHandle)
        {
            return Math.Abs(local.Y) > halfHandle - edge ? Colors.Ink : Colors.Amber;
        }

        return 0;
    }
}
