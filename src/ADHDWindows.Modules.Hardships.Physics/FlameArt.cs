using ADHDWindows.Core.Display;
using ADHDWindows.Modules.Hardships.Screen;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Огонь вокруг стрелки: горит её силуэт, пламя поднимается и отклоняется назад от бега, после огня идёт дым.
/// Сама стрелка не меняется — её рисует система поверх пламени. Вызывается из одного потока.
/// </summary>
public sealed class FlameArt
{
    public const int Scale = 3;

    /// <summary>Сколько секунд идёт дым после огня.</summary>
    public const double SmokeSeconds = 0.9;

    private const int Side = 9;
    private const int Above = 17;

    private readonly Random _random;
    private readonly bool[] _fuel;
    private readonly List<(double X, double Y)> _smoke = [];
    private double[] _heat;
    private double _smokeLeft;

    public FlameArt(CursorImage arrow, Random random)
    {
        _random = random;
        var points = new List<(int X, int Y)>();
        for (var i = 0; i < arrow.Pixels.Length; i++)
        {
            if (arrow.Pixels[i] >> 24 != 0)
            {
                points.Add(((i % arrow.Width) - arrow.HotX, (i / arrow.Width) - arrow.HotY));
            }
        }

        if (points.Count == 0)
        {
            points.Add((0, 0));
        }

        var minX = points.Min(point => point.X);
        var minY = points.Min(point => point.Y);
        Picture = new Picture(
            ((points.Max(point => point.X) - minX) / Scale) + 1 + (2 * Side),
            ((points.Max(point => point.Y) - minY) / Scale) + 3 + Above);
        Offset = new ScreenPoint(minX - (Side * Scale), minY - (Above * Scale));
        _fuel = new bool[Picture.Pixels.Length];
        _heat = new double[_fuel.Length];
        foreach (var (x, y) in points)
        {
            // Силуэт на клетку шире стрелки: иначе стрелка закрыла бы своё же пламя.
            var cellX = ((x - minX) / Scale) + Side;
            var cellY = ((y - minY) / Scale) + Above;
            for (var side = -1; side <= 1; side++)
            {
                _fuel[(cellY * Picture.Width) + cellX + side] = true;
                _fuel[((cellY + 1) * Picture.Width) + cellX + side] = true;
            }
        }
    }

    public Picture Picture { get; }

    /// <summary>Левый верхний угол картинки относительно острия курсора.</summary>
    public ScreenPoint Offset { get; }

    /// <summary>Кадр. <paramref name="heat"/> — сколько огня осталось. Возвращает false, когда рисовать больше нечего.</summary>
    public bool Step(double seconds, double heat, int heading)
    {
        if (heat > 0)
        {
            _smokeLeft = SmokeSeconds;
        }
        else
        {
            _smokeLeft -= seconds;
            if (_smokeLeft <= 0)
            {
                Clear();
                return false;
            }
        }

        Burn(heat, heading);
        Smoke(seconds, heat);
        return true;
    }

    /// <summary>Гасит всё сразу, без дыма.</summary>
    public void Clear()
    {
        Array.Clear(_heat);
        Array.Clear(Picture.Pixels);
        _smoke.Clear();
        _smokeLeft = 0;
    }

    private void Burn(double heat, int heading)
    {
        var (width, height) = (Picture.Width, Picture.Height);
        var next = new double[_heat.Length];
        var power = heat > 0 ? 0.55 + (0.45 * heat) : 0;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var from = x + _random.Next(-1, 2) + (heat > 0 && _random.Next(3) == 0 ? heading : 0);
                var below = y + 1 < height && from >= 0 && from < width ? _heat[((y + 1) * width) + from] : 0;
                var value = Math.Max(0, below - 0.02 - (_random.NextDouble() * 0.11));
                var i = (y * width) + x;
                next[i] = _fuel[i] ? Math.Max(value, power * (0.7 + (0.3 * _random.NextDouble()))) : value;
                Picture.Pixels[i] = next[i] switch
                {
                    > 0.88 => Colors.Text,
                    > 0.68 => Colors.Gold,
                    > 0.45 => Colors.Amber,
                    > 0.24 => Colors.Red,
                    > 0.1 => Colors.RedDark,
                    _ => 0,
                };
            }
        }

        _heat = next;
    }

    private void Smoke(double seconds, double heat)
    {
        if (heat <= 0 && _smokeLeft > SmokeSeconds * 0.4 && _random.Next(2) == 0)
        {
            _smoke.Add((Side + _random.Next(4), Above + _random.Next(3)));
        }

        for (var i = 0; i < _smoke.Count; i++)
        {
            _smoke[i] = (_smoke[i].X + ((_random.NextDouble() - 0.5) * 1.2), _smoke[i].Y - (22 * seconds));
            var (x, y) = ((int)_smoke[i].X, (int)_smoke[i].Y);
            var size = y < Above / 2 ? 1 : 2;
            Picture.Fill(x, y, size, size, Colors.Mist);
        }
    }
}
