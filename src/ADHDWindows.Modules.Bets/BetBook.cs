using System.Globalization;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Cosmetics;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Hud;
using ADHDWindows.Core.Input;
using ADHDWindows.Core.Locks;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.Media;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Storage;

namespace ADHDWindows.Modules.Bets;

/// <summary>Пари в сохранении. <paramref name="Broken"/> — условие нарушено, ставка сгорит при ближайшей проверке.</summary>
public sealed record BetState(
    string Id,
    string? Subject,
    string Title,
    long Stake,
    decimal Multiplier,
    double Goal,
    double Limit,
    double Elapsed = 0,
    double Progress = 0,
    bool Broken = false);

/// <summary>
/// Пари игрока: одно за раз. Обработчики событий только отмечают прогресс и нарушения, а итог подводит
/// <see cref="Tick"/>. Отсчёт идёт, только пока программа работает: выход и сон ставят пари на паузу.
/// Методы можно вызывать из любого потока.
/// </summary>
public sealed class BetBook
{
    public const string StateKey = "active";
    public const string RateKey = "hourlyIncome";

    /// <summary>Сколько времени после начала пари или запуска программы есть, чтобы закрыть сайт, видео или игру.</summary>
    public static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

    /// <summary>Больше этого за одну проверку не засчитывается: значит, компьютер спал.</summary>
    public static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(5);

    /// <summary>За сколько часов сглаживается средний доход.</summary>
    private const double RateHours = 3;
    private const string DeveloperSource = "developer";
    private const string VideoSource = "video";
    private const string GameSource = "game";

    /// <summary>Укус змейки: монетки забирает усложнение, а не игрок.</summary>
    private const string SnakeReason = "hardship:snake";

    private readonly BetCatalog _catalog;
    private readonly IEconomy _economy;
    private readonly IEventBus _events;
    private readonly IKeyValueStore _saves;
    private readonly TextCatalog _texts;
    private readonly TimeProvider _clock;
    private readonly ILog _log;
    private readonly Lock _lock = new();

    private BetState? _active;
    private bool _busy;
    private bool _dirty;
    private bool _stopping;
    private TimeSpan _sinceResume;
    private DateTimeOffset _lastTick;
    private double _hourlyIncome;
    private long _earnedSinceTick;

    private SiteWatchChanged _sites = new(false, []);
    private IReadOnlyList<CollectionItem> _collection = [];
    private HardshipStatus? _hardships;
    private RandomEventStatus? _randomEvents;
    private int _openQuests;
    private string? _runningHardship;
    private string? _runningEvent;
    private IReadOnlyList<string> _watched = [];
    private string? _published;
    private string? _hud;

    public BetBook(BetCatalog catalog, IEconomy economy, IEventBus events, IKeyValueStore saves, TextCatalog texts, TimeProvider clock, ILog log)
    {
        _catalog = catalog;
        _economy = economy;
        _events = events;
        _saves = saves;
        _texts = texts;
        _clock = clock;
        _log = log;
        _lastTick = clock.GetUtcNow();
        _active = saves.Get<BetState>(StateKey);
        _hourlyIncome = Math.Max(0, saves.Get<double>(RateKey));
        if (_active is { } active)
        {
            log.Info($"Продолжается пари {active.Id}, ставка {active.Stake}");
        }
    }

    public BetView? Active
    {
        get
        {
            lock (_lock)
            {
                return _active is { } active ? View(active) : null;
            }
        }
    }

    public IReadOnlyList<BetOffer> Offers
    {
        get
        {
            lock (_lock)
            {
                return OffersLocked();
            }
        }
    }

