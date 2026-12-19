using ADHDWindows.Core.Display;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Screen;

/// <summary>
/// Усложнение, которое рисует поверх экрана в своём потоке окон. Окна принадлежат программе и исчезают вместе
/// с ней, поэтому записывать в реестр изменений нечего.
/// </summary>
public abstract class OverlayHardship : HardshipModule
{
    private const int LoggedErrors = 3;

    private OverlayThread? _overlay;
    private int _errors;

    /// <summary>Сколько окон оверлея сейчас открыто, для проверок.</summary>
    internal int OverlayWindows => _overlay?.WindowCount ?? 0;

    /// <summary>Время кадра. Осадкам из сотен капель хватает 30 кадров в секунду: пиксели крупные, а нагрузка вдвое меньше.</summary>
    protected virtual int FrameMs => 16;

    /// <summary>Поток окон, пока усложнение работает.</summary>
    protected OverlayThread Overlay => _overlay ?? throw new InvalidOperationException("Оверлей не запущен");

    protected override void Begin()
    {
        _errors = 0;
        _overlay = new OverlayThread(Info.Id, Tick, OnError, FrameMs);
        _overlay.Invoke(Create);
    }

    protected override void End()
    {
        // Окна закрываются вместе с потоком.
        _overlay?.Dispose();
        _overlay = null;
        Finish();
    }

    /// <summary>Создаёт окна. Вызывается в потоке оверлея.</summary>
    protected abstract void Create();

    /// <summary>Шаг анимации. Вызывается в потоке оверлея раз в <see cref="FrameMs"/>.</summary>
    protected abstract void Tick(double seconds);

    /// <summary>Итоги после снятия, например запись в журнал.</summary>
    protected virtual void Finish()
    {
    }

    private void OnError(Exception exception)
    {
        // Ошибка в каждом кадре заполнила бы журнал за секунды.
        if (Interlocked.Increment(ref _errors) <= LoggedErrors)
        {
            Context.Log.Error($"Ошибка усложнения {Info.Id}", exception);
        }
    }
}

/// <summary>Оверлей из одного сплошного окна, форма которого меняется каждый кадр.</summary>
public abstract class RegionHardship(uint rgb, byte alpha) : OverlayHardship
{
    private readonly List<ScreenRect> _include = [];
    private readonly List<ScreenRect> _exclude = [];
    private RegionOverlay? _window;

    protected override void Create() => _window = Overlay.CreateRegion(rgb, alpha);

    protected override void Tick(double seconds)
    {
        _include.Clear();
        _exclude.Clear();
        Shape(seconds, RegionOverlay.VirtualScreen(), _include, _exclude);
        _window?.SetShape(_include, _exclude);
    }

    /// <summary>Заполняет форму окна: что закрашено и какие дыры в нём.</summary>
    protected abstract void Shape(double seconds, ScreenRect area, List<ScreenRect> include, List<ScreenRect> exclude);
}

/// <summary>Пиксельный дождь: мелкие капли падают по экрану и не мешают кликам.</summary>
public sealed class RainHardship() : RegionHardship(0x4FB3FF, 150)
{
    private FallingField? _field;

    public override HardshipInfo Info { get; } = new("pixelRain", HardshipLevel.Easy, HardshipResources.Screen);

    protected override int FrameMs => 33;

    protected override void Shape(double seconds, ScreenRect area, List<ScreenRect> include, List<ScreenRect> exclude)
    {
        _field ??= new FallingField(new Random(), FallSettings.Rain, area);
        _field.Resize(area);
        _field.Step(seconds, include);
    }

    protected override void Finish() => _field = null;
}

/// <summary>Снегопад: крупные пиксельные снежинки медленно падают и покачиваются.</summary>
public sealed class SnowHardship() : RegionHardship(0xFFFFFF, 220)
{
    private FallingField? _field;

    public override HardshipInfo Info { get; } = new("snow", HardshipLevel.Easy, HardshipResources.Screen);

    protected override int FrameMs => 33;

    protected override void Shape(double seconds, ScreenRect area, List<ScreenRect> include, List<ScreenRect> exclude)
    {
        _field ??= new FallingField(new Random(), FallSettings.Snow, area);
        _field.Resize(area);
        _field.Step(seconds, include);
    }

    protected override void Finish() => _field = null;
}

/// <summary>Монетная пыль: за курсором летят золотые пиксели.</summary>
public sealed class CoinDustHardship() : RegionHardship(0xFFCF4A, 255)
{
    private CoinDust? _dust;

    public override HardshipInfo Info { get; } = new("coinDust", HardshipLevel.Easy, HardshipResources.Screen);

