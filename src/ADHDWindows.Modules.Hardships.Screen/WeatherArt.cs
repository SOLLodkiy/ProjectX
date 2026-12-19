using ADHDWindows.Core.Display;

namespace ADHDWindows.Modules.Hardships.Screen;

/// <summary>Картинка на весь рабочий стол крупными пикселями: основа тумана и вечернего неба.</summary>
public abstract class BackdropArt(ScreenRect area)
{
    /// <summary>Сколько пикселей экрана занимает точка картинки.</summary>
    public const int Scale = 6;

    // Порядок 4×4: границы цветов рассыпаются пиксельной сеткой, а не ложатся ровными линиями.
    private static readonly int[] Bayer = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    public ScreenRect Area { get; } = area;

    public int Width { get; } = (area.Width + Scale - 1) / Scale;

    public int Height { get; } = (area.Height + Scale - 1) / Scale;

    public uint[] Pixels { get; } = new uint[((area.Width + Scale - 1) / Scale) * ((area.Height + Scale - 1) / Scale)];

    public ScreenRect Full => new(0, 0, Width, Height);

    /// <summary>Цвет из полосы <paramref name="colors"/> для значения 0…1.</summary>
    protected static uint Pick(uint[] colors, double value, int x, int y)
    {
        var dither = ((Bayer[((y & 3) * 4) + (x & 3)] + 0.5) / 16) - 0.5;
        return colors[Math.Clamp((int)((value * colors.Length) + (dither * 0.9)), 0, colors.Length - 1)];
    }
}

/// <summary>Туман: два слоя клубов плывут с разной скоростью, поэтому рисунок всё время меняется.</summary>
public sealed class FogArt : BackdropArt
{
    private const int Tile = 256;
    private const double NearSpeed = 5;
    private const double FarSpeed = 2.2;

    private static readonly uint[] Bands = [0xFF6F678F, 0xFF837BA4, 0xFF978EB6, 0xFFA89FC4, 0xFFBAB2D2, 0xFFCFC9E0];

    private readonly float[] _noise;
    private double _time;

    public FogArt(ScreenRect area, Random random)
        : base(area)
    {
        _noise = Clouds(random);
        Step(0);
    }

    public void Step(double seconds)
    {
        _time += seconds;
        var near = (int)(_time * NearSpeed);
        var far = (int)(_time * FarSpeed);
        for (var y = 0; y < Height; y++)
        {
            // По вертикали рисунок сжат вдвое: клубы вытянуты, как настоящие полосы тумана.
            var nearRow = ((y * 2) & (Tile - 1)) * Tile;
            var farRow = (((y * 3 / 2) + 97) & (Tile - 1)) * Tile;
            var row = y * Width;
            for (var x = 0; x < Width; x++)
            {
                var value = (_noise[nearRow + ((x + near) & (Tile - 1))] * 0.55) + (_noise[farRow + ((x - far + (Tile * 64)) & (Tile - 1))] * 0.45);
                Pixels[row + x] = Pick(Bands, ((value - 0.5) * 1.5) + 0.5, x, y);
            }
        }
    }

    /// <summary>Бесшовный шум из трёх размеров клубов, значения 0…1.</summary>
    private static float[] Clouds(Random random)
    {
        var result = new float[Tile * Tile];
        foreach (var (cell, weight) in new[] { (64, 0.5), (32, 0.3), (16, 0.2) })
        {
            var size = Tile / cell;
            var knots = Enumerable.Range(0, size * size).Select(_ => random.NextDouble()).ToArray();
            for (var y = 0; y < Tile; y++)
            {
                for (var x = 0; x < Tile; x++)
                {
                    var (left, top) = (x / cell, y / cell);
                    var tx = Smooth((x % cell) / (double)cell);
                    var ty = Smooth((y % cell) / (double)cell);
                    var upper = (Knot(left, top) * (1 - tx)) + (Knot(left + 1, top) * tx);
                    var lower = (Knot(left, top + 1) * (1 - tx)) + (Knot(left + 1, top + 1) * tx);
                    result[(y * Tile) + x] += (float)(((upper * (1 - ty)) + (lower * ty)) * weight);
                }
            }

            double Knot(int x, int y) => knots[((y % size) * size) + (x % size)];
        }

        return result;

        static double Smooth(double t) => t * t * (3 - (2 * t));
    }
}

