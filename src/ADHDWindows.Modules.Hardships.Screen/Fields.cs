using ADHDWindows.Core.Display;

namespace ADHDWindows.Modules.Hardships.Screen;

/// <summary>Пиксельные фигуры из прямоугольников для оверлеев.</summary>
public static class PixelShapes
{
    /// <summary>
    /// Круг из полос высотой <paramref name="block"/>, края ступеньками по <paramref name="block"/> пикселей —
    /// так дыра в тумане и темноте выглядит пиксельной.
    /// </summary>
    public static List<ScreenRect> Circle(ScreenPoint center, int radius, int block)
    {
        block = Math.Max(1, block);
        var rects = new List<ScreenRect>();
        var rows = radius / block;
        for (var row = -rows; row < rows; row++)
        {
            // Середина полосы: так круг симметричен сверху и снизу.
            var middle = ((row * block) + (block / 2.0)) / radius;
            var half = (int)(Math.Sqrt(Math.Max(0, 1 - (middle * middle))) * radius / block) * block;
            if (half > 0)
            {
                rects.Add(new ScreenRect(center.X - half, center.Y + (row * block), half * 2, block));
            }
        }

        return rects;
    }
}

/// <summary>Падающие частицы для дождя и снега. Потоками управляет владелец.</summary>
public sealed class FallingField
{
    private readonly Random _random;
    private readonly FallSettings _settings;
    private const double SplashLife = 0.22;

    private readonly List<Particle> _particles = [];
    private readonly List<(double X, double Age)> _splashes = [];
    private ScreenRect _area;
    private double _time;

    public FallingField(Random random, FallSettings settings, ScreenRect area)
    {
        _random = random;
        _settings = settings;
        Resize(area);
    }

    public int Count => _particles.Count;

    /// <summary>Подстраивает число частиц под площадь экрана: плотность одинакова на любом мониторе.</summary>
    public void Resize(ScreenRect area)
    {
        if (area == _area)
        {
            return;
        }

        _area = area;
        var count = (int)Math.Clamp((long)area.Width * area.Height / _settings.AreaPerParticle, 20, _settings.MaxCount);
        while (_particles.Count > count)
        {
            _particles.RemoveAt(_particles.Count - 1);
        }

        while (_particles.Count < count)
        {
            _particles.Add(Spawn(anywhere: true));
        }
    }

    public void Step(double seconds, List<ScreenRect> output)
    {
        _time += seconds;
        for (var i = 0; i < _particles.Count; i++)
        {
            var particle = _particles[i];
            particle.Y += particle.Speed * seconds;
            particle.X += _settings.Slant * seconds;
            if (particle.Y > _area.Bottom || particle.X > _area.Right + 50 || particle.X < _area.Left - 50)
            {
                if (_settings.Splashes && particle.Y > _area.Bottom)
                {
                    _splashes.Add((particle.X, 0));
                }

                particle = Spawn(anywhere: false);
            }

            _particles[i] = particle;
            var sway = _settings.Sway > 0 ? Math.Sin((_time * 1.7) + particle.Phase) * _settings.Sway : 0;
            _settings.Draw((int)(particle.X + sway), (int)particle.Y, particle.Depth, output);
        }

        for (var i = _splashes.Count - 1; i >= 0; i--)
        {
            var (x, age) = (_splashes[i].X, _splashes[i].Age + seconds);
            if (age >= SplashLife)
            {
                _splashes.RemoveAt(i);
                continue;
            }

            // Две капельки разлетаются в стороны по дуге.
            _splashes[i] = (x, age);
            var t = age / SplashLife;
            var side = 3 + (int)(t * 12);
            var y = _area.Bottom - 5 - (int)(Math.Sin(t * Math.PI) * 14);
            output.Add(new ScreenRect((int)x - side, y, 3, 3));
            output.Add(new ScreenRect((int)x + side, y, 3, 3));
        }
    }

    private Particle Spawn(bool anywhere)
    {
        // Ближние частицы крупнее и падают быстрее: у осадков появляется глубина.
        var depth = _random.NextDouble();
        return new Particle
        {
            X = _area.Left - (_settings.Slant * 0.5) + (_random.NextDouble() * _area.Width),
            Y = anywhere ? _area.Top + (_random.NextDouble() * _area.Height) : _area.Top - _settings.Height - (_random.NextDouble() * 60),
            Speed = _settings.MinSpeed + (depth * (_settings.MaxSpeed - _settings.MinSpeed)),
            Phase = _random.NextDouble() * Math.PI * 2,
            Depth = depth,
        };
    }

