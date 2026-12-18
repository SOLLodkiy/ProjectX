using ADHDWindows.Core.Display;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Непрозрачная пиксельная картинка сугроба: волны намётов со светом сверху слева, искры и зёрна снега, а у края
/// расчищенного места — освещённая кромка сверху и затенённый срез снизу, поэтому снег выглядит толстым.
/// </summary>
public sealed class SnowArt
{
    /// <summary>Сколько пикселей экрана в точке картинки.</summary>
    public const int Scale = 2;

    /// <summary>Высота видимого среза снега над расчищенным местом, в точках картинки.</summary>
    public const int Face = 9;

    private const int Rim = 2;

    /// <summary>Оттенки снега от света к тени.</summary>
    private static readonly uint[] Tones = [0xFFFFFFFF, 0xFFF7FAFF, 0xFFEAF1FC, 0xFFDAE5F6, 0xFFC7D6EE];

    /// <summary>Срез сугроба сверху вниз: от нависшей кромки к тёмному основанию.</summary>
    private static readonly uint[] FaceTones = [0xFFB4C7E6, 0xFFA3B9DE, 0xFF90A8D3, 0xFF7A93C4];

    /// <summary>Порядок точек 4×4 для пиксельного перехода между оттенками.</summary>
    private static readonly int[] Dither = [0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5];

    private readonly SnowField _snow;
    private readonly uint[] _open;