/// <summary>Вечернее небо: тёмный градиент, мерцающие звёзды и месяц.</summary>
public sealed class DuskArt : BackdropArt
{
    private const int MoonRadius = 8;

    private static readonly uint[] Sky = [0xFF0B0A1C, 0xFF100D26, 0xFF171130, 0xFF1F1437, 0xFF29183C, 0xFF331B3E];

    private readonly Random _random;
    private readonly List<(int X, int Y, double Phase, bool Big)> _stars = [];
    private double _time;

    public DuskArt(ScreenRect area, IReadOnlyList<ScreenRect> screens, Random random)
        : base(area)
    {
        _random = random;
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                Pixels[(y * Width) + x] = Background(x, y);
            }
        }

        foreach (var screen in screens)
        {
            DrawMoon(((screen.Left - area.Left) + (screen.Width / 7)) / Scale, ((screen.Top - area.Top) + (screen.Height / 6)) / Scale);
        }

        for (var i = 0; i < Width * Height / 700; i++)
        {
            // Чем ниже к горизонту, тем звёзд меньше.
            var height = random.NextDouble() * random.NextDouble();
            _stars.Add((random.Next(Width), (int)(height * Height * 0.85), random.NextDouble() * Math.PI * 2, random.Next(9) == 0));
        }

        Step(0);
    }

    public void Step(double seconds)
    {
        _time += seconds;
        foreach (var (x, y, phase, big) in _stars)
        {
            var light = Math.Sin((_time * 1.6) + phase);
            var color = light > 0.5 ? Colors.Text : light > -0.4 ? Colors.Mist : Colors.Line;
            Put(x, y, color);
            if (big)
            {
                var ray = light > 0.5 ? Colors.Mist : light > -0.4 ? Colors.Line : Background(x, y);
                Put(x - 1, y, ray);
                Put(x + 1, y, ray);
                Put(x, y - 1, ray);
                Put(x, y + 1, ray);
            }
        }
    }

    private uint Background(int x, int y) => Pick(Sky, y / (double)Height, x, y);

    private void Put(int x, int y, uint color)
    {
        if (x >= 0 && y >= 0 && x < Width && y < Height && !_moon.Contains((x, y)))
        {
            Pixels[(y * Width) + x] = color;
        }
    }

    private readonly HashSet<(int X, int Y)> _moon = [];

    private void DrawMoon(int centerX, int centerY)
    {
        for (var y = -MoonRadius; y <= MoonRadius; y++)
        {
            for (var x = -MoonRadius; x <= MoonRadius; x++)
            {
                var inside = (x * x) + (y * y) <= MoonRadius * MoonRadius;
                var cut = ((x - 4) * (x - 4)) + ((y + 2) * (y + 2)) <= MoonRadius * MoonRadius * 0.8;
                if (inside && !cut)
                {
                    Put(centerX + x, centerY + y, x + y < -6 ? Colors.Text : Colors.Gold);
                    _moon.Add((centerX + x, centerY + y));
                }
            }
        }
    }
}

/// <summary>Место, видное вокруг курсора: неровный круг с мягким краем из нескольких колец.</summary>
public sealed class SightHole(int radius, int block, double wobble, Random random)
{
    private const double OpenSeconds = 1.6;

    private readonly double[] _phases = [.. Enumerable.Range(0, 3).Select(_ => random.NextDouble() * Math.PI * 2)];
    private double _time;

    /// <summary>Радиус сейчас. В начале круг огромный и быстро сужается: туман и тьма подступают.</summary>
    public double Radius { get; private set; } = radius * 8;

    /// <summary>Круг ещё сужается: его нужно рисовать каждый кадр.</summary>
    public bool Closing => _time < OpenSeconds;

