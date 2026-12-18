using System.Globalization;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Hud;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Storage;
using ADHDWindows.Core.Upgrades;

namespace ADHDWindows.Modules.Hardships;

/// <summary>
/// Планировщик усложнений: раз в интервал с разбросом предупреждает, затем включает одно усложнение (или комбо из двух
/// лёгких) и снимает его по истечении времени. Режим задаёт множитель всего дохода. Ограничения безопасности и «Не беспокоить» откладывают
/// усложнение, а работающее снимают. Методы можно вызывать из любого потока; события рассылаются вне замка.
/// </summary>
public sealed class HardshipScheduler : IDisposable
{
    public const string BonusSource = "hardship";

    /// <summary>Начало причины траты на пропуск, дальше код усложнения.</summary>
    public const string SkipReasonPrefix = "hardship:skip:";

    public const string ModeSetting = "mode";
    public const string DisabledSetting = "disabled";
    public const string IntervalSetting = "interval";
    public const string PostponeSetting = "postpone";
    public const string NextSave = "next";
    public const string QuietSave = "quietUntil";

    /// <summary>Ключ сохранения: когда щит зарядится.</summary>
    public const string ShieldSave = "shieldReady";

    /// <summary>Эффект улучшения: предупреждение раньше на <c>seconds</c> секунд за уровень.</summary>
    public const string WarningEffect = "hardships.warning";

    /// <summary>Эффект улучшения: усложнения короче на <c>percent</c> процентов за уровень.</summary>
    public const string DurationEffect = "hardships.duration";

    /// <summary>Эффект улучшения: щит отменяет одно усложнение раз в <c>hours</c> часов, делённых на уровень.</summary>
    public const string ShieldEffect = "hardships.shield";

    /// <summary>Комбо в списке усложнений: выключается как одно усложнение, запуск вручную берёт случайную пару.</summary>
    private static readonly HardshipInfo AnyCombo = new(HardshipInfo.ComboId, HardshipLevel.Easy, HardshipResources.None);

    private const decimal MaxShorterPercent = 50;

    /// <summary>Повтор после усложнения, которое не смогло включиться.</summary>
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(1);

    private readonly HardshipRules _rules;
    private readonly IEconomy _economy;
    private readonly IEventBus _events;
    private readonly IKeyValueStore _saves;
    private readonly IKeyValueStore _settings;
    private readonly TextCatalog _texts;
    private readonly TimeProvider _clock;
    private readonly Random _random;
    private readonly ILog _log;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, HardshipInfo> _offered = new(StringComparer.Ordinal);
    private readonly HashSet<string> _disabled;
    private readonly HashSet<string> _failed = new(StringComparer.Ordinal);

    private HardshipMode _mode;
    private IDisposable? _modifier;
    private DateTimeOffset _next;
    private DateTimeOffset? _quietUntil;
    private HardshipInfo? _warned;
    private DateTimeOffset _startsAt;
    private HardshipInfo? _active;
    private DateTimeOffset _endsAt;
    private HardshipInfo? _last;
    private IReadOnlyList<UpgradeLevel> _owned = [];
    private bool _skipping;
    private DateTimeOffset _lastTick;
    private string? _blocked;
    private string? _hudText;
    private bool _hudPublished;

    public HardshipScheduler(
        HardshipRules rules,
        IEconomy economy,
        IEventBus events,
        IKeyValueStore saves,
        IKeyValueStore settings,
        TextCatalog texts,
        TimeProvider clock,
        Random random,
        ILog log)
    {
        _rules = rules;
        _economy = economy;
        _events = events;
        _saves = saves;
        _settings = settings;
        _texts = texts;
        _clock = clock;
        _random = random;
        _log = log;
        _disabled = (settings.Get<string[]>(DisabledSetting) ?? []).ToHashSet(StringComparer.Ordinal);
        _mode = ParseMode(settings.Get<string>(ModeSetting));
        _modifier = economy.AddModifier(new IncomeModifier(IncomeStep.Hardship, rules.For(_mode).Multiplier));

        var now = _lastTick = clock.GetUtcNow();
        var saved = saves.Get<DateTimeOffset?>(NextSave);
        var earliest = now + TimeSpan.FromMinutes(rules.FirstDelayMinutes);

        // Перезапуск не отменяет запланированное усложнение, но и не запускает его сразу после старта.
        _next = saved is { } next && next > earliest && next < now + Interval() * 2 ? next : Max(earliest, now + Delay());
        _quietUntil = saves.Get<DateTimeOffset?>(QuietSave) is { } quiet && quiet > now ? quiet : null;
        saves.Set(NextSave, _next);
    }