    public SnowArt(SnowField snow, Random random)
    {
        _snow = snow;
        Width = (snow.Area.Width + Scale - 1) / Scale;
        Height = (snow.Area.Height + Scale - 1) / Scale;
        _open = new uint[Width * Height];
        Paint(random.Next());
        Pixels = (uint[])_open.Clone();
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Картинка целиком, непрозрачная.</summary>
    public uint[] Pixels { get; }

    /// <summary>
    /// Перерисовывает кромку вокруг расчищенного места <paramref name="cleared"/> (в пикселях экрана).
    /// Возвращает изменённую часть картинки.
    /// </summary>
    public ScreenRect Update(ScreenRect cleared)
    {
        var left = Math.Max(0, ((cleared.Left - _snow.Area.Left) / Scale) - Rim - 1);
        var top = Math.Max(0, ((cleared.Top - _snow.Area.Top) / Scale) - Face - 1);
        var right = Math.Min(Width, ((cleared.Right - _snow.Area.Left) / Scale) + Rim + 2);
        var bottom = Math.Min(Height, ((cleared.Bottom - _snow.Area.Top) / Scale) + Rim + 2);
        for (var y = top; y < bottom; y++)
        {
            for (var x = left; x < right; x++)
            {
                Pixels[(y * Width) + x] = Edge(x, y) ?? _open[(y * Width) + x];
            }
        }

        return new ScreenRect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    /// <summary>Цвет у края сугроба или null вдали от него.</summary>
    private uint? Edge(int x, int y)
    {
        if (!IsSnow(x, y))
        {
            return null;
        }

        // Ниже расчищено: виден срез сугроба, к основанию темнее.
        for (var depth = 1; depth <= Face; depth++)
        {
            if (!IsSnow(x, y + depth))
            {
                var tone = (Face - depth) * FaceTones.Length / Face;
                var grain = (Hash(x, y, 17) & 7) == 0 ? 1 : 0;
                return FaceTones[Math.Clamp(tone - grain, 0, FaceTones.Length - 1)];
            }
        }

        // Выше или сбоку расчищено: кромка.
        for (var distance = 1; distance <= Rim; distance++)
        {
            if (!IsSnow(x, y - distance) || !IsSnow(x + distance, y))
            {
                return distance == 1 ? Tones[4] : Tones[0];
            }

            if (!IsSnow(x - distance, y))
            {
                return distance == 1 ? FaceTones[0] : Tones[4];
            }
        }

        return null;
    }

    private bool IsSnow(int x, int y)
    {
        // За краем мониторов снега нет, но кромка там не нужна.
        var screenX = _snow.Area.Left + (x * Scale);
        var screenY = _snow.Area.Top + (y * Scale);
        return x < 0 || y < 0 || screenX >= _snow.Area.Right || screenY >= _snow.Area.Bottom || _snow.IsSnow(screenX, screenY);
    }

    private void Paint(int seed) => Parallel.For(0, Height, y =>
    {
        for (var x = 0; x < Width; x++)
        {
            var here = Relief(x, y, seed);
            var slope = here - Relief(x - 3, y - 4, seed);

            // Склон к свету белее, от света — голубее; низины чуть темнее вершин.
            var shade = 1.5 - (slope * 26) - ((here - 0.5) * 2.2);
            var index = (int)Math.Floor(shade + ((Dither[((y & 3) * 4) + (x & 3)] + 0.5) / 16));
            var color = Tones[Math.Clamp(index, 0, Tones.Length - 1)];
            var noise = Hash(x, y, seed) & 1023;
            _open[(y * Width) + x] = noise switch
            {
                0 => 0xFF9DB6E2,
                < 4 => 0xFFFFFFFF,
                < 12 => Tones[3],
                _ => color,
            };
        }
    });

    /// <summary>Высота намёта в точке, от 0 до 1. Волны вытянуты по горизонтали, как от ветра.</summary>
    private static double Relief(int x, int y, int seed) =>
        (Noise(x / 120.0, y / 55.0, seed) * 0.55)
        + (Noise(x / 46.0, y / 24.0, seed + 1) * 0.3)
        + (Noise(x / 15.0, y / 10.0, seed + 2) * 0.15);

    private static double Noise(double x, double y, int seed)
    {
        var column = (int)Math.Floor(x);
        var row = (int)Math.Floor(y);
        var fx = Smooth(x - column);
        var fy = Smooth(y - row);
        var top = Lerp(Corner(column, row, seed), Corner(column + 1, row, seed), fx);
        var bottom = Lerp(Corner(column, row + 1, seed), Corner(column + 1, row + 1, seed), fx);
        return Lerp(top, bottom, fy);
    }

    private static double Smooth(double value) => value * value * (3 - (2 * value));

    private static double Lerp(double a, double b, double share) => a + ((b - a) * share);

    private static double Corner(int x, int y, int seed) => (Hash(x, y, seed) & 0xFFFF) / 65535.0;

    private static uint Hash(int x, int y, int seed)
    {
        unchecked
        {
            var value = ((uint)x * 374761393u) + ((uint)y * 668265263u) + ((uint)seed * 2246822519u);
            value = (value ^ (value >> 13)) * 1274126177u;
            return value ^ (value >> 16);
        }
    }
}

/// <summary>Комья снега, которые летят из-под лопаты и падают.</summary>
public sealed class SnowSpray(Random random)
{
    public const int Limit = 160;

    private const double Gravity = 900;

    private readonly List<(Vec Position, Vec Velocity, double Life, int Size)> _chunks = [];

    public int Count => _chunks.Count;

    /// <summary>Подбрасывает комья из точки, где копает штык, по ходу лопаты.</summary>
    public void Throw(Vec from, Vec velocity, int cleared)
    {
        for (var i = Math.Min(Math.Min(10, 1 + (cleared / 12)), Limit - _chunks.Count); i > 0; i--)
        {
            var push = (velocity * (0.15 + (random.NextDouble() * 0.25))) + new Vec((random.NextDouble() - 0.5) * 260, -80 - (random.NextDouble() * 240));
            var offset = new Vec((random.NextDouble() - 0.5) * 36, (random.NextDouble() - 0.5) * 36);
            _chunks.Add((from + offset, push, 0.35 + (random.NextDouble() * 0.4), 4 + (random.Next(3) * 2)));
        }
    }

    public void Step(double seconds, List<ScreenRect> shape)
    {
        for (var i = _chunks.Count - 1; i >= 0; i--)
        {
            var (position, velocity, life, size) = _chunks[i];
            velocity += new Vec(0, Gravity * seconds);
            position += velocity * seconds;
            life -= seconds;
            if (life <= 0)
            {
                _chunks.RemoveAt(i);
                continue;
            }

            _chunks[i] = (position, velocity, life, size);
            shape.Add(new ScreenRect((int)position.X / 2 * 2, (int)position.Y / 2 * 2, size, size));
        }
    }
}
