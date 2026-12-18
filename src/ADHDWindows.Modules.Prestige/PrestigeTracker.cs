using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.Prestige;
using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Storage;
using ADHDWindows.Core.Upgrades;

namespace ADHDWindows.Modules.Prestige;

/// <summary>Престиж в сохранении.</summary>
public sealed record PrestigeState(int Count = 0, long CycleEarned = 0, long Stars = 0);

/// <summary>
/// Считает заработок за круг, звёзды и вечный бонус. Методы можно вызывать из любого потока.
/// Сколько звёзд потрачено, знает магазин: он считает это по купленным улучшениям.
/// </summary>
public sealed class PrestigeTracker : IDisposable
{
    public const string SaveKey = "state";
    public const string CompletedCounter = "prestige.completed";

    /// <summary>Эффект: новый круг начинается с <c>amount</c> монеток за уровень.</summary>
    public const string StartEffect = "prestige.start";

    /// <summary>Эффект: каждая звезда даёт ещё <c>percent</c> процентов за уровень.</summary>
    public const string BonusEffect = "prestige.bonus";

    private readonly PrestigeRules _rules;
    private readonly IEconomy _economy;
    private readonly IEventBus _events;
    private readonly IKeyValueStore _saves;
    private readonly ILog _log;
    private readonly Lock _lock = new();
    private PrestigeState _state;
    private bool _fresh;
    private bool _blocked;
    private long _startBalance;
    private decimal _extraPercent;
    private decimal _appliedPercent;
    private IDisposable? _modifier;

    public PrestigeTracker(PrestigeRules rules, IEconomy economy, IEventBus events, IKeyValueStore saves, ILog log)
    {
        _rules = rules;
        _economy = economy;
        _events = events;
        _saves = saves;
        _log = log;
        var saved = saves.Get<PrestigeState>(SaveKey);
        _fresh = saved is null;
        _state = saved ?? new PrestigeState();
        ApplyBonus();
    }

    public PrestigeStatus Status
    {
        get
        {
            lock (_lock)
            {
                return StatusLocked();
            }
        }
    }

    /// <summary>
    /// Сохранение старше престижа: в первый круг засчитывается весь прошлый заработок <paramref name="totalEarned"/>.
    /// Срабатывает один раз.
    /// </summary>
    public void Seed(long totalEarned)
    {
        lock (_lock)
        {
            if (!_fresh)
            {
                return;
            }

            _fresh = false;
            Store(_state with { CycleEarned = Math.Max(_state.CycleEarned, totalEarned) });
        }

        Publish();
    }

    public void OnEarned(CoinsEarned earned)
    {
        if (earned.Amount <= 0)
        {
            return;
        }

        lock (_lock)
        {
            Store(_state with { CycleEarned = Sum(_state.CycleEarned, earned.Amount) });
        }

        Publish();
    }

    public void OnUpgrades(IReadOnlyList<UpgradeLevel> owned)
    {
        lock (_lock)
        {
            _startBalance = (long)Math.Clamp(UpgradeEffects.Total(owned, StartEffect, "amount"), 0, long.MaxValue);
            _extraPercent = Math.Max(0, UpgradeEffects.Total(owned, BonusEffect, "percent"));
            if (!ApplyBonus())
            {
                return;
            }
        }

        Publish();
    }

    /// <summary>Пока идёт пари, престиж закрыт.</summary>
    public void SetBlocked(bool blocked)
    {
        lock (_lock)
        {
            if (_blocked == blocked)
            {
                return;
            }

            _blocked = blocked;
        }

        Publish();
    }

    /// <summary>Проводит престиж. False — порог ещё не достигнут или идёт пари, ничего не изменилось.</summary>
    public bool Prestige()
    {
        long stars = 0;
        long start;
        lock (_lock)
        {
            if (!StatusLocked().IsAvailable)
            {
                return false;
            }

            start = _startBalance;
        }

        _events.Publish(new CycleResetRequested(start, () =>
        {
            lock (_lock)
            {
                // Звёзды считаются здесь: второй такой же запрос увидит новый круг и ничего не получит.
                stars = _blocked ? 0 : _rules.StarsFor(_state.Count, _state.CycleEarned);
                if (stars == 0)
                {
                    throw new InvalidOperationException("Порог престижа не достигнут или идёт пари");
                }

                _fresh = false;
                Store(new PrestigeState(_state.Count + 1, 0, Sum(_state.Stars, stars)));
                ApplyBonus();
            }
        }));

        if (stars == 0)
        {
            _log.Error("Престиж не состоялся: ядро не начало новый круг");
            return false;
        }

        var status = Status;
        _log.Info($"Престиж {status.Count}: звёзд +{stars}, всего {status.Stars}, бонус {status.BonusPercent}%, новый порог {status.Threshold}");
        Publish();
        _events.Publish(new StatCounted(CompletedCounter));
        _events.Publish(new PrestigeCompleted(status.Count, stars, status.Stars, status.BonusPercent));
        return true;
    }

    public void Publish() => _events.Publish(new PrestigeChanged(Status));

    public void Dispose()
    {
        lock (_lock)
        {
            _modifier?.Dispose();
            _modifier = null;
        }
    }

    private PrestigeStatus StatusLocked() => new(
        _state.Count,
        _state.CycleEarned,
        _rules.ThresholdAt(_state.Count),
        _state.Stars,
        Percent(),
        _rules.StarsFor(_state.Count, _state.CycleEarned),
        _blocked);

    private decimal Percent() => _state.Stars * (_rules.BonusPercent + _extraPercent);

    /// <summary>Ставит вечный бонус в общую формулу дохода. True — бонус изменился.</summary>
    private bool ApplyBonus()
    {
        var percent = Percent();
        if (percent == _appliedPercent)
        {
            return false;
        }

        var previous = _modifier;
        _modifier = _economy.AddModifier(new IncomeModifier(IncomeStep.Prestige, 1 + (percent / 100)));
        previous?.Dispose();
        _appliedPercent = percent;
        return true;
    }

    private void Store(PrestigeState state)
    {
        _state = state;
        _saves.Set(SaveKey, state);
    }

    private static long Sum(long total, long amount) => amount > long.MaxValue - total ? long.MaxValue : total + amount;
}