    /// <summary>Заключает пари. False — пари не началось, ставка не списана.</summary>
    public bool Place(string id, string? subjectKey, long stake)
    {
        BetState state;
        lock (_lock)
        {
            if (_active is not null || _busy)
            {
                return Deny(BetDenial.Busy);
            }

            var offer = OffersLocked().FirstOrDefault(item => item.Id == id);
            var subject = offer?.Subjects.FirstOrDefault(item => item.Key == subjectKey);
            if (offer is null || (offer.Subjects.Count > 0 && subject is null))
            {
                return Deny(BetDenial.Unavailable);
            }

            if (stake < _catalog.Limits.Min || stake > _catalog.Limits.Most(_economy.Balance))
            {
                return Deny(BetDenial.Stake);
            }

            var template = Template(id)!;
            state = new BetState(id, subject?.Key, offer.TitleFor(subject), stake, template.Multiplier, GoalOf(template), template.Seconds);
            _busy = true;
        }

        var placed = false;
        try
        {
            Atomically(() =>
            {
                if (_economy.TrySpend(stake, BetCodes.StakeReason))
                {
                    lock (_lock)
                    {
                        _sinceResume = TimeSpan.Zero;
                        _runningHardship = null;
                        _runningEvent = null;
                        Store(state);
                    }

                    placed = true;
                }
            });
        }
        finally
        {
            lock (_lock)
            {
                _busy = false;
            }
        }

        if (!placed)
        {
            return Deny(BetDenial.Stake);
        }

        _log.Info($"Пари {id}: «{state.Title}», ставка {stake}, выигрыш ×{state.Multiplier}");
        Watch();
        Publish();
        _events.Publish(new BetPlaced(Active ?? View(state)));
        _events.Publish(new FeedPosted("dice", _texts.Get("feed.bet.placed", state.Title, stake)));
        return true;
    }

    /// <summary>Игрок сдаётся: ставка сгорает.</summary>
    public void Surrender() => Settle(BetOutcome.Lost);

    /// <summary>Аварийная остановка: ставка возвращается.</summary>
    public void Return() => Settle(BetOutcome.Returned);

    /// <summary>Программа закрывается. Усложнения и события сейчас снимет она сама, а не игрок.</summary>
    public void OnStopping()
    {
        lock (_lock)
        {
            _stopping = true;
        }
    }

    /// <summary>Записывает накопленное с прошлой проверки.</summary>
    public void Flush()
    {
        lock (_lock)
        {
            StoreIfDirty();
        }
    }

    /// <summary>Раз в секунду: двигает отсчёт и подводит итог.</summary>
    public void Tick()
    {
        BetOutcome? outcome = null;
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            var step = now - _lastTick;
            _lastTick = now;
            step = step < TimeSpan.Zero ? TimeSpan.Zero : step > MaxStep ? MaxStep : step;
            LearnIncome(step);
            if (_active is { } active && !_stopping)
            {
                outcome = Judge(active, step);
            }

            StoreIfDirty();
        }

        if (outcome is { } found)
        {
            Settle(found);
            return;
        }

