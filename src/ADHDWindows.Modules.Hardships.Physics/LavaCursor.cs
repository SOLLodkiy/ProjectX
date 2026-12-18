using ADHDWindows.Core.Display;
using ADHDWindows.Modules.Hardships.Basic;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Курсор и лава: в лаве он едва движется, а выбравшись, загорается и сам мечется из стороны в сторону, пока
/// не потухнет. Снова попал в лаву — огонь гаснет, а на выходе загорается заново. Потоками управляет владелец.
/// </summary>
public sealed class LavaCursor(LavaPool pool, Random random)
{
    /// <summary>Какая часть движения мыши остаётся в лаве.</summary>
    public const double LavaControl = 0.15;

    /// <summary>Какая часть движения мыши остаётся, пока курсор горит.</summary>
    public const double BurnControl = 0.35;

    /// <summary>Сколько секунд курсор горит, до разброса.</summary>
    public const double BurnSeconds = 2.6;

    /// <summary>Скорость бега в начале, пикселей в секунду. К концу курсор бежит медленнее.</summary>
    public const double RunSpeed = 950;

    private const double MinTurn = 0.18;
    private const double MaxTurn = 0.4;
    private const double HopHeight = 16;
    private const double HopRate = 11;

    // Бег понемногу уводит вверх, иначе поднимающаяся лава догнала бы курсор.
    private const double LiftSpeed = 45;
    private const int Clearance = 3;
    private const int MaxSteps = 4000;

    private readonly Spread _spread = new(random);
    private double _moveCarryX;
    private double _moveCarryY;
    private double _runCarryX;
    private double _runCarryY;
    private double _left;
    private double _duration = 1;
    private double _turn;
    private double _hop;

    /// <summary>Курсор сейчас в лаве.</summary>
    public bool Inside { get; private set; }

    public bool Burning => _left > 0;

    /// <summary>Сколько огня осталось, от 1 до 0.</summary>
    public double Heat => Burning ? _left / _duration : 0;

    /// <summary>Куда бежит курсор: 1 — вправо, -1 — влево.</summary>
    public int Heading { get; private set; } = 1;

    /// <summary>Сколько раз курсор попадал в лаву.</summary>
    public int Dips { get; private set; }

    /// <summary>Сколько раз курсор загорался.</summary>
    public int Ignitions { get; private set; }

    /// <summary>
    /// Движение мыши. Null — пропустить как есть, иначе точка, куда поставить курсор. <paramref name="held"/> — нажата
    /// кнопка мыши: горящий курсор тогда слушается полностью, чтобы не испортить перетаскивание.
    /// </summary>
    public ScreenPoint? Move(ScreenPoint current, ScreenPoint target, bool held)
    {
        if (pool.ScreenOf(current) is null)
        {
            return null;
        }

        Settle(current);
        double dx = target.X - current.X;
        double dy = target.Y - current.Y;
        var steps = Math.Min(MaxSteps, Math.Max(Math.Abs(dx), Math.Abs(dy)));
        if (steps < 1)
        {
            return null;
        }

        // Путь проходится по шагам, поэтому рывок тормозит ровно с поверхности и не проскакивает лаву насквозь.
        var open = Burning && !held ? BurnControl : 1;
        var slowed = false;
        var at = current;
        var x = current.X + _moveCarryX;
        var y = current.Y + _moveCarryY;
        for (var i = 0; i < steps; i++)
        {
            var inside = pool.IsLava(at);
            var control = inside ? LavaControl : open;
            slowed |= control < 1;
            x += dx / steps * control;
            y += dy / steps * control;
            var wanted = new ScreenPoint((int)Math.Round(x), (int)Math.Round(y));
            var next = pool.Keep(at, wanted);
            x = next.X == wanted.X ? x : next.X;
            y = next.Y == wanted.Y ? y : next.Y;
            at = next;
            if (inside && !pool.IsLava(at))
            {
                break;
            }
        }

        if (!slowed)
        {
            _moveCarryX = 0;
            _moveCarryY = 0;
            return null;
        }

        _moveCarryX = x - at.X;
        _moveCarryY = y - at.Y;
        Settle(at);
        return at;
    }

    /// <summary>Шаг времени. Возвращает, куда курсор перебежал сам, или null.</summary>
    public ScreenPoint? Step(double seconds, ScreenPoint cursor, bool held)
    {
        Settle(cursor);
        if (!Burning)
        {
            return null;
        }

        // Огонь гаснет по часам, даже когда бег на паузе.
        _left = Math.Max(0, _left - seconds);
        if (!Burning || held || pool.ScreenOf(cursor) is not { } home)
        {
            _runCarryX = 0;
            _runCarryY = 0;
            return null;
        }

        _turn -= seconds;
        if (_turn <= 0)
        {
            Turn(-Heading);
        }

        var hop = Hop(_hop);
        _hop += seconds;
        _runCarryX += Heading * RunSpeed * (0.35 + (0.65 * Heat)) * seconds;
        _runCarryY += Hop(_hop) - hop - (LiftSpeed * seconds);
        var stepX = (int)_runCarryX;
        var stepY = (int)_runCarryY;
        _runCarryX -= stepX;
        _runCarryY -= stepY;

        // Бег остаётся на своём мониторе и сам в лаву не заводит.
        var floor = pool.Screens.Contains(home) ? pool.Surface(home) - Clearance : home.Bottom - 1;
        var x = Math.Clamp(cursor.X + stepX, home.Left, home.Right - 1);
        var y = Math.Clamp(cursor.Y + stepY, home.Top, Math.Max(home.Top, Math.Min(floor, home.Bottom - 1)));
        if (x == home.Left)
        {
            Turn(1);
        }
        else if (x == home.Right - 1)
        {
            Turn(-1);
        }

        var next = new ScreenPoint(x, y);
        return next == cursor ? null : next;
    }

    private static double Hop(double time) => -Math.Abs(Math.Sin(time * HopRate)) * HopHeight;

    private void Turn(int heading)
    {
        Heading = heading;
        _turn = MinTurn + (random.NextDouble() * (MaxTurn - MinTurn));
    }

    private void Settle(ScreenPoint point)
    {
        if (pool.IsLava(point))
        {
            Dips += Inside ? 0 : 1;
            Inside = true;
            _left = 0;
            return;
        }

        if (!Inside)
        {
            return;
        }

        Inside = false;
        Ignitions++;
        _duration = _spread.Vary(BurnSeconds);
        _left = _duration;
        _moveCarryX = 0;
        _moveCarryY = 0;
        _runCarryX = 0;
        _runCarryY = 0;
        _hop = 0;
        Turn(random.Next(2) == 0 ? -1 : 1);
    }
}