    public HardshipMode Mode
    {
        get
        {
            lock (_lock)
            {
                return _mode;
            }
        }
    }

    public HardshipInfo? Active
    {
        get
        {
            lock (_lock)
            {
                return _active;
            }
        }
    }

    public HardshipInfo? Warned
    {
        get
        {
            lock (_lock)
            {
                return _warned;
            }
        }
    }

    public DateTimeOffset Next
    {
        get
        {
            lock (_lock)
            {
                return _next;
            }
        }
    }

    public IReadOnlyCollection<HardshipInfo> Offered
    {
        get
        {
            lock (_lock)
            {
                return [.. _offered.Values];
            }
        }
    }

    public void Offer(HardshipInfo info)
    {
        lock (_lock)
        {
            _offered[info.Id] = info;
        }

        PublishStatus();
    }

    /// <summary>
    /// Шаг планировщика, вызывается раз в секунду. <paramref name="blocked"/> — код причины, по которой сейчас
    /// усложнения нельзя запускать (полноэкранная игра, UAC, пароль, созвон), или null.
    /// </summary>
    public void Tick(string? blocked)
    {
        var now = _clock.GetUtcNow();
        var actions = new List<Action>();
        lock (_lock)
        {
            FollowClock(now);
            if (_quietUntil is { } quiet && quiet <= now)
            {
                _quietUntil = null;
                _saves.Remove(QuietSave);
                actions.Add(PublishStatus);
            }

            blocked ??= _quietUntil is null ? null : "quiet";
            if (blocked != _blocked)
            {
                _blocked = blocked;
                actions.Add(PublishStatus);
            }

            if (_skipping)
            {
                // Монетки за пропуск уже списываются: усложнение снимет он.
            }
            else if (_active is { } active)
            {
                if (blocked is not null)
                {
                    actions.Add(Finish(active, HardshipEndReason.Interrupted, now));
                }
                else if (now >= _endsAt)
                {
                    actions.Add(Finish(active, HardshipEndReason.Survived, now));
                }
            }
            else if (_warned is { } warned)
            {
                if (blocked is not null || !CanRun(warned))
                {
                    _warned = null;
                    Reschedule(now + Postpone());
                    _log.Info($"Усложнение отложено ({blocked ?? "unavailable"}): {warned.Id}");
                    actions.Add(PublishStatus);
                }
                else if (now >= _startsAt)
                {
                    _warned = null;
                    actions.Add(() => Launch(warned, now));
                }
            }
            else if (now >= _next)
            {
                if (_mode == HardshipMode.Off)
                {
                    Reschedule(now + Delay());
                }
                else if (blocked is not null)
                {
                    Reschedule(now + Postpone());
                    _log.Info($"Усложнение отложено: {blocked}");
                    actions.Add(PublishStatus);
                }
                else if (Pick() is { } chosen)
                {
                    if (Shield(chosen, now) is { } shielded)
                    {
                        actions.Add(shielded);
                    }
                    else
                    {
                        _warned = chosen;
                        var delay = TimeSpan.FromSeconds(_rules.WarningSeconds + (double)UpgradeEffects.Total(_owned, WarningEffect, "seconds"));
                        _startsAt = now + delay;
                        actions.Add(() => _events.Publish(new HardshipWarned(chosen, delay, _rules.For(chosen).Skip)));
                    }

                    actions.Add(PublishStatus);
                }
                else
                {
                    Reschedule(now + Delay());
                }
            }
        }

        actions.ForEach(action => action());
        PublishHud(now);
    }