    public void Step(double seconds, double flicker = 0)
    {
        _time += seconds;
        var left = Math.Max(0, 1 - (_time / OpenSeconds));
        Radius = radius * (1 + flicker) * (1 + (7 * left * left * left));
    }

    /// <param name="center">Курсор.</param>
    /// <param name="share">Доля радиуса: кольца края — это разность двух таких фигур.</param>
    public List<ScreenRect> Shape(ScreenPoint center, double share)
    {
        var rects = new List<ScreenRect>();
        var size = Radius * share;
        var rows = (int)Math.Ceiling(size * (1 + wobble) / block);
        for (var row = -rows; row < rows; row++)
        {
            var y = (row * block) + (block / 2.0);
            var left = Reach(size, y, -1);
            var right = Reach(size, y, 1);
            if (left + right > 0)
            {
                rects.Add(new ScreenRect(center.X - left, center.Y + (row * block), left + right, block));
            }
        }

        return rects;
    }

    private int Reach(double size, double y, int side)
    {
        // От края внутрь до первой клетки, попавшей в неровный круг.
        for (var column = (int)(size * (1 + wobble) / block); column > 0; column--)
        {
            var x = (column - 0.5) * block;
            var edge = size * (1 + (wobble * Wave(Math.Atan2(y, side * x))));
            if ((x * x) + (y * y) <= edge * edge)
            {
                return column * block;
            }
        }

        return 0;
    }

    private double Wave(double angle) =>
        (Math.Sin((angle * 3) + _phases[0] + (_time * 0.7)) * 0.5)
        + (Math.Sin((angle * 5) + _phases[1] - (_time * 0.9)) * 0.3)
        + (Math.Sin((angle * 8) + _phases[2] + (_time * 1.3)) * 0.2);
}

/// <summary>Глаза в темноте: открываются, моргают и прячутся от света.</summary>
public sealed class DarkEyes(Random random)
{
    public const int Scale = 4;

    private double _left;
    private double _pause = 1.5 + (random.NextDouble() * 4);
    private double _age;
    private Picture _open = Draw(Colors.Gold, false);
    private static readonly Picture Closed = Draw(Colors.Bronze, true);

    public ScreenPoint Position { get; private set; }

    /// <summary>Что показать сейчас. Null — глаз нет.</summary>
    public Picture? Step(double seconds, ScreenRect area, ScreenPoint cursor, int light)
    {
        if (_left <= 0)
        {
            _pause -= seconds;
            var place = new ScreenPoint(
                area.Left + random.Next(Math.Max(1, area.Width - 60)),
                area.Top + random.Next(Math.Max(1, area.Height - 40)));
            if (_pause > 0 || Near(place, cursor, light * 2))
            {
                return null;
            }

            Position = place;
            _left = 2.5 + (random.NextDouble() * 4);
            _age = 0;
            uint[] colors = [Colors.Gold, Colors.Gold, Colors.Green, Colors.Red];
            _open = Draw(colors[random.Next(colors.Length)], false);
        }

        _left -= seconds;
        _age += seconds;
        if (_left <= 0 || Near(Position, cursor, light + 60))
        {
            _left = 0;
            _pause = 2 + (random.NextDouble() * 5);
            return null;
        }

        return _age < 0.12 || _left < 0.12 || _age % 1.9 is > 1.7 and < 1.82 ? Closed : _open;
    }

    private static bool Near(ScreenPoint place, ScreenPoint cursor, int distance)
    {
        var (dx, dy) = ((double)(place.X - cursor.X), (double)(place.Y - cursor.Y));
        return (dx * dx) + (dy * dy) < (double)distance * distance;
    }

    private static Picture Draw(uint color, bool closed) => Picture.FromRows(
        closed
            ? [".........", ".........", "ccc...ccc", "........."]
            : [".cc...cc.", "cwpc.cpwc", "cppc.cppc", ".cc...cc."],
        new Dictionary<char, uint> { ['c'] = color, ['w'] = Colors.White, ['p'] = Colors.Ink });
}