    private struct Particle
    {
        public double X;
        public double Y;
        public double Speed;
        public double Phase;
        public double Depth;
    }
}

/// <summary>Параметры падающих частиц: наибольший размер в пикселях, скорость в пикселях в секунду, плотность.</summary>
public sealed record FallSettings(int Width, int Height, double MinSpeed, double MaxSpeed, double Slant, double Sway, long AreaPerParticle, int MaxCount, bool Splashes)
{
    public static readonly FallSettings Rain = new(3, 20, 600, 1050, 90, 0, 9_000, 700, true);

    public static readonly FallSettings Snow = new(15, 15, 40, 120, 10, 18, 22_000, 300, false);

    private const int Dot = 3;

    /// <param name="depth">0 — далеко, 1 — у самого экрана.</param>
    public void Draw(int x, int y, double depth, List<ScreenRect> output)
    {
        if (Splashes)
        {
            output.Add(new ScreenRect(x, y, depth < 0.5 ? Width - 1 : Width, (int)(Height * (0.4 + (depth * 0.6)))));
            return;
        }

        if (depth < 0.45)
        {
            output.Add(new ScreenRect(x, y, Dot + 1, Dot + 1));
        }
        else if (depth < 0.8)
        {
            output.Add(new ScreenRect(x + Dot, y, Dot, Dot * 3));
            output.Add(new ScreenRect(x, y + Dot, Dot * 3, Dot));
        }
        else
        {
            // Крупная снежинка 5×5: крест и четыре луча по углам.
            output.Add(new ScreenRect(x + (Dot * 2), y, Dot, Height));
            output.Add(new ScreenRect(x, y + (Dot * 2), Width, Dot));
            foreach (var (column, row) in Corners)
            {
                output.Add(new ScreenRect(x + (column * Dot), y + (row * Dot), Dot, Dot));
            }
        }
    }

    private static readonly (int Column, int Row)[] Corners = [(1, 1), (3, 1), (1, 3), (3, 3)];
}

/// <summary>
/// Монетная пыль: за движущимся курсором сыплются золотые частицы, которые падают и уменьшаются.
/// Потоками управляет владелец.
/// </summary>
public sealed class CoinDust(Random random)
{
    public const double Life = 0.9;
    public const double SpawnDistance = 10;
    public const int MaxCount = 160;
    public const int Size = 6;

    private readonly List<Grain> _grains = [];
    private ScreenPoint? _last;
    private double _travel;

    public int Count => _grains.Count;

    public void Step(double seconds, ScreenPoint cursor, List<ScreenRect> output)
    {
        if (_last is { } last)
        {
            var dx = cursor.X - last.X;
            var dy = cursor.Y - last.Y;
            _travel += Math.Sqrt((dx * dx) + (dy * dy));
            while (_travel >= SpawnDistance && _grains.Count < MaxCount)
            {
                _travel -= SpawnDistance;
                _grains.Add(new Grain
                {
                    // Частицы появляются чуть позади и сбоку от острия стрелки.
                    X = cursor.X + 4 + random.Next(-6, 7),
                    Y = cursor.Y + 10 + random.Next(-4, 9),
                    Vx = (random.NextDouble() - 0.5) * 120,
                    Vy = -40 - (random.NextDouble() * 80),
                    Age = 0,
                });
            }

            _travel = Math.Min(_travel, SpawnDistance);
        }

        _last = cursor;
        for (var i = _grains.Count - 1; i >= 0; i--)
        {
            var grain = _grains[i];
            grain.Age += seconds;
            if (grain.Age >= Life)
            {
                _grains.RemoveAt(i);
                continue;
            }

            grain.Vy += 600 * seconds;
            grain.X += grain.Vx * seconds;
            grain.Y += grain.Vy * seconds;
            _grains[i] = grain;
            var size = Math.Max(2, (int)Math.Round(Size * (1 - (grain.Age / Life))));
            output.Add(new ScreenRect((int)grain.X, (int)grain.Y, size, size));
        }
    }

    private struct Grain
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Age;
    }
}