    /// <summary>Режим разработчика: запускает усложнение сейчас, без предупреждения. Null — случайное из доступных.</summary>
    public bool Test(string? id, string? blocked)
    {
        var now = _clock.GetUtcNow();
        HardshipInfo? chosen;
        var actions = new List<Action>();
        lock (_lock)
        {
            if (blocked is not null)
            {
                _log.Warn($"Тестовый запуск усложнения запрещён: {blocked}");
                return false;
            }

            if (_active is { } active)
            {
                actions.Add(Finish(active, HardshipEndReason.Cancelled, now));
            }

            _warned = null;
            chosen = id is null ? PickAny() : Find(id);
        }

        actions.ForEach(action => action());
        if (chosen is null)
        {
            _log.Warn($"Нет усложнения для тестового запуска: {id ?? "любое"}");
            return false;
        }

        Launch(chosen, now);
        PublishHud(now);
        return Active?.Id == chosen.Id;
    }

    /// <summary>
    /// Пропускает за монетки работающее или объявленное усложнение. Возвращает false, если пропускать нечего
    /// или монеток не хватает.
    /// </summary>
    public bool Skip()
    {
        HardshipInfo? target;
        lock (_lock)
        {
            target = _active ?? _warned;
            if (target is null || _skipping)
            {
                return false;
            }

            _skipping = true;
        }

        var price = _rules.For(target).Skip;
        var paid = false;
        try
        {
            // Списание рассылает события, поэтому идёт вне замка.
            paid = _economy.TrySpend(price, SkipReasonPrefix + target.Id);
            if (paid)
            {
                Cancel();
            }
        }
        finally
        {
            lock (_lock)
            {
                _skipping = false;
            }
        }

        if (!paid)
        {
            _events.Publish(new HardshipSkipDenied(target, price, _economy.Balance));
            return false;
        }

        _log.Info($"Усложнение пропущено за {price}: {target.Id}");
        _events.Publish(new StatCounted("hardships.skipped"));
        _events.Publish(new HardshipSkipped(target, price));
        return true;
    }

    /// <summary>Снимает работающее усложнение без бонуса или отменяет предупреждение.</summary>
    public void Cancel()
    {
        var now = _clock.GetUtcNow();
        Action? finish = null;
        lock (_lock)
        {
            if (_active is { } active)
            {
                finish = Finish(active, HardshipEndReason.Cancelled, now);
            }
            else if (_warned is not null)
            {
                _warned = null;
                Reschedule(now + Delay());
            }
        }

        finish?.Invoke();
        PublishStatus();
        PublishHud(now);
    }

    public void SetMode(HardshipMode mode)
    {
        var now = _clock.GetUtcNow();
        Action? finish = null;
        lock (_lock)
        {
            if (mode == _mode)
            {
                return;
            }

            _mode = mode;
            _settings.Set(ModeSetting, mode.ToString().ToLowerInvariant());
            _modifier?.Dispose();
            _modifier = _economy.AddModifier(new IncomeModifier(IncomeStep.Hardship, _rules.For(mode).Multiplier));
            if (_warned is { } warned && !CanRun(warned))
            {
                _warned = null;
            }

            if (_active is { } active && !CanRun(active))
            {
                finish = Finish(active, HardshipEndReason.Cancelled, now);
            }

            // Новый режим меняет частоту, поэтому следующее усложнение планируется заново.
            if (_active is null && _warned is null)
            {
                Reschedule(now + Delay());
            }

            _log.Info($"Режим усложнений: {mode}");
        }

        finish?.Invoke();
        PublishStatus();
        PublishHud(now);
    }

    public void SetEnabled(string id, bool enabled)
    {
        var now = _clock.GetUtcNow();
        Action? finish = null;
        lock (_lock)
        {
            var changed = enabled ? _disabled.Remove(id) : _disabled.Add(id);
            if (!changed)
            {
                return;
            }

            _settings.Set(DisabledSetting, _disabled.Order(StringComparer.Ordinal).ToArray());
            if (!enabled && Involves(_active, id))
            {
                finish = Finish(_active!, HardshipEndReason.Cancelled, now);
            }

            if (!enabled && Involves(_warned, id))
            {
                _warned = null;
                Reschedule(now + Postpone());
            }
        }

        finish?.Invoke();
        PublishStatus();
        PublishHud(now);
    }