    protected override void Shape(double seconds, ScreenRect area, List<ScreenRect> include, List<ScreenRect> exclude)
    {
        _dust ??= new CoinDust(new Random());
        _dust.Step(seconds, CursorControl.Position(), include);
    }

    protected override void Finish() => _dust = null;
}

/// <summary>Усложнение с картинкой во весь рабочий стол. Кадры идут ступеньками, как в пиксельной анимации.</summary>
public abstract class BackdropHardship<TArt> : OverlayHardship
    where TArt : BackdropArt
{
    private double _sinceFrame;

    protected TArt? Art { get; private set; }

    /// <summary>Сколько секунд держится кадр картинки.</summary>
    protected abstract double FrameSeconds { get; }

    protected abstract IReadOnlyList<RegionOverlay> Windows { get; }

    protected abstract TArt CreateArt(ScreenRect area);

    protected abstract void StepArt(TArt art, double seconds);

    /// <summary>Раскладывает формы окон. <paramref name="redrawn"/> — сменился кадр картинки.</summary>
    protected abstract void Arrange(double seconds, ScreenRect area, bool redrawn);

    protected override void Tick(double seconds)
    {
        _sinceFrame += seconds;
        var area = RegionOverlay.VirtualScreen();
        var redrawn = false;
        if (Art is null || Art.Area != area)
        {
            // Первый кадр или монитор подключили, отключили.
            Art = CreateArt(area);
            foreach (var window in Windows)
            {
                window.SetTexture(Art.Width, Art.Height, BackdropArt.Scale);
            }

            redrawn = true;
        }
        else if (_sinceFrame >= FrameSeconds)
        {
            StepArt(Art, _sinceFrame);
            redrawn = true;
        }

        if (redrawn)
        {
            _sinceFrame = 0;
            foreach (var window in Windows)
            {
                window.Draw(Art.Pixels, Art.Full);
            }
        }

        Arrange(seconds, area, redrawn);
    }

    protected override void Finish() => Art = null;
}

/// <summary>Сумерки: весь экран заметно темнее, под ним проступает вечернее небо.</summary>
public sealed class TwilightHardship : BackdropHardship<DuskArt>
{
    public const byte Opacity = 132;

    private readonly List<RegionOverlay> _windows = [];

    public override HardshipInfo Info { get; } = new("twilight", HardshipLevel.Easy, HardshipResources.Screen);

    protected override int FrameMs => 100;

    protected override double FrameSeconds => 0.4;

    protected override IReadOnlyList<RegionOverlay> Windows => _windows;

    protected override void Create()
    {
        _windows.Clear();
        _windows.Add(Overlay.CreateRegion(0x14121F, Opacity));
    }

    protected override DuskArt CreateArt(ScreenRect area) =>
        new(area, TestScreen.Find() is { } test ? [test.Bounds] : [.. Desktop.Screens().Select(screen => screen.Bounds)], new Random());

    protected override void StepArt(DuskArt art, double seconds) => art.Step(seconds);

    protected override void Arrange(double seconds, ScreenRect area, bool redrawn)
    {
        if (redrawn)
        {
            _windows[0].SetShape([area]);
        }
    }
}

/// <summary>Туман: плывущие клубы закрывают экран, кроме области вокруг курсора с рваным прозрачным краем.</summary>
public sealed class FogHardship : BackdropHardship<FogArt>
{
    public const int Radius = 220;
    public const int Block = 6;

    /// <summary>Кольца края снаружи внутрь: доля радиуса, где кольцо кончается, и его плотность.</summary>
    internal static readonly (double Inner, byte Alpha)[] Layers = [(1.1, 242), (0.98, 185), (0.86, 115), (0.74, 55)];

    private readonly List<RegionOverlay> _windows = [];
    private SightHole? _hole;
    private ScreenPoint _shownAt;

    public override HardshipInfo Info { get; } = new("fog", HardshipLevel.Medium, HardshipResources.Screen);

    protected override int FrameMs => 25;

    protected override double FrameSeconds => 0.15;

    protected override IReadOnlyList<RegionOverlay> Windows => _windows;

    protected override void Create()
    {
        _windows.Clear();
        _windows.AddRange(Layers.Select(layer => Overlay.CreateRegion(0xA89FC4, layer.Alpha)));
        _hole = new SightHole(Radius, Block, 0.12, new Random());
    }

    protected override FogArt CreateArt(ScreenRect area) => new(area, new Random());

    protected override void StepArt(FogArt art, double seconds) => art.Step(seconds);

