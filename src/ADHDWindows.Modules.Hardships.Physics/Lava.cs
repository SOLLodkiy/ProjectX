using ADHDWindows.Core.Display;
using ADHDWindows.Modules.Hardships.Basic;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Лава: медленно поднимается от низа каждого монитора до трети его высоты. Курсору туда нельзя, он упирается
/// в поверхность. Потоками управляет владелец.
/// </summary>
public sealed class LavaPool
{
    /// <summary>Доля высоты экрана, выше которой лава не поднимается.</summary>
    public const double MaxShare = 1 / 3.0;

    /// <summary>За сколько секунд лава поднимается до предела, до разброса.</summary>
    public const double RiseSeconds = 75;

    /// <summary>Размер «пикселя» лавы.</summary>
    public const int Block = 8;

    private const int Column = 4 * Block;

    private readonly double _riseSeconds;
    private readonly double _phase;
    private IReadOnlyList<ScreenRect> _all = [];
    private double _time;

    public LavaPool(IReadOnlyList<ScreenRect> screens, Random random)
    {
        _riseSeconds = new Spread(random).Vary(RiseSeconds);
        _phase = random.NextDouble() * Math.PI * 2;
        Update(screens);
    }

    /// <summary>Мониторы с лавой.</summary>
    public IReadOnlyList<ScreenRect> Screens { get; private set; } = [];

    /// <summary>Какая доля высоты экрана залита сейчас.</summary>
    public double Share => MaxShare * Math.Min(1, _time / _riseSeconds);

    /// <summary>
    /// Запоминает мониторы. Если под монитором стоит другой, его низ — проход вниз, и лавы на нём нет:
    /// иначе она отрезала бы один монитор от другого.
    /// </summary>
    public void Update(IReadOnlyList<ScreenRect> screens)
    {
        _all = screens;
        Screens = [.. screens.Where(screen => !screens.Any(other =>
            other.Top >= screen.Bottom && other.Left < screen.Right && other.Right > screen.Left))];
    }

    public void Step(double seconds) => _time += seconds;

    /// <summary>Верхняя строка лавы на мониторе: сюда курсору уже нельзя.</summary>
    public int Surface(ScreenRect screen) => screen.Bottom - (int)(screen.Height * Share);

    /// <summary>
    /// Куда поставить курсор вместо <paramref name="target"/>, или null, если туда можно. Точка за краем экрана
    /// (движение мыши не обрезано) относится к монитору, где курсор был.
    /// </summary>
    public ScreenPoint? Confine(ScreenPoint current, ScreenPoint target)
    {
        var point = target;
        if (!_all.Any(screen => screen.Contains(target)))
        {
            var home = _all.FirstOrDefault(screen => screen.Contains(current));
            if (home == default)
            {
                return null;
            }

            point = new ScreenPoint(
                Math.Clamp(target.X, home.Left, home.Right - 1),
                Math.Clamp(target.Y, home.Top, home.Bottom - 1));
        }

        var lava = Screens.FirstOrDefault(screen => screen.Contains(point));
        return lava != default && point.Y >= Surface(lava) ? new ScreenPoint(point.X, Surface(lava) - 1) : null;
    }

    /// <summary>
    /// Картинка лавы прямоугольниками: тело, светлая кромка и пузыри в теле. Волна поднимается только вверх
    /// от поверхности, поэтому нарисованная лава всегда закрывает всё, куда курсору нельзя.
    /// </summary>
    public void Draw(List<ScreenRect> body, List<ScreenRect> crust, List<ScreenRect> bubbles)
    {
        foreach (var screen in Screens)
        {
            var surface = Surface(screen);
            if (surface >= screen.Bottom)
            {
                continue;
            }

            body.Add(new ScreenRect(screen.Left, surface, screen.Width, screen.Bottom - surface));
            for (var x = screen.Left; x < screen.Right; x += Column)
            {
                var wave = Math.Sin((_time * 1.6) + (x * 0.011) + _phase) + (0.6 * Math.Sin((x * 0.031) - (_time * 2.3)));
                var height = wave > 0.7 ? 2 * Block : wave > -0.3 ? Block : Block / 2;
                crust.Add(new ScreenRect(x, surface - height, Math.Min(Column, screen.Right - x), height));
            }

            // Пузыри всплывают с разной скоростью по постоянным столбцам и исчезают у поверхности.
            var depth = screen.Bottom - surface;
            for (var i = 0; i * 90 < screen.Width; i++)
            {
                var size = (1 + (i * 7 % 3)) * Block;
                var speed = 18 + (i * 13 % 23);
                var travel = ((_time * speed) + (i * 137)) % (screen.Height * MaxShare);
                var rise = (int)(travel / Block) * Block;
                if (rise >= size && rise + Block < depth)
                {
                    var left = screen.Left + (i * 90) + (i * 53 % 60);
                    bubbles.Add(new ScreenRect(left, screen.Bottom - rise, Math.Min(size, screen.Right - left), size));
                }
            }
        }

        bubbles.RemoveAll(bubble => bubble.Width <= 0);
    }
}
