using ADHDWindows.Core.Display;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Случайный лабиринт на мониторах. На каждом мониторе своя сетка, все её комнаты связаны; между соседними
/// мониторами в общей стене есть проходы, поэтому из любой точки можно дойти до любой другой. Стены — прямоугольники
/// в пикселях экрана. Меняться после создания лабиринт не может.
/// </summary>
public sealed class Maze
{
    public const int DefaultCell = 96;
    public const int DefaultThickness = 6;

    /// <summary>Самый узкий проход между мониторами.</summary>
    public const int MinDoor = 24;

    private const int MaxDoors = 3;

    /// <summary>Доля тупиков, из которых пробивается второй выход: иначе один неверный поворот стоил бы полэкрана.</summary>
    private const double OpenedDeadEnds = 0.35;

    private readonly ScreenRect _area;
    private readonly bool[] _solid;

    public Maze(IReadOnlyList<ScreenRect> screens, int cell, int thickness, Random random)
    {
        Screens = screens;
        Thickness = thickness;
        var left = screens.Min(screen => screen.Left);
        var top = screens.Min(screen => screen.Top);
        _area = new ScreenRect(left, top, screens.Max(screen => screen.Right) - left, screens.Max(screen => screen.Bottom) - top);

        var grids = screens.Select(screen => new Grid(screen, cell, random)).ToList();
        var lines = grids.SelectMany(grid => grid.Lines()).ToList();
        for (var first = 0; first < grids.Count; first++)
        {
            for (var second = 0; second < grids.Count; second++)
            {
                if (first != second)
                {
                    lines.AddRange(Border(grids[first], grids[second], random));
                }
            }
        }

        Lines = lines;
        Walls = [.. lines.Select(line => line.Grow(thickness))];
        _solid = new bool[_area.Width * _area.Height];
        foreach (var wall in Walls)
        {
            for (var y = Math.Max(wall.Top, _area.Top); y < Math.Min(wall.Bottom, _area.Bottom); y++)
            {
                var start = Math.Max(wall.Left, _area.Left);
                var end = Math.Min(wall.Right, _area.Right);
                if (end > start)
                {
                    Array.Fill(_solid, true, ((y - _area.Top) * _area.Width) + start - _area.Left, end - start);
                }
            }
        }
    }

    public IReadOnlyList<ScreenRect> Screens { get; }

    public int Thickness { get; }

    /// <summary>Середины стен.</summary>
    public IReadOnlyList<MazeLine> Lines { get; }

    /// <summary>Стены целиком.</summary>
    public IReadOnlyList<ScreenRect> Walls { get; }

    public bool IsWall(ScreenPoint point) =>
        point.X >= _area.Left && point.Y >= _area.Top && point.X < _area.Right && point.Y < _area.Bottom
        && _solid[((point.Y - _area.Top) * _area.Width) + point.X - _area.Left];

    /// <summary>
    /// Последняя свободная точка на прямой из <paramref name="from"/> в <paramref name="to"/>. Проверяется каждый
    /// пиксель пути, поэтому никакая скорость мыши не помогает перепрыгнуть стену.
    /// </summary>
    public ScreenPoint Reach(ScreenPoint from, ScreenPoint to)
    {
        long dx = to.X - from.X;
        long dy = to.Y - from.Y;
        var steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        var last = from;
        for (long i = 1; i <= steps; i++)
        {
            var point = new ScreenPoint(
                from.X + (int)Math.Round(dx * i / (double)steps),
                from.Y + (int)Math.Round(dy * i / (double)steps));
            if (IsWall(point))
            {
                return last;
            }

            last = point;
        }

        return last;
    }

    /// <summary>Ближайшая свободная точка: курсор в начале усложнения может стоять на месте будущей стены.</summary>
    public ScreenPoint Free(ScreenPoint point)
    {
        for (var radius = 0; radius <= Thickness * 2; radius++)
        {
            for (var y = -radius; y <= radius; y++)
            {
                for (var x = -radius; x <= radius; x++)
                {
                    var candidate = new ScreenPoint(point.X + x, point.Y + y);
                    if (!IsWall(candidate) && (radius == 0 || Screens.Any(screen => screen.Contains(candidate))))
                    {
                        return candidate;
                    }
                }
            }
        }

        return point;
    }

    /// <summary>
    /// Стена с проходами на общей границе: первый монитор слева от второго или над ним. Проход занимает общую часть
    /// двух комнат, поэтому стены внутри мониторов его не перекрывают.
    /// </summary>
    private static List<MazeLine> Border(Grid first, Grid second, Random random)
    {
        var lines = new List<MazeLine>();
        foreach (var vertical in new[] { true, false })
        {
            var touch = vertical
                ? first.Screen.Right == second.Screen.Left
                : first.Screen.Bottom == second.Screen.Top;
            if (!touch)
            {
                continue;
            }

            var a = vertical ? first.Y : first.X;
            var b = vertical ? second.Y : second.X;
            var start = Math.Max(a[0], b[0]);
            var end = Math.Min(a[^1], b[^1]);
            if (end - start < 2)
            {
                continue;
            }

            var cuts = a.Concat(b).Where(value => value >= start && value <= end).Distinct().Order().ToList();
            var spans = cuts.Zip(cuts.Skip(1), (from, to) => (From: from, To: to)).ToList();
            var doors = spans.Where(span => span.To - span.From >= MinDoor).OrderBy(_ => random.Next()).Take(MaxDoors).ToHashSet();
            if (doors.Count == 0)
            {
                // Мониторы едва касаются: стена здесь отрезала бы один от другого.
                continue;
            }

            var at = vertical ? second.Screen.Left : second.Screen.Top;
            lines.AddRange(spans.Where(span => !doors.Contains(span)).Select(span => new MazeLine(vertical, at, span.From, span.To)));
        }

        return lines;
    }