    /// <summary>«Не беспокоить» на время. Ноль выключает режим.</summary>
    public void SetQuiet(TimeSpan duration)
    {
        var now = _clock.GetUtcNow();
        lock (_lock)
        {
            if (duration <= TimeSpan.Zero)
            {
                _quietUntil = null;
                _saves.Remove(QuietSave);
            }
            else
            {
                _quietUntil = now + duration;
                _saves.Set(QuietSave, _quietUntil.Value);
            }
        }

        // Работающее усложнение снимет ближайший шаг, как при любом другом ограничении.
        Tick(null);
        PublishStatus();
    }

    /// <summary>Купленные улучшения: раннее предупреждение, короткие усложнения, щит.</summary>
    public void SetUpgrades(IReadOnlyList<UpgradeLevel> owned)
    {
        lock (_lock)
        {
            _owned = owned;
        }
    }

    /// <summary>Модуль усложнения сообщил, что не смог его включить.</summary>
    public void OnFailed(HardshipFailed failed)
    {
        lock (_lock)
        {
            _failed.Add(failed.Id);
        }
    }

    public void PublishStatus()
    {
        HardshipStatus status;
        lock (_lock)
        {
            var offered = _offered.Values.AsEnumerable();
            if (Pairs(_offered.Values).Count > 0)
            {
                offered = offered.Append(AnyCombo);
            }

            var entries = offered
                .OrderBy(info => info.Level)
                .ThenBy(info => info.Id, StringComparer.Ordinal)
                .Select(info => new HardshipEntry(info, !_disabled.Contains(info.Id)))
                .ToList();
            status = new HardshipStatus(
                _mode,
                _rules.For(_mode).Multiplier,
                entries,
                _active,
                _active is null ? null : _endsAt,
                _mode == HardshipMode.Off ? null : _warned is null ? _next : _startsAt,
                _quietUntil,
                _blocked,
                (_active ?? _warned) is { } skippable ? _rules.For(skippable).Skip : null);
        }

        _events.Publish(status);
    }

    /// <summary>Снимает работающее усложнение при остановке программы и убирает правку дохода.</summary>
    public void Dispose()
    {
        Action? finish = null;
        lock (_lock)
        {
            if (_active is { } active)
            {
                finish = Finish(active, HardshipEndReason.Cancelled, _clock.GetUtcNow());
            }

            _modifier?.Dispose();
            _modifier = null;
        }

        finish?.Invoke();
    }

    internal static HardshipMode ParseMode(string? value) =>
        Enum.TryParse<HardshipMode>(value, ignoreCase: true, out var mode) && Enum.IsDefined(mode) ? mode : HardshipMode.Normal;

    private void Launch(HardshipInfo hardship, DateTimeOffset now)
    {
        // Не включилась одна часть комбо — не работает всё комбо.
        var failed = !hardship.Ids.All(Begin);
        lock (_lock)
        {
            if (failed)
            {
                Reschedule(now + RetryAfterFailure);
            }
            else
            {
                _active = hardship;
                _last = hardship;
                _endsAt = now + Duration(hardship);
            }
        }

        if (failed)
        {
            StopAll(hardship);
            _events.Publish(new HardshipEnded(hardship, HardshipEndReason.Failed, 0));
            _log.Warn($"Усложнение не включилось: {hardship.Id}");
        }
        else
        {
            _log.Info($"Усложнение началось: {hardship.Id} до {_endsAt.ToLocalTime():HH:mm:ss}");
            _events.Publish(new HardshipStarted(hardship, _endsAt));
        }

        PublishStatus();
    }

    /// <summary>Просит модуль включить усложнение. False — не смог.</summary>
    private bool Begin(string id)
    {
        lock (_lock)
        {
            _failed.Remove(id);
        }

        // Модуль усложнения отвечает синхронно: ошибку включения он присылает в этом же вызове.
        _events.Publish(new HardshipStartRequested(id));
        lock (_lock)
        {
            return !_failed.Remove(id);
        }
    }

    private void StopAll(HardshipInfo hardship)
    {
        foreach (var id in hardship.Ids.Reverse())
        {
            _events.Publish(new HardshipStopRequested(id));
        }
    }

