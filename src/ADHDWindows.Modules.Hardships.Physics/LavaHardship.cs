using ADHDWindows.Core.Display;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Modules.Hardships.Screen;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Пол — это лава: низ экрана медленно заливает лава. Курсор в ней едва движется, а выбравшись, горит и сам бегает
/// из стороны в сторону, пока не потухнет. Системный курсор и его скорость не меняются: огонь — отдельное окно,
/// а движение меняет фильтр мыши, поэтому после сбоя восстанавливать нечего.
/// Панель задач и трей под лавой, поэтому пропуск и аварийная остановка работают с клавиатуры.
/// </summary>
public sealed class LavaHardship : OverlayHardship
{
    /// <summary>Сквозь лаву чуть видно, что под ней.</summary>
    public const byte Opacity = 238;

    private const double ScreensRefresh = 2;

    // Лава и огонь движутся ступеньками, как пиксельная анимация: большие окна не перерисовываются каждый кадр.
    private const double FrameSeconds = 0.08;
    private const double FlameSeconds = 0.045;

    private const uint GlowColor = 0xF09A27;
    private const byte GlowAlpha = 34;
    private const int NearGlow = 28;
    private const int FarGlow = 76;
    private const int SplashDrops = 12;

    private readonly Lock _lock = new();
    private readonly List<ScreenRect> _shape = [];
    private readonly List<ScreenRect> _redrawn = [];
    private readonly List<ScreenRect> _glow = [];
    private LavaPool? _pool;
    private LavaCursor? _cursor;
    private MouseMoveFilter? _filter;
    private LavaArt? _art;
    private FlameArt? _flame;
    private ScreenRect _area;
    private RegionOverlay? _lavaWindow;
    private RegionOverlay? _nearGlow;
    private RegionOverlay? _farGlow;
    private SpriteOverlay? _flameSprite;
    private double _sinceFrame;
    private double _sinceFlame;
    private double _sinceScreens;
    private int _splashes;
    private bool _flameShown;

    public override HardshipInfo Info { get; } = new("lava", HardshipLevel.Medium, HardshipResources.CursorMotion | HardshipResources.Screen);

    /// <summary>Горит ли курсор, для проверок.</summary>
    internal bool Burning
    {
        get
        {
            lock (_lock)
            {
                return _cursor?.Burning ?? false;
            }
        }
    }

    /// <summary>Перематывает подъём лавы, для проверок.</summary>
    internal void Advance(double seconds)
    {
        lock (_lock)
        {
            _pool?.Step(seconds);
        }
    }

    /// <summary>Верх лавы на мониторе, для проверок.</summary>
    internal int? Surface(ScreenRect screen)
    {
        lock (_lock)
        {
            return _pool?.Surface(screen);
        }
    }

    /// <summary>Решение фильтра движения без хука, для проверок.</summary>
    internal ScreenPoint? Filter(ScreenPoint current, ScreenPoint target)
    {
        lock (_lock)
        {
            return _cursor?.Move(current, target, CursorControl.AnyButtonDown());
        }
    }