    protected override void Arrange(double seconds, ScreenRect area, bool redrawn)
    {
        _hole!.Step(seconds);
        var cursor = CursorControl.Position();
        if (!redrawn && !_hole.Closing && cursor == _shownAt)
        {
            return;
        }

        _shownAt = cursor;
        SightRings.Show(_windows, [.. Layers.Select(layer => layer.Inner)], _hole, cursor, area);
    }
}

/// <summary>Кольца мягкого края: каждое окно закрывает место от своей внутренней границы до границы соседа снаружи.</summary>
internal static class SightRings
{
    public static void Show(IReadOnlyList<RegionOverlay> windows, IReadOnlyList<double> inner, SightHole hole, ScreenPoint cursor, ScreenRect area)
    {
        IReadOnlyCollection<ScreenRect> outer = [area];
        for (var i = 0; i < windows.Count; i++)
        {
            var next = hole.Shape(cursor, inner[i]);
            windows[i].SetShape(outer, next);
            outer = next;
        }
    }
}

/// <summary>Без очков: весь экран, вместе с HUD, немного размыт, как при плохом зрении. Кликам это не мешает.</summary>
public sealed class NoGlassesHardship : OverlayHardship
{
    /// <summary>Сила размытия: крупное узнаётся, мелкий текст приходится разбирать.</summary>
    public const byte Strength = 232;

    private BlurOverlay? _blur;
    private ScreenRect _shown;

    public override HardshipInfo Info { get; } = new("noGlasses", HardshipLevel.Medium, HardshipResources.Screen);

    protected override void Create()
    {
        _shown = default;
        _blur = Overlay.CreateBlur(Strength);
    }

    protected override void Tick(double seconds)
    {
        // Монитор могли подключить или отключить.
        var area = RegionOverlay.VirtualScreen();
        if (area != _shown)
        {
            _shown = area;
            _blur?.Show(area);
        }
    }

    protected override void Finish() => _blur = null;
}

/// <summary>Темнота: видно только маленький круг вокруг курсора, будто в руке фонарь. Из тьмы иногда смотрят глаза.</summary>
public sealed class DarknessHardship : OverlayHardship
{
    public const int Radius = 110;
    public const int Block = 6;

    private const int EyePairs = 4;
    private const double FlickerSeconds = 0.09;

    internal static readonly (double Inner, byte Alpha)[] Layers = [(1.12, 250), (0.98, 205), (0.84, 130), (0.68, 60)];

    private readonly List<RegionOverlay> _windows = [];
    private readonly List<(DarkEyes Eyes, SpriteOverlay Sprite)> _eyes = [];
    private Random _random = new();
    private RegionOverlay? _glow;
    private SightHole? _hole;
    private double _sinceFlicker;
    private double _flicker;
    private ScreenPoint _shownAt;

    public override HardshipInfo Info { get; } = new("darkness", HardshipLevel.Hard, HardshipResources.Screen);

    protected override void Create()
    {
        _random = new Random();
        _windows.Clear();
        _eyes.Clear();
        _windows.AddRange(Layers.Select(layer => Overlay.CreateRegion(0x0D0B16, layer.Alpha)));
        _glow = Overlay.CreateRegion(0xF09A27, 30);
        _hole = new SightHole(Radius, Block, 0.05, _random);
        for (var i = 0; i < EyePairs; i++)
        {
            _eyes.Add((new DarkEyes(_random), Overlay.CreateSprite(null)));
        }
    }

    protected override void Tick(double seconds)
    {
        _sinceFlicker += seconds;
        var flickered = _sinceFlicker >= FlickerSeconds;
        if (flickered)
        {
            _sinceFlicker = 0;
            _flicker = (_flicker * 0.6) + ((_random.NextDouble() - 0.5) * 0.07);
        }

        var area = RegionOverlay.VirtualScreen();
        var cursor = CursorControl.Position();
        _hole!.Step(seconds, _flicker);
        if (flickered || _hole.Closing || cursor != _shownAt)
        {
            // Пока мышь стоит, хватает редкого дрожания света: формы больших окон дороги.
            _shownAt = cursor;
            SightRings.Show(_windows, [.. Layers.Select(layer => layer.Inner)], _hole, cursor, area);
            _glow!.SetShape(_hole.Shape(cursor, 0.98));
        }

        foreach (var (eyes, sprite) in _eyes)
        {
            if (eyes.Step(seconds, area, cursor, (int)_hole.Radius) is { } picture)
            {
                sprite.Show(picture.Pixels, picture.Width, picture.Height, DarkEyes.Scale, eyes.Position);
            }
            else
            {
                sprite.Hide();
            }
        }
    }

    protected override void Finish()
    {
        _windows.Clear();
        _eyes.Clear();
        _glow = null;
        _hole = null;
    }
}