    /// <summary>Меняет состояние под замком и возвращает рассылку событий, которую нужно выполнить вне замка.</summary>
    private Action Finish(HardshipInfo hardship, HardshipEndReason reason, DateTimeOffset now)
    {
        _active = null;
        Reschedule(now + (reason == HardshipEndReason.Interrupted ? Postpone() : Delay()));
        var bonus = reason == HardshipEndReason.Survived ? _rules.For(hardship).Bonus : 0;
        return () =>
        {
            StopAll(hardship);
            var earned = bonus > 0 ? _economy.Earn(BonusSource, bonus) : 0;
            _log.Info($"Усложнение закончилось: {hardship.Id}, {reason}, бонус {earned}");
            _events.Publish(new HardshipEnded(hardship, reason, earned));
            PublishStatus();
        };
    }

    private bool CanRun(HardshipInfo hardship) => hardship.IsCombo
        ? _rules.Combo.ChanceIn(_mode) > 0 && !_disabled.Contains(HardshipInfo.ComboId) && hardship.Parts.All(CanRun)
        : _mode != HardshipMode.Off
        && !_disabled.Contains(hardship.Id)
        && _offered.ContainsKey(hardship.Id)
        && _rules.For(_mode).Weights[(int)hardship.Level] > 0;

    private HardshipInfo? Pick()
    {
        // Комбо решается отдельно от уровней: его доля не зависит от числа пар и весов режима.
        var pairs = Pairs(_offered.Values).Where(CanRun).Where(pair => pair.Id != _last?.Id).ToList();
        if (pairs.Count > 0 && _random.NextDouble() < _rules.Combo.ChanceIn(_mode))
        {
            return pairs[_random.Next(pairs.Count)];
        }

        var candidates = _offered.Values.Where(CanRun).ToList();

        // Одно и то же усложнение два раза подряд надоедает, если есть другие.
        if (candidates.Any(info => !Involves(_last, info.Id)))
        {
            candidates.RemoveAll(info => Involves(_last, info.Id));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var weights = _rules.For(_mode).Weights;

        // Вес уровня делится между его усложнениями: частота уровня не зависит от того, сколько их в нём.
        var perLevel = candidates.GroupBy(info => info.Level).ToDictionary(group => group.Key, group => group.Count());
        var total = candidates.Sum(info => weights[(int)info.Level] / perLevel[info.Level]);
        var roll = _random.NextDouble() * total;
        foreach (var info in candidates.OrderBy(info => info.Id, StringComparer.Ordinal))
        {
            roll -= weights[(int)info.Level] / perLevel[info.Level];
            if (roll < 0)
            {
                return info;
            }
        }

        return candidates[^1];
    }

    /// <summary>Все пары, которые можно совместить.</summary>
    private static List<HardshipInfo> Pairs(IEnumerable<HardshipInfo> hardships)
    {
        var all = hardships.OrderBy(info => info.Id, StringComparer.Ordinal).ToList();
        return
        [
            .. all.SelectMany((first, index) => all
                .Skip(index + 1)
                .Where(second => HardshipInfo.CanCombine(first, second))
                .Select(second => HardshipInfo.Combo(first, second))),
        ];
    }

    /// <summary>Относится ли код к усложнению: он сам, часть комбо или любое комбо.</summary>
    private static bool Involves(HardshipInfo? hardship, string id) =>
        hardship is not null && (hardship.Id == id || hardship.Ids.Contains(id) || (hardship.IsCombo && id == HardshipInfo.ComboId));

    /// <summary>Усложнение для запуска вручную: обычное, случайное комбо или пара вида <c>combo:wind+snow</c>.</summary>
    private HardshipInfo? Find(string id)
    {
        if (_offered.TryGetValue(id, out var single))
        {
            return single;
        }

        var pairs = Pairs(_offered.Values);
        return id == HardshipInfo.ComboId
            ? pairs.Count == 0 ? null : pairs[_random.Next(pairs.Count)]
            : pairs.Find(pair => pair.Id == id);
    }

    private HardshipInfo? PickAny()
    {
        var candidates = _offered.Values.Where(info => !_disabled.Contains(info.Id)).ToList();
        return candidates.Count == 0 ? null : candidates[_random.Next(candidates.Count)];
    }

    /// <summary>
    /// Часы перевели назад: сроки сдвигаются вместе с ними, иначе усложнение длилось бы лишние часы. Вызывается под замком.
    /// </summary>
    private void FollowClock(DateTimeOffset now)
    {
        var back = _lastTick - now;
        _lastTick = now;
        if (back <= TimeSpan.Zero)
        {
            return;
        }

        if (_active is not null)
        {
            _endsAt -= back;
        }

        if (_warned is not null)
        {
            _startsAt -= back;
        }

        Reschedule(_next - back);
        if (_quietUntil is { } quiet)
        {
            _quietUntil = quiet - back;
            _saves.Set(QuietSave, _quietUntil.Value);
        }

        _log.Info($"Часы переведены назад на {back}: сроки усложнений сдвинуты");
    }

    private void Reschedule(DateTimeOffset next)
    {
        _next = next;
        _saves.Set(NextSave, next);
    }

    private TimeSpan Interval()
    {
        var minutes = _settings.Get<double?>(IntervalSetting) is > 0 and < 24 * 60 and var custom ? custom : _rules.IntervalMinutes;
        var frequency = _rules.For(_mode).Frequency;
        return TimeSpan.FromMinutes(frequency > 0 ? minutes / frequency : minutes);
    }

    /// <summary>Интервал со случайным разбросом.</summary>
    private TimeSpan Delay()
    {
        var interval = Interval();
        var spread = TimeSpan.FromMinutes(_rules.SpreadMinutes * interval.TotalMinutes / Math.Max(_rules.IntervalMinutes, 1));
        var delay = interval + spread * (_random.NextDouble() * 2 - 1);
        return delay < TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : delay;
    }

    private TimeSpan Postpone() =>
        TimeSpan.FromMinutes(_settings.Get<double?>(PostponeSetting) is > 0 and < 24 * 60 and var custom ? custom : _rules.PostponeMinutes);

    private TimeSpan Duration(HardshipInfo hardship)
    {
        var rules = _rules.For(hardship);
        var shorter = Math.Clamp(UpgradeEffects.Total(_owned, DurationEffect, "percent"), 0, MaxShorterPercent);
        return TimeSpan.FromSeconds(rules.Min + (_random.NextDouble() * (rules.Max - rules.Min))) * (double)(1 - (shorter / 100));
    }

    /// <summary>
    /// Заряженный щит отменяет усложнение ещё до предупреждения. Вызывается под замком, действие — вне его.
    /// Null — щита нет или он заряжается.
    /// </summary>
    private Action? Shield(HardshipInfo hardship, DateTimeOffset now)
    {
        var hours = UpgradeEffects.Of(_owned, ShieldEffect)
            .Select(item => (double)Math.Max(1, item.Upgrade.Number("hours", 24)) / item.Level)
            .DefaultIfEmpty(0)
            .Min();
        if (hours <= 0 || _saves.Get<DateTimeOffset?>(ShieldSave) > now)
        {
            return null;
        }

        var ready = now + TimeSpan.FromHours(hours);
        _saves.Set(ShieldSave, ready);
        Reschedule(now + Delay());
        return () =>
        {
            _log.Info($"Щит отразил усложнение: {hardship.Id}, снова готов {ready.ToLocalTime():dd.MM HH:mm}");
            _events.Publish(new StatCounted("hardships.shielded"));
            _events.Publish(new HardshipShielded(hardship, ready));
        };
    }

    private void PublishHud(DateTimeOffset now)
    {
        string? text;
        lock (_lock)
        {
            text = _active is { } active
                ? $"{Title(active)} {Clock(_endsAt - now)}"
                : _warned is { } warned
                    ? _texts.Get("hardships.hud.soon", Title(warned), Clock(_startsAt - now))
                    : _quietUntil is not null ? _texts.Get("hardships.hud.quiet") : null;
            if (_hudPublished && text == _hudText)
            {
                return;
            }

            _hudText = text;
            _hudPublished = true;
        }

        _events.Publish(new HudStatusChanged(HudSlot.Hardship, text));
    }

    /// <summary>Название для HUD. Два названия комбо туда не помещаются.</summary>
    private string Title(HardshipInfo info) => _texts.HardshipTitle(info.IsCombo ? AnyCombo : info);

    private static string Clock(TimeSpan left)
    {
        var seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