    protected override void Begin()
    {
        lock (_lock)
        {
            _pool = new LavaPool(PhysicsArea.Screens(), new Random());
            _cursor = new LavaCursor(_pool, new Random());
            _sinceFrame = FrameSeconds;
            _sinceFlame = 0;
            _sinceScreens = 0;
            _splashes = 0;
            _flameShown = false;
        }

        base.Begin();
        _filter = new MouseMoveFilter(Filter, Context.Log);
        if (!_filter.Start())
        {
            throw new InvalidOperationException("Фильтр мыши для лавы не поставлен");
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
        _farGlow = Overlay.CreateRegion(GlowColor, GlowAlpha);
        _nearGlow = Overlay.CreateRegion(GlowColor, GlowAlpha);
        _lavaWindow = Overlay.CreateRegion(GlowColor, Opacity);
        _flameSprite = Overlay.CreateSprite(null);
        _flame = new FlameArt(ArrowPictures.Current(), new Random());
        Resize();
    }

    protected override void Tick(double seconds)
    {
        ScreenPoint position;
        ScreenPoint? run;
        IReadOnlyList<LavaLevel> levels;
        double heat;
        int heading;
        bool inside;
        int splashes;
        lock (_lock)
        {
            if (_pool is null || _cursor is null)
            {
                return;
            }

            _pool.Step(seconds);
            _sinceScreens += seconds;
            if (_sinceScreens >= ScreensRefresh)
            {
                // Монитор могли подключить или отключить.
                _sinceScreens = 0;
                _pool.Update(PhysicsArea.Screens());
            }

            position = CursorControl.Position();
            run = _cursor.Step(seconds, position, CursorControl.AnyButtonDown());
            levels = _pool.Levels();
            (heat, heading, inside) = (_cursor.Heat, _cursor.Heading, _cursor.Inside);
            splashes = _cursor.Dips + _cursor.Ignitions;
        }

        if (run is { } next)
        {
            CursorControl.MoveTo(next);
            position = next;
        }

        if (splashes != _splashes)
        {
            _splashes = splashes;
            _art?.Splash(position, SplashDrops);
        }

        DrawFlame(seconds, position, heat, heading, inside);

        // Рисование вне замка: иначе мышь ждала бы кадра.
        _sinceFrame += seconds;
        if (_sinceFrame >= FrameSeconds)
        {
            DrawLava(_sinceFrame, levels);
            _sinceFrame = 0;
        }
    }

    protected override void Finish()
    {
        lock (_lock)
        {
            Context.Log.Info($"Лава поднялась на {(_pool?.Share ?? 0) * 100:0}% экрана, курсор побывал в ней {_cursor?.Dips ?? 0} раз, горел {_cursor?.Ignitions ?? 0} раз");
            _pool = null;
            _cursor = null;
        }

        _art = null;
        _flame = null;
        _lavaWindow = null;
        _nearGlow = null;
        _farGlow = null;
        _flameSprite = null;
    }

    private void Resize()
    {
        _area = RegionOverlay.VirtualScreen();
        _art = new LavaArt(_area, new Random());
        _lavaWindow?.SetTexture(_art.Width, _art.Height, LavaArt.Scale);
    }

    private void DrawLava(double seconds, IReadOnlyList<LavaLevel> levels)
    {
        if (RegionOverlay.VirtualScreen() != _area)
        {
            Resize();
        }

        if (_art is null)
        {
            return;
        }

        _shape.Clear();
        _redrawn.Clear();
        _art.Step(seconds, levels);
        _art.Draw(levels, _shape, _redrawn);
        foreach (var part in _redrawn)
        {
            _lavaWindow?.Draw(_art.Pixels, part);
        }

        _lavaWindow?.SetShape(_shape);
        ShowGlow(_art, _nearGlow, NearGlow, levels);
        ShowGlow(_art, _farGlow, FarGlow, levels);
    }

    private void ShowGlow(LavaArt art, RegionOverlay? window, int height, IReadOnlyList<LavaLevel> levels)
    {
        _glow.Clear();
        art.Glow(levels, height, _glow);
        window?.SetShape(_glow);
    }

    private void DrawFlame(double seconds, ScreenPoint cursor, double heat, int heading, bool inside)
    {
        if (_flame is null || _flameSprite is null || (!_flameShown && heat <= 0))
        {
            return;
        }

        // Лава гасит огонь сразу, без дыма.
        if (inside)
        {
            _flame.Clear();
            _flameSprite.Hide();
            _flameShown = false;
            return;
        }

        var corner = new ScreenPoint(cursor.X + _flame.Offset.X, cursor.Y + _flame.Offset.Y);
        _sinceFlame += seconds;
        if (_flameShown && _sinceFlame < FlameSeconds)
        {
            _flameSprite.MoveTo(corner);
            return;
        }

        _flameShown = _flame.Step(_sinceFlame, heat, heading);
        _sinceFlame = 0;
        if (_flameShown)
        {
            _flameSprite.Show(_flame.Picture.Pixels, _flame.Picture.Width, _flame.Picture.Height, FlameArt.Scale, corner);
        }
        else
        {
            _flameSprite.Hide();
        }
    }
}
