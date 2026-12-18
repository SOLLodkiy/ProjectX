using ADHDWindows.Core.Display;
using ADHDWindows.Modules.Hardships.Screen;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Картинка лавы крупными пикселями: волны со светлой кромкой, тёмная корка с раскалёнными трещинами, пузыри,
/// которые лопаются брызгами, и искры над поверхностью. Картинка во весь рабочий стол, но меняется только полоса
/// с лавой. Вызывается из одного потока.
/// </summary>
public sealed class LavaArt
{
    /// <summary>Размер «пикселя» лавы.</summary>
    public const int Scale = 4;

    private const int MaxWave = 5;
    private const double Gravity = 340;

    // Порядок порогов 4×4: плавный переход цветов без цветов вне палитры.
    private static readonly int[] Dither = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    private readonly Random _random;
    private readonly double _phase;
    private readonly ScreenRect _area;
    private readonly List<Bubble> _bubbles = [];
    private readonly List<Spark> _sparks = [];
    private double _time;

    public LavaArt(ScreenRect area, Random random)
    {
        _area = area;
        _random = random;
        _phase = random.NextDouble() * Math.PI * 2;
        Width = (area.Width + Scale - 1) / Scale;
        Height = (area.Height + Scale - 1) / Scale;
        Pixels = new uint[Width * Height];
    }

    public int Width { get; }

    public int Height { get; }

    public uint[] Pixels { get; }

    /// <summary>Брызги: их поднимают лопнувшие пузыри и курсор, который вошёл в лаву или вышел из неё.</summary>
    public void Splash(ScreenPoint point, int count)
    {
        for (var i = 0; i < count; i++)
        {
            _sparks.Add(new Spark(point.X, point.Y, _random.Next(-110, 111), -_random.Next(90, 260), 2, true));
        }
    }

    public void Step(double seconds, IReadOnlyList<LavaLevel> levels)
    {
        _time += seconds;
        _bubbles.RemoveAll(bubble => !levels.Any(level => level.Screen == bubble.Screen));
        foreach (var (screen, surface) in levels)
        {
            var depth = screen.Bottom - surface;
            if (depth > 10 * Scale && _bubbles.Count(bubble => bubble.Screen == screen) < screen.Width / 100 && _random.NextDouble() < seconds * 8)
            {
                _bubbles.Add(new Bubble(
                    screen,
                    screen.Left + _random.Next(screen.Width),
                    surface + (depth * (0.3 + (0.7 * _random.NextDouble()))),
                    _random.Next(1, 5),
                    18 + (_random.NextDouble() * 30)));
            }

            if (_random.NextDouble() < seconds * screen.Width / 160)
            {
                _sparks.Add(new Spark(screen.Left + _random.Next(screen.Width), surface - (2 * Scale), 0, -_random.Next(25, 80), 1 + (_random.NextDouble() * 1.6), false));
            }
        }

        for (var i = _bubbles.Count - 1; i >= 0; i--)
        {
            var bubble = _bubbles[i];
            bubble.Y -= bubble.Speed * seconds;
            var surface = levels.First(level => level.Screen == bubble.Screen).Surface;
            if (bubble.Y <= surface)
            {
                _bubbles.RemoveAt(i);
                Splash(new ScreenPoint((int)bubble.X, surface - Scale), 2 + bubble.Radius);
            }
        }

        foreach (var spark in _sparks)
        {
            spark.Life -= seconds;
            spark.SpeedY += spark.Falls ? Gravity * seconds : 0;
            spark.X += (spark.Falls ? spark.SpeedX : Math.Sin((_time * 3) + spark.SpeedY) * 22) * seconds;
            spark.Y += spark.SpeedY * seconds;
        }

        _sparks.RemoveAll(spark => spark.Life <= 0 || (spark.Falls && spark.SpeedY > 0 && levels.Any(level =>
            spark.X >= level.Screen.Left && spark.X < level.Screen.Right && spark.Y >= level.Surface)));
    }

    /// <summary>
    /// Рисует кадр. <paramref name="shape"/> — видимая форма в пикселях экрана, <paramref name="redrawn"/> — какие части
    /// картинки изменились. Волна поднимается только вверх от поверхности, поэтому нарисованная лава закрывает
    /// всё место, где курсор вязнет.
    /// </summary>
    public void Draw(IReadOnlyList<LavaLevel> levels, List<ScreenRect> shape, List<ScreenRect> redrawn)
    {
        foreach (var level in levels)
        {
            DrawBody(level, shape, redrawn);
        }

        foreach (var spark in _sparks)
        {
            var screen = levels.FirstOrDefault(level => level.Screen.Contains(new ScreenPoint((int)spark.X, (int)spark.Y))).Screen;
            if (screen.Width == 0)
            {
                continue;
            }

            var cell = new ScreenRect(CellX((int)spark.X), CellY((int)spark.Y), 1, 1);
            Pixels[(cell.Top * Width) + cell.Left] = spark.Falls ? Colors.Amber : spark.Life > 0.8 ? Colors.Gold : spark.Life > 0.4 ? Colors.Amber : Colors.Red;
            redrawn.Add(cell);
            if (Clip(Pixel(cell), screen) is { } rect)
            {
                shape.Add(rect);
            }
        }
    }

    /// <summary>Свечение над поверхностью: полоса высотой <paramref name="height"/>, которая слегка «дышит».</summary>
    public void Glow(IReadOnlyList<LavaLevel> levels, int height, List<ScreenRect> shape)
    {
        var breath = (int)Math.Round(Math.Sin(_time * 1.3) * 1.5) * Scale;
        foreach (var (screen, surface) in levels)
        {
            if (Clip(new ScreenRect(screen.Left, surface - height - breath, screen.Width, height + breath), screen) is { } rect)
            {
                shape.Add(rect);
            }
        }
    }

