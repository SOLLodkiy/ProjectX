using System.Diagnostics;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Modules;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Passive;

/// <summary>
/// Доход за набор текста и пассивный доход: оба появляются только после покупки улучшений. Клавиатура слушается,
/// только пока куплено улучшение набора. Считается число нажатий, сами клавиши нигде не сохраняются.
/// </summary>
public sealed class PassiveModule : IModule
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);

    /// <summary>Система может молча снять хук клавиатуры, поэтому он время от времени ставится заново.</summary>
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private readonly KeyCounter _keys = new();
    private volatile IReadOnlyList<UpgradeLevel> _owned = [];
    private IModuleContext? _context;
    private KeyboardFilter? _keyboard;
    private bool _keyboardFailed;
    private long _keyboardStarted;
    private volatile bool _refreshKeyboard;
    private Thread? _worker;

    public string Id => "passive";

    public string Name => "Пассивный доход";

    public void Start(IModuleContext context)
    {
        _context = context;
        context.Events.Subscribe<UpgradesChanged>(change => _owned = change.Owned);
        context.Events.Publish(new UpgradesRequested());

        // Усложнение клавиатуры глотает нажатия и печатает само. Хук, поставленный после него, вызывается раньше
        // и по-прежнему видит физические нажатия: доход за набор не пропадает.
        context.Events.Subscribe<HardshipStarted>(started =>
            _refreshKeyboard |= started.Hardship.Resources.HasFlag(HardshipResources.Keyboard));
        _worker = new Thread(Work) { IsBackground = true, Name = "Passive", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public void Stop()
    {
        _stop.Cancel();
        if (_worker?.Join(StopTimeout) == false)
        {
            _context?.Log.Warn("Поток пассивного дохода не закрылся вовремя");
        }

        _keyboard?.Dispose();
        _keyboard = null;
    }

    private void Work()
    {
        var income = new PassiveIncome(_context!.Economy, _context.Saves);
        var last = Stopwatch.GetTimestamp();
        do
        {
            try
            {
                var owned = _owned;
                income.Apply(owned);
                Listen(PassiveIncome.NeedsKeyboard(owned));
                var now = Stopwatch.GetTimestamp();
                income.Tick(Stopwatch.GetElapsedTime(last, now), _keys.Take());
                last = now;
            }
            catch (Exception exception)
            {
                _context.Log.Error("Ошибка пассивного дохода", exception);
            }
        }
        while (!_stop.Token.WaitHandle.WaitOne(TickInterval));
    }

    private void Listen(bool needed)
    {
        if (_keyboard is { } stale && (_refreshKeyboard || Stopwatch.GetElapsedTime(_keyboardStarted) >= RefreshInterval))
        {
            _keyboard = null;
            stale.Dispose();
        }

        _refreshKeyboard = false;
        if (needed && _keyboard is null && !_keyboardFailed)
        {
            var keyboard = new KeyboardFilter(_keys.OnKey, _context!.Log);
            if (keyboard.Start())
            {
                _keyboard = keyboard;
                if (_keyboardStarted == 0)
                {
                    _context.Log.Info("Набор текста приносит монетки: считается только число нажатий");
                }

                _keyboardStarted = Stopwatch.GetTimestamp();
            }
            else
            {
                _keyboardFailed = true;
                keyboard.Dispose();
            }
        }
        else if (!needed && _keyboard is { } listening)
        {
            _keyboard = null;
            listening.Dispose();
        }
    }
}
