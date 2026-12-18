using ADHDWindows.Core.Display;
using ADHDWindows.Modules.Hardships.Basic;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>Лава на одном мониторе: верхняя строка <paramref name="Surface"/> в пикселях экрана.</summary>
public readonly record struct LavaLevel(ScreenRect Screen, int Surface);

/// <summary>
/// Лава: медленно поднимается от низа каждого монитора до трети его высоты. Потоками управляет владелец.
/// </summary>
public sealed class LavaPool
{
    /// <summary>Доля высоты экрана, выше которой лава не поднимается.</summary>
    public const double MaxShare = 1 / 3.0;

    /// <summary>За сколько секунд лава поднимается до предела, до разброса.</summary>
    public const double RiseSeconds = 75;

    private readonly double _riseSeconds;
    private IReadOnlyList<ScreenRect> _all = [];
    private double _time;

    public LavaPool(IReadOnlyList<ScreenRect> screens, Random random)
    {
        _riseSeconds = new Spread(random).Vary(RiseSeconds);
        Update(screens);
    }

    /// <summary>Мониторы с лавой.</summary>
    public IReadOnlyList<ScreenRect> Screens { get; private set; } = [];

    /// <summary>Какая доля высоты экрана залита сейчас.</summary>
    public double Share => MaxShare * Math.Min(1, _time / _riseSeconds);

    /// <summary>
    /// Запоминает мониторы. Если под монитором стоит другой, его низ — проход вниз, и лавы на нём нет:
    /// иначе она почти отрезала бы один монитор от другого.
    /// </summary>
    public void Update(IReadOnlyList<ScreenRect> screens)
    {
        _all = screens;
        Screens = [.. screens.Where(screen => !screens.Any(other =>
            other.Top >= screen.Bottom && other.Left < screen.Right && other.Right > screen.Left))];
    }

    public void Step(double seconds) => _time += seconds;

    /// <summary>Верхняя строка лавы на мониторе.</summary>
    public int Surface(ScreenRect screen) => screen.Bottom - (int)(screen.Height * Share);

    /// <summary>Уровни на всех мониторах, где лава уже видна.</summary>
    public IReadOnlyList<LavaLevel> Levels() =>
        [.. Screens.Select(screen => new LavaLevel(screen, Surface(screen))).Where(level => level.Surface < level.Screen.Bottom)];

    public bool IsLava(ScreenPoint point)
    {
        foreach (var screen in Screens)
        {
            if (screen.Contains(point))
            {
                return point.Y >= Surface(screen);
            }
        }

        return false;
    }

    /// <summary>Монитор с точкой или null, если она вне мониторов.</summary>
    public ScreenRect? ScreenOf(ScreenPoint point)
    {
        foreach (var screen in _all)
        {
            if (screen.Contains(point))
            {
                return screen;
            }
        }

        return null;
    }

    /// <summary>Точка <paramref name="to"/>, сдвинутая внутрь монитора с <paramref name="from"/>, если она вышла за край рабочего стола.</summary>
    public ScreenPoint Keep(ScreenPoint from, ScreenPoint to)
    {
        if (ScreenOf(to) is not null || ScreenOf(from) is not { } home)
        {
            return to;
        }

        return new ScreenPoint(Math.Clamp(to.X, home.Left, home.Right - 1), Math.Clamp(to.Y, home.Top, home.Bottom - 1));
    }
}