    /// <summary>Лабиринт одного монитора.</summary>
    private sealed class Grid
    {
        private readonly int _columns;
        private readonly int _rows;

        /// <summary>Есть ли стена справа от комнаты и под ней.</summary>
        private readonly bool[,] _right;
        private readonly bool[,] _below;

        public Grid(ScreenRect screen, int cell, Random random)
        {
            Screen = screen;
            _columns = Math.Max(1, (int)Math.Round(screen.Width / (double)cell));
            _rows = Math.Max(1, (int)Math.Round(screen.Height / (double)cell));
            X = [.. Enumerable.Range(0, _columns + 1).Select(i => screen.Left + (int)((long)screen.Width * i / _columns))];
            Y = [.. Enumerable.Range(0, _rows + 1).Select(i => screen.Top + (int)((long)screen.Height * i / _rows))];
            _right = new bool[_columns, _rows];
            _below = new bool[_columns, _rows];
            for (var column = 0; column < _columns; column++)
            {
                for (var row = 0; row < _rows; row++)
                {
                    _right[column, row] = column < _columns - 1;
                    _below[column, row] = row < _rows - 1;
                }
            }

            Carve(random);
            OpenDeadEnds(random);
        }

        public ScreenRect Screen { get; }

        /// <summary>Границы комнат по горизонтали и вертикали.</summary>
        public int[] X { get; }

        public int[] Y { get; }

        /// <summary>Стены внутри монитора; соседние на одной прямой склеены.</summary>
        public IEnumerable<MazeLine> Lines()
        {
            for (var column = 0; column < _columns - 1; column++)
            {
                for (var row = 0; row < _rows; row++)
                {
                    var start = row;
                    while (row < _rows && _right[column, row])
                    {
                        row++;
                    }

                    if (row > start)
                    {
                        yield return new MazeLine(true, X[column + 1], Y[start], Y[row]);
                    }
                }
            }

            for (var row = 0; row < _rows - 1; row++)
            {
                for (var column = 0; column < _columns; column++)
                {
                    var start = column;
                    while (column < _columns && _below[column, row])
                    {
                        column++;
                    }

                    if (column > start)
                    {
                        yield return new MazeLine(false, Y[row + 1], X[start], X[column]);
                    }
                }
            }
        }

        /// <summary>Обход в глубину: каждая комната посещается один раз, поэтому все они связаны.</summary>
        private void Carve(Random random)
        {
            var visited = new bool[_columns, _rows];
            var path = new Stack<(int Column, int Row)>();
            path.Push((random.Next(_columns), random.Next(_rows)));
            visited[path.Peek().Column, path.Peek().Row] = true;
            while (path.TryPeek(out var room))
            {
                var next = Neighbours(room).Where(other => !visited[other.Column, other.Row]).ToList();
                if (next.Count == 0)
                {
                    path.Pop();
                    continue;
                }

                var chosen = next[random.Next(next.Count)];
                Set(room, chosen, false);
                visited[chosen.Column, chosen.Row] = true;
                path.Push(chosen);
            }
        }

        private void OpenDeadEnds(Random random)
        {
            for (var column = 0; column < _columns; column++)
            {
                for (var row = 0; row < _rows; row++)
                {
                    var room = (column, row);
                    var closed = Neighbours(room).Where(other => Has(room, other)).ToList();
                    if (closed.Count > 0 && Neighbours(room).Count() - closed.Count == 1 && random.NextDouble() < OpenedDeadEnds)
                    {
                        Set(room, closed[random.Next(closed.Count)], false);
                    }
                }
            }
        }

        private IEnumerable<(int Column, int Row)> Neighbours((int Column, int Row) room) =>
            new[] { (room.Column - 1, room.Row), (room.Column + 1, room.Row), (room.Column, room.Row - 1), (room.Column, room.Row + 1) }
                .Where(other => other.Item1 >= 0 && other.Item2 >= 0 && other.Item1 < _columns && other.Item2 < _rows);

        private bool Has((int Column, int Row) a, (int Column, int Row) b) => a.Row == b.Row
            ? _right[Math.Min(a.Column, b.Column), a.Row]
            : _below[a.Column, Math.Min(a.Row, b.Row)];

        private void Set((int Column, int Row) a, (int Column, int Row) b, bool wall)
        {
            if (a.Row == b.Row)
            {
                _right[Math.Min(a.Column, b.Column), a.Row] = wall;
            }
            else
            {
                _below[a.Column, Math.Min(a.Row, b.Row)] = wall;
            }
        }
    }
}

/// <summary>Середина стены: вертикальная при x = <paramref name="At"/> или горизонтальная при y = <paramref name="At"/>.</summary>
public readonly record struct MazeLine(bool Vertical, int At, int From, int To)
{
    /// <summary>Прямоугольник толщины <paramref name="thickness"/>; концы выступают, поэтому углы сомкнуты.</summary>
    public ScreenRect Grow(int thickness)
    {
        var half = thickness / 2;
        return Vertical
            ? new ScreenRect(At - half, From - half, thickness, To - From + thickness)
            : new ScreenRect(From - half, At - half, To - From + thickness, thickness);
    }
}
