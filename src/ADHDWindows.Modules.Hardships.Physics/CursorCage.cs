using ADHDWindows.Core.Display;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Не выпускает курсор сквозь препятствие. Помнит последнее разрешённое место: движение считается от него, поэтому
/// курсор, который оказался внутри препятствия или за ним (его переставила программа, планшет или сбой округления),
/// не получает свободы, а возвращается. Потоками управляет владелец.
/// </summary>
/// <param name="isSolid">Есть ли препятствие в точке.</param>
/// <param name="reach">Куда можно дойти из первой точки ко второй по прямой, не заходя в препятствие.</param>
public sealed class CursorCage(Func<ScreenPoint, bool> isSolid, Func<ScreenPoint, ScreenPoint, ScreenPoint> reach, ScreenPoint start)
{
    /// <summary>Последнее разрешённое место курсора.</summary>
    public ScreenPoint Safe { get; private set; } = start;

    /// <summary>
    /// Движение мыши из <paramref name="current"/> в <paramref name="target"/>. Null — пропустить как есть,
    /// иначе точка, куда поставить курсор: он упирается в стенку и скользит вдоль неё.
    /// </summary>
    public ScreenPoint? Move(ScreenPoint current, ScreenPoint target)
    {
        var from = Allowed(current) ? current : Safe;

        // Движение отсчитывается от разрешённого места, даже если курсор сейчас стоит не там.
        var to = new ScreenPoint(target.X + from.X - current.X, target.Y + from.Y - current.Y);
        var stop = reach(from, to);
        if (stop != to)
        {
            // Остаток пути — вдоль стенки, по той оси, где получится пройти дальше.
            var alongX = reach(stop, new ScreenPoint(to.X, stop.Y));
            var alongY = reach(stop, new ScreenPoint(stop.X, to.Y));
            stop = Math.Abs(alongX.X - stop.X) >= Math.Abs(alongY.Y - stop.Y) ? alongX : alongY;
        }

        Safe = stop;
        return stop == target ? null : stop;
    }

    /// <summary>
    /// Проверка раз в кадр: куда вернуть курсор, если он попал в препятствие или перескочил его в обход фильтра мыши.
    /// Null — курсор там, где ему можно быть.
    /// </summary>
    public ScreenPoint? Check(ScreenPoint cursor)
    {
        if (!Allowed(cursor))
        {
            return Safe;
        }

        Safe = cursor;
        return null;
    }

    private bool Allowed(ScreenPoint point) => !isSolid(point) && (point == Safe || reach(Safe, point) == point);
}