        PublishIfChanged();
    }

    public void OnClick(ClickCounted click) => Advance(BetKind.Clicks, 1);

    public void OnEarned(CoinsEarned earned)
    {
        // Выигрыш пари не должен помогать следующему пари.
        if (earned.Amount <= 0 || earned.Source is BetCodes.Source or DeveloperSource)
        {
            return;
        }

        lock (_lock)
        {
            _earnedSinceTick += Math.Min(earned.Amount, int.MaxValue);
        }

        Advance(BetKind.Earn, earned.Amount);
    }

    public void OnSpent(CoinsSpent spent)
    {
        if (spent.Amount > 0 && spent.Reason is not (BetCodes.StakeReason or SnakeReason))
        {
            Break(BetKind.NoSpend);
        }
    }

    public void OnMedia(MediaTimeCounted counted)
    {
        if (counted.Seconds <= 0)
        {
            return;
        }

        if (counted.Source == VideoSource)
        {
            Break(BetKind.NoVideo, grace: true);
        }
        else if (counted.Source == GameSource)
        {
            Break(BetKind.NoGames, grace: true);
        }
    }

    public void OnQuestCompleted(QuestCompleted completed) => Advance(BetKind.Quests, 1);

    public void OnQuests(QuestsChanged change)
    {
        lock (_lock)
        {
            _openQuests = change.Quests.Count(quest => !quest.Completed);
        }
    }

    public void OnSites(SiteWatchChanged change)
    {
        lock (_lock)
        {
            _sites = change;
        }
    }

    public void OnCollection(CollectionChanged change)
    {
        lock (_lock)
        {
            _collection = change.Items;
        }
    }

    public void OnHardshipStatus(HardshipStatus status)
    {
        lock (_lock)
        {
            _hardships = status;
        }
    }

    public void OnHardshipStarted(HardshipStarted started)
    {
        lock (_lock)
        {
            _runningHardship = started.Hardship.Id;
        }
    }

    public void OnHardshipEnded(HardshipEnded ended)
    {
        bool quiet;
        lock (_lock)
        {
            // Усложнение, начатое до пари, не считается: иначе ставку можно сделать за секунду до его конца.
            if (_runningHardship != ended.Hardship.Id)
            {
                return;
            }

            _runningHardship = null;
            quiet = _hardships?.QuietUntil is { } until && until > _clock.GetUtcNow();
        }

        switch (ended.Reason)
        {
            case HardshipEndReason.Survived:
                Advance(BetKind.Hardships, 1);
                break;
            case HardshipEndReason.Cancelled:
            case HardshipEndReason.Interrupted when quiet:
                Break(BetKind.Hardships);
                break;
        }
    }

    public void OnHardshipSkipped(HardshipSkipped skipped) => Break(BetKind.Hardships);

    public void OnRandomEventStatus(RandomEventStatus status)
    {
        lock (_lock)
        {
            _randomEvents = status;
        }
    }

    public void OnRandomEventStarted(RandomEventStarted started)
    {
        lock (_lock)
        {
            _runningEvent = Counts(started.Event) && started.Variant != RandomEventVariants.Manual ? started.Event.Id : null;
        }
    }

    public void OnRandomEventEnded(RandomEventEnded ended)
    {
        lock (_lock)
        {
            if (_runningEvent != ended.Event.Id)
            {
                return;
            }

            _runningEvent = null;
        }

        switch (ended.Reason)
        {
            case RandomEventEndReason.Completed:
                Advance(BetKind.Events, 1);
                break;
            case RandomEventEndReason.Missed:
            case RandomEventEndReason.Cancelled:
                Break(BetKind.Events);
                break;
        }
    }

    /// <summary>Новый круг. Пока идёт пари, престиж закрыт, поэтому обычно здесь делать нечего.</summary>
    public void OnCycleReset()
    {
        lock (_lock)
        {
            if (_active is null)
            {
                return;
            }

            _log.Warn("Пари снято вместе с балансом прошлого круга");
            Clear();
        }
    }

    /// <summary>Просит расширение следить за сайтом из пари. Без такого пари наблюдения нет.</summary>
    public void Watch(bool force = false)
    {
        IReadOnlyList<string> domains;
        lock (_lock)
        {
            domains = _active is { Subject: { } key } active && Template(active.Id)?.Kind == BetKind.Site && DomainOf(key) is { } domain ? [domain] : [];
            if (!force && domains.SequenceEqual(_watched))
            {
                return;
            }

            _watched = domains;
        }

        _events.Publish(new SiteWatchRequested(domains));
    }

    public void Publish()
    {
        lock (_lock)
        {
            _published = null;
            _hud = null;
        }

        PublishIfChanged();
    }

    private void PublishIfChanged()
    {
        BetsChanged change;
        lock (_lock)
        {
            change = new BetsChanged(_catalog.Limits, OffersLocked(), _active is { } active ? View(active) : null);
            var signature = string.Join('|', change.Offers.Select(offer => $"{offer.Id}:{offer.Title}:{string.Join(',', offer.Subjects)}")) + "#" + change.Active;
            if (signature == _published)
            {
                return;
            }

            _published = signature;
        }

        _events.Publish(change);
        var hud = change.Active is { } bet ? HudText(bet) : string.Empty;
        if (hud != _hud)
        {
            _hud = hud;
            _events.Publish(new HudStatusChanged(HudSlot.Bet, hud.Length == 0 ? null : hud));
        }
    }

    private string HudText(BetView bet)
    {
        var parts = new List<string>();
        if (bet.Goal > 0)
        {
            parts.Add($"{Math.Floor(bet.Progress).ToString(CultureInfo.InvariantCulture)}/{bet.Goal.ToString(CultureInfo.InvariantCulture)}");
        }

        if (bet.Wait != BetWait.None)
        {
            parts.Add(_texts.Get("bets.paused"));
        }
        else if (bet.Limit > 0)
        {
            parts.Add(QuestFormat.Remaining(TimeSpan.FromSeconds(bet.Left)));
        }

        return $"{bet.Title} {string.Join(' ', parts)}";
    }

    private BetOutcome? Judge(BetState active, TimeSpan step)
    {
        var template = Template(active.Id);
        if (template is null)
        {
            _log.Warn($"Пари {active.Id} больше нет в данных, ставка возвращается");
            return BetOutcome.Returned;
        }

        if (active.Broken)
        {
            return BetOutcome.Lost;
        }

        // Цель проверяется раньше отсчёта: последний клик в последнюю секунду засчитывается.
        if (active.Goal > 0 && active.Progress >= active.Goal)
        {
            return BetOutcome.Won;
        }

        if (WaitOf(template) != BetWait.None)
        {
            return null;
        }

        _sinceResume += step;
        if (template.Kind == BetKind.Site && _sinceResume > Grace && DomainOf(active.Subject) is { } domain && _sites.OnScreen.Contains(domain))
        {
            return BetOutcome.Lost;
        }

        if (active.Limit <= 0)
        {
            return null;
        }

        _active = active = active with { Elapsed = Math.Min(active.Limit, active.Elapsed + step.TotalSeconds) };
        _dirty = true;
        if (active.Elapsed < active.Limit)
        {
            return null;
        }

        return active.Goal > 0 ? BetOutcome.Lost : BetOutcome.Won;
    }

    /// <summary>Пари снимается ровно один раз: кто первым забрал его из-под замка, тот и платит.</summary>
    private void Settle(BetOutcome outcome)
    {
        BetState? settled = null;
        BetView? view = null;
        long earned = 0;
        Atomically(() =>
        {
            lock (_lock)
            {
                settled = _active;
                if (settled is null)
                {
                    return;
                }

                view = View(settled);
                Clear();
            }

            if (outcome != BetOutcome.Lost)
            {
                _economy.Refund(settled.Stake, BetCodes.StakeReason);
            }

            if (outcome == BetOutcome.Won)
            {
                earned = _economy.EarnExact(BetCodes.Source, BetMath.Win(settled.Stake, settled.Multiplier));
            }
        });

        if (settled is null || view is null)
        {
            return;
        }

        _log.Info($"Пари {settled.Id}: {outcome}, ставка {settled.Stake}, выигрыш {earned}");
        Watch();
        Publish();
        _events.Publish(new BetFinished(view, outcome, earned));
        switch (outcome)
        {
            case BetOutcome.Won:
                _events.Publish(new StatCounted(BetCodes.WonCounter));
                _events.Publish(new FeedPosted("dice", _texts.Get("feed.bet.won", settled.Title, earned)));
                _events.Publish(new SoundCueRequested("quest"));
                break;
            case BetOutcome.Lost:
                _events.Publish(new StatCounted(BetCodes.LostCounter));
                _events.Publish(new FeedPosted("dice", _texts.Get("feed.bet.lost", settled.Title, settled.Stake)));
                _events.Publish(new SoundCueRequested("denied"));
                break;
            default:
                _events.Publish(new FeedPosted("dice", _texts.Get("feed.bet.returned", settled.Title, settled.Stake)));
                break;
        }
    }

    private void Advance(BetKind kind, double amount)
    {
        lock (_lock)
        {
            if (Running(kind) is { } active)
            {
                _active = active with { Progress = Math.Min(active.Goal, active.Progress + amount) };
                _dirty = true;
            }
        }
    }

    private void Break(BetKind kind, bool grace = false)
    {
        lock (_lock)
        {
            if (Running(kind) is { } active && (!grace || _sinceResume > Grace))
            {
                _active = active with { Broken = true };
                _dirty = true;
            }
        }
    }

    /// <summary>Идущее пари этого вида, итог которого ещё не решён.</summary>
    private BetState? Running(BetKind kind) =>
        _active is { Broken: false } active && !_stopping && Template(active.Id)?.Kind == kind && (active.Goal <= 0 || active.Progress < active.Goal)
            ? active
            : null;

    private IReadOnlyList<BetOffer> OffersLocked()
    {
        var offers = new List<BetOffer>();
        foreach (var template in _catalog.Bets)
        {
            var subjects = template.Kind == BetKind.Site ? Sites() : [];
            if (!IsPossible(template, subjects))
            {
                continue;
            }

            var title = _texts.Get($"bets.{template.Id}.title")
                .Replace("{goal}", GoalOf(template).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            offers.Add(new BetOffer(template.Id, title, _texts.Get($"bets.{template.Id}.text"), template.Icon, template.Tier, template.Multiplier, subjects));
        }

        return offers;
    }

    /// <summary>Выполнимо ли пари и можно ли проверить его честно.</summary>
    private bool IsPossible(BetTemplate template, IReadOnlyList<BetSubject> subjects) =>
        WaitOf(template) == BetWait.None && template.Kind switch
        {
            BetKind.Site => subjects.Count > 0,
            BetKind.NoVideo => _collection.Any(item => item.Kind == LockKind.Site),
            BetKind.NoGames => _collection.Any(item => item.Kind == LockKind.Game),
            BetKind.Quests => _openQuests >= template.Goal,
            _ => true,
        };

    private BetWait WaitOf(BetTemplate template) => template.Kind switch
    {
        BetKind.Site or BetKind.NoVideo when !_sites.Available => BetWait.Extension,
        BetKind.Hardships when !HardshipsRun() => BetWait.Hardships,
        BetKind.Events when _randomEvents is not { } status || status.Frequency == RandomEventFrequency.Off
            || !status.Events.Any(entry => entry.Enabled && Counts(entry.Event)) => BetWait.Events,
        _ => BetWait.None,
    };

    private bool HardshipsRun() =>
        _hardships is { } status
        && status.Mode != HardshipMode.Off
        && !(status.QuietUntil > _clock.GetUtcNow())
        && status.Hardships.Any(entry => entry.Enabled
            && entry.Hardship.Id != HardshipInfo.ComboId
            && (status.Mode != HardshipMode.Soft || entry.Hardship.Level == HardshipLevel.Easy));

    /// <summary>Пассивные события вроде счастливого часа упустить нельзя, спорить на них нечестно.</summary>
    private static bool Counts(RandomEventInfo info) => info.Resources != HardshipResources.None;

    private IReadOnlyList<BetSubject> Sites() =>
        [.. _collection
            .Where(item => item.Kind == LockKind.Site && DomainOf(item.Key) is not null)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => new BetSubject(item.Key, item.Name))];

    private static string? DomainOf(string? key) =>
        key is not null && key.IndexOf(':') is > 0 and var colon && colon < key.Length - 1 ? key[(colon + 1)..] : null;

    private double GoalOf(BetTemplate template)
    {
        if (template.Kind != BetKind.Earn)
        {
            return template.Goal;
        }

        var usual = Math.Min(_hourlyIncome, 1e12) * template.Minutes / 60 * template.Boost;

        // Круглая цель: меняющееся с каждой монеткой число в списке пари мешало бы читать.
        var step = Math.Pow(10, Math.Max(1, Math.Floor(Math.Log10(Math.Max(10, usual))) - 1));
        return Math.Max(template.Goal, Math.Ceiling(usual / step) * step);
    }

    private void LearnIncome(TimeSpan step)
    {
        if (step <= TimeSpan.Zero)
        {
            return;
        }

        var weight = 1 - Math.Exp(-step.TotalHours / RateHours);
        _hourlyIncome += ((_earnedSinceTick / step.TotalHours) - _hourlyIncome) * weight;
        _earnedSinceTick = 0;
        _saves.Set(RateKey, Math.Round(_hourlyIncome, 2));
    }

    private BetView View(BetState state)
    {
        var template = Template(state.Id);
        return new BetView(
            state.Id,
            state.Title,
            template?.Icon ?? "dice",
            state.Stake,
            BetMath.Win(state.Stake, state.Multiplier),
            state.Progress,
            state.Goal,
            state.Elapsed,
            state.Limit,
            template is null ? BetWait.None : WaitOf(template));
    }

    private BetTemplate? Template(string id) => _catalog.Bets.FirstOrDefault(bet => bet.Id == id);

    private void Store(BetState state)
    {
        _active = state;
        _dirty = false;
        _saves.Set(StateKey, state);
    }

    private void StoreIfDirty()
    {
        if (_dirty && _active is { } active)
        {
            Store(active);
        }
    }

    private void Clear()
    {
        _active = null;
        _dirty = false;
        _saves.Remove(StateKey);
    }

    private bool Deny(BetDenial reason)
    {
        _events.Publish(new BetDenied(reason));
        return false;
    }

    /// <summary>Списание или выплата и само пари попадают на диск одной записью, иначе сбой между ними удвоил бы ставку.</summary>
    private void Atomically(Action apply)
    {
        var done = false;
        _events.Publish(new AtomicSaveRequested(() =>
        {
            done = true;
            apply();
        }));
        if (!done)
        {
            apply();
        }
    }
}
