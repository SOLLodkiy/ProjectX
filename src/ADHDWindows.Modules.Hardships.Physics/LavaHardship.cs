using ADHDWindows.Core.Display;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Modules.Hardships.Screen;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Hardships.Physics;

/// <summary>
/// Пол — это лава: низ экрана медленно заливает лава, курсор упирается в неё, как в стену, и поднимается вместе с ней.
/// Панель задач и трей закрыты, поэтому пропуск и аварийная остановка работают с клавиатуры.
/// </summary>
public sealed class LavaHardship : OverlayHardship
{
    public const uint BodyColor = 0xA82A4E;
    public const uint CrustColor = 0xF09A27;
    public const uint BubbleColor = 0xFF5A5F;

    /// <summary>Сквозь лаву чуть видно, что под ней.</summary>
    public const byte Opacity = 238;

    private const double ScreensRefresh = 2;

    // Лава движется ступеньками, как пиксельная анимация: окна в треть экрана не перерисовываются каждый кадр.
    private const double FrameSeconds = 0.1;

    private readonly Lock _lock = new();
    private readonly List<ScreenRect> _body = [];
    private readonly List<ScreenRect> _crust = [];
    private readonly List<ScreenRect> _bubbles = [];
    private LavaPool? _pool;
    private MouseMoveFilter? _filter;
    private RegionOverlay? _bodyWindow;
    private RegionOverlay? _crustWindow;
    private RegionOverlay? _bubbleWindow;
    private double _sinceFrame;
    private double _sinceScreens;

    public override HardshipInfo Info { get; } = new("lava", HardshipLevel.Medium, HardshipResources.CursorMotion | HardshipResources.Screen);

    /// <summary>Перематывает подъём лавы, для проверок.</summary>
    internal void Advance(double seconds)
    {
        lock (_lock)
        {
            _pool?.Step(seconds);
        }
    }

    /// <summary>Верх лавы на мониторе, для проверок.</summary>
    internal int? Surface(ScreenRect screen)
    {
        lock (_lock)
        {
            return _pool?.Surface(screen);
        }
    }

    protected override void Begin()
    {
        lock (_lock)
        {
            _pool = new LavaPool(PhysicsArea.Screens(), new Random());
            _sinceFrame = FrameSeconds;
            _sinceScreens = 0;
        }

        base.Begin();
        _filter = new MouseMoveFilter(Confine, Context.Log);
        if (!_filter.Start())
        {
            throw new InvalidOperationException("Фильтр мыши для лавы не поставлен");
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
        _bodyWindow = Overlay.CreateRegion(BodyColor, Opacity);
        _crustWindow = Overlay.CreateRegion(CrustColor, Opacity);
        _bubbleWindow = Overlay.CreateRegion(BubbleColor, Opacity);
    }

    protected override void Tick(double seconds)
    {
        lock (_lock)
        {
            if (_pool is null)
            {
                return;
            }

            _pool.Step(seconds);
            _sinceScreens += seconds;
            if (_sinceScreens >= ScreensRefresh)
            {
                // Монитор могли подключить или отключить.
                _sinceScreens = 0;
                _pool.Update(PhysicsArea.Screens());
            }

            // Лава поднялась до курсора или его поставила туда программа.
            var cursor = CursorControl.Position();
            if (_pool.Confine(cursor, cursor) is { } up)
            {
                CursorControl.MoveTo(up);
            }

            _sinceFrame += seconds;
            if (_sinceFrame < FrameSeconds)
            {
                return;
            }

            _sinceFrame = 0;
            _body.Clear();
            _crust.Clear();
            _bubbles.Clear();
            _pool.Draw(_body, _crust, _bubbles);
            _bodyWindow?.SetShape(_body, _bubbles);
            _crustWindow?.SetShape(_crust);
            _bubbleWindow?.SetShape(_bubbles);
        }
    }

    protected override void Finish()
    {
        lock (_lock)
        {
            Context.Log.Info($"Лава поднялась на {(_pool?.Share ?? 0) * 100:0}% экрана");
            _pool = null;
        }

        _bodyWindow = null;
        _crustWindow = null;
        _bubbleWindow = null;
    }

    /// <summary>Решение фильтра движения без хука, для проверок.</summary>
    internal ScreenPoint? Confine(ScreenPoint current, ScreenPoint target)
    {
        lock (_lock)
        {
            return _pool?.Confine(current, target);
        }
    }
}