    private void DrawBody(LavaLevel level, List<ScreenRect> shape, List<ScreenRect> redrawn)
    {
        var (screen, surface) = level;
        var left = CellX(screen.Left);
        var right = CellX(screen.Right - 1) + 1;
        var line = CellY(surface);
        var bottom = CellY(screen.Bottom - 1) + 1;
        var first = Math.Max(0, line - MaxWave);

        // Узор привязан к поверхности: он поднимается вместе с лавой.
        var rowWarp = new double[bottom - first];
        var rowFlow = new double[bottom - first];
        for (var y = first; y < bottom; y++)
        {
            var depth = y - line;
            rowWarp[y - first] = 1.7 * Math.Sin((depth * 0.13) - (_time * 0.5));
            rowFlow[y - first] = (depth * 0.2) - (_time * 0.45);
        }

        var runStart = left;
        var runTop = -1;
        for (var x = left; x < right; x++)
        {
            var wave = 2.4 + (1.5 * Math.Sin((_time * 1.6) + (x * 0.05) + _phase)) + (1.1 * Math.Sin((x * 0.13) - (_time * 2.4)));
            var top = Math.Max(0, line - Math.Clamp((int)Math.Round(wave), 1, MaxWave));
            var columnWarp = 1.9 * Math.Sin((x * 0.045) + (_time * 0.2) + _phase);
            var columnFlow = (x * 0.07) + (_time * 0.3);
            for (var y = top; y < bottom; y++)
            {
                var depth = y - top;
                Pixels[(y * Width) + x] = depth switch
                {
                    0 => line - top >= 4 ? Colors.Text : Colors.Gold,
                    1 => Colors.Gold,
                    2 or 3 => Colors.Amber,
                    _ => Body(x, y, depth, columnFlow + rowWarp[y - first], rowFlow[y - first] + columnWarp),
                };
            }

            if (top != runTop)
            {
                AddRun(x);
                (runStart, runTop) = (x, top);
            }
        }

        AddRun(right);
        redrawn.Add(new ScreenRect(left, first, right - left, bottom - first));
        foreach (var bubble in _bubbles)
        {
            if (bubble.Screen == screen)
            {
                DrawBubble(bubble, line + 2, left, right, bottom);
            }
        }

        void AddRun(int end)
        {
            if (runTop >= 0 && Clip(Pixel(new ScreenRect(runStart, runTop, end - runStart, bottom - runTop)), screen) is { } rect)
            {
                shape.Add(rect);
            }
        }
    }

    private static uint Body(int x, int y, int depth, double a, double b)
    {
        // Трещины идут там, где две волны гасят друг друга; у поверхности жарче.
        var cold = Math.Abs(Math.Sin(a) + Math.Sin(b)) / 2;
        cold += ((Dither[((y & 3) * 4) + (x & 3)] / 16.0) - 0.5) * 0.12;
        cold -= 0.3 * Math.Exp(-depth / 5.0);
        return cold switch
        {
            < 0.03 => Colors.Gold,
            < 0.09 => Colors.Amber,
            < 0.21 => Colors.Red,
            < 0.68 => Colors.RedDark,
            _ => Colors.Bronze,
        };
    }

    private void DrawBubble(Bubble bubble, int top, int left, int right, int bottom)
    {
        var centerX = CellX((int)bubble.X);
        var centerY = CellY((int)bubble.Y);
        var radius = bubble.Radius;
        for (var y = -radius; y <= radius; y++)
        {
            for (var x = -radius; x <= radius; x++)
            {
                var distance = (x * x) + (y * y);
                var (cellX, cellY) = (centerX + x, centerY + y);
                if (distance > (radius * radius) + 1 || cellX < left || cellX >= right || cellY < top || cellY >= bottom)
                {
                    continue;
                }

                var edge = distance > (radius - 1) * (radius - 1);
                var shine = x < 0 && y < 0 && edge;
                Pixels[(cellY * Width) + cellX] = shine ? Colors.Text : edge ? Colors.Gold : Colors.Amber;
            }
        }
    }

    private int CellX(int x) => Math.Clamp((x - _area.Left) / Scale, 0, Width - 1);

    private int CellY(int y) => Math.Clamp((y - _area.Top) / Scale, 0, Height - 1);

    private ScreenRect Pixel(ScreenRect cells) =>
        new(_area.Left + (cells.Left * Scale), _area.Top + (cells.Top * Scale), cells.Width * Scale, cells.Height * Scale);

    private static ScreenRect? Clip(ScreenRect rect, ScreenRect screen)
    {
        var left = Math.Max(rect.Left, screen.Left);
        var top = Math.Max(rect.Top, screen.Top);
        var width = Math.Min(rect.Right, screen.Right) - left;
        var height = Math.Min(rect.Bottom, screen.Bottom) - top;
        return width > 0 && height > 0 ? new ScreenRect(left, top, width, height) : null;
    }

    private sealed class Bubble(ScreenRect screen, double x, double y, int radius, double speed)
    {
        public ScreenRect Screen => screen;

        public double X => x;

        public double Y { get; set; } = y;

        public int Radius => radius;

        public double Speed => speed;
    }

    private sealed class Spark(double x, double y, double speedX, double speedY, double life, bool falls)
    {
        public double X { get; set; } = x;

        public double Y { get; set; } = y;

        public double SpeedX => speedX;

        public double SpeedY { get; set; } = speedY;

        public double Life { get; set; } = life;

        /// <summary>Капля падает обратно, искра улетает вверх.</summary>
        public bool Falls => falls;
    }
}
