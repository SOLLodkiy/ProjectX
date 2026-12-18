using ADHDWindows.Core.Display;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Modules.Hardships.Basic;
using ADHDWindows.Modules.Hardships.Screen;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Лабиринт: все мониторы перегорожены тонкими стенами, каждый раз новыми. Курсор не проходит сквозь стены, даже если
/// его переставила другая программа, но до любого места можно дойти. Клики в проходах работают как обычно.
/// </summary>
public sealed class MazeHardship : OverlayHardship
{
    public const uint EdgeColor = 0x14121F;
    public const uint WallColor = 0x9B86FF;

    private readonly Lock _lock = new();
    private Maze? _maze;
    private CursorCage? _cage;
    private MouseMoveFilter? _filter;
    private RegionOverlay? _edges;
    private RegionOverlay? _walls;
    private bool _drawn;
    private int _returns;

    public override HardshipInfo Info { get; } = new("maze", HardshipLevel.Medium, HardshipResources.CursorMotion | HardshipResources.Screen);

    /// <summary>Лабиринт, для проверок.</summary>
    internal Maze? Maze
    {
        get
        {
            lock (_lock)
            {
                return _maze;
            }
        }
    }

    protected override void Begin()
    {
        var random = new Random();
        var maze = new Maze(PhysicsArea.Screens(), new Spread(random).Vary(Maze.DefaultCell), Maze.DefaultThickness, random);
        var cursor = CursorControl.Position();
        var start = maze.Free(cursor);
        if (start != cursor)
        {
            CursorControl.MoveTo(start);
        }

        lock (_lock)
        {
            _maze = maze;
            _cage = new CursorCage(maze.IsWall, maze.Reach, start);
            _drawn = false;
            _returns = 0;
        }

        base.Begin();
        _filter = new MouseMoveFilter(Confine, Context.Log);
        if (!_filter.Start())
        {
            throw new InvalidOperationException("Фильтр мыши для лабиринта не поставлен");
        }
    }

    protected override void End()
    {
        _filter?.Dispose();
        _filter = null;
        base.End();
    }

    protected override void Create()
    {
        _edges = Overlay.CreateRegion(EdgeColor, 255);
        _walls = Overlay.CreateRegion(WallColor, 255);
    }

    protected override void Tick(double seconds)
    {
        lock (_lock)
        {
            if (_maze is null || _cage is null)
            {
                return;
            }

            if (!_drawn)
            {
                // Светлая середина вырезана из тёмной каймы: окна не перекрываются и не мерцают.
                _drawn = true;
                var inner = _maze.Lines.Select(line => line.Grow(Maze.DefaultThickness / 3)).ToList();
                _edges?.SetShape(_maze.Walls, inner);
                _walls?.SetShape(inner);
            }

            if (_cage.Check(CursorControl.Position()) is { } back)
            {
                _returns++;
                CursorControl.MoveTo(back);
            }
        }
    }

    protected override void Finish()
    {
        lock (_lock)
        {
            Context.Log.Info($"Лабиринт: стен {_maze?.Walls.Count}, курсор возвращён {_returns} раз");
            _maze = null;
            _cage = null;
        }

        _edges = null;
        _walls = null;
    }

    /// <summary>Решение фильтра движения без хука, для проверок.</summary>
    internal ScreenPoint? Confine(ScreenPoint current, ScreenPoint target)
    {
        lock (_lock)
        {
            return _cage?.Move(current, target);
        }
    }
}
