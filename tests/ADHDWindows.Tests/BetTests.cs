using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ADHDWindows.App.Bets;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Hosting;
using ADHDWindows.Core.Input;
using ADHDWindows.Core.Locks;
using ADHDWindows.Core.Media;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;
using ADHDWindows.Modules.Bets;
using Xunit;

namespace ADHDWindows.Tests;

public sealed class BetTests
{
    private static readonly HardshipInfo Wind = new("wind", HardshipLevel.Easy, HardshipResources.CursorMotion);
    private static readonly RandomEventInfo Goblin = new("goblin", HardshipResources.Screen);

    private readonly RecordingLog _log = new();
    private readonly EventBus _bus;
    private readonly MemoryStore _store = new();
    private readonly ManualClock _clock = new();
    private readonly CoinEconomy _economy;
    private readonly TextCatalog _texts;
    private readonly BetCatalog _catalog;
    private readonly List<BetFinished> _finished = [];
    private readonly List<BetDenial> _denied = [];
    private readonly BetBook _book;

    public BetTests()
    {
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), _log);
        data.Load();
        _texts = new TextCatalog(data, "ru", _log);
        _texts.Use("ru");
        _catalog = BetCatalog.Load(data, _log);
        _bus = new EventBus(_log);
        _economy = new CoinEconomy(_store, _bus, _clock);
        _economy.Earn("click", 1000);
        _bus.Subscribe<BetFinished>(_finished.Add);
        _bus.Subscribe<BetDenied>(denied => _denied.Add(denied.Reason));
        _book = Book();
        _bus.Subscribe<CoinsSpent>(_book.OnSpent);
        _bus.Subscribe<CoinsEarned>(_book.OnEarned);
        OfferEverything(_book);
    }

    private BetBook Book() => new(_catalog, _economy, _bus, _store, _texts, _clock, _log);

    private static void OfferEverything(BetBook book)
    {
        book.OnSites(new SiteWatchChanged(true, []));
        book.OnCollection(new CollectionChanged(
            [
                new CollectionItem("site:youtube.com", "YouTube", LockKind.Site, 100, default),
                new CollectionItem("game:steam:1", "Игра", LockKind.Game, 100, default),
            ],
            []));
        book.OnQuests(new QuestsChanged([Quest("a"), Quest("b")]));
        book.OnHardshipStatus(Hardships(HardshipMode.Normal));
        book.OnRandomEventStatus(new RandomEventStatus(RandomEventFrequency.Normal, [new RandomEventEntry(Goblin, true)], null, null, null));
    }

    private static QuestView Quest(string id) => new(id, id, QuestTier.Easy, id, "quest", 0, 1, QuestUnit.Count, 1, default, default, false);

    private static HardshipStatus Hardships(HardshipMode mode, DateTimeOffset? quiet = null) =>
        new(mode, 1, [new HardshipEntry(Wind, true)], null, null, null, quiet, quiet is null ? null : "quiet");

    private void Run(double seconds)
    {
        for (var second = 0; second < seconds; second++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            _book.Tick();
        }
    }

    private void End(HardshipEndReason reason)
    {
        _book.OnHardshipStarted(new HardshipStarted(Wind, default));
        _book.OnHardshipEnded(new HardshipEnded(Wind, reason, 0));
        _book.Tick();
    }

    [Fact]
    public void Stake_is_taken_at_once_and_the_win_comes_once_without_bonuses()
    {
        using var bonus = _economy.AddModifier(new IncomeModifier(IncomeStep.Upgrade, 10));
        Assert.True(_book.Place("site30", "site:youtube.com", 100));
        Assert.Equal(900, _economy.Balance);
        Assert.False(_book.Place("noSpend60", null, 50));
        Assert.Equal(BetDenial.Busy, _denied[^1]);

        Run(30 * 60 - 1);
        Assert.Empty(_finished);
        Run(1);

        var done = Assert.Single(_finished);
        Assert.Equal((BetOutcome.Won, 30L), (done.Outcome, done.Earned));
        Assert.Equal(1030, _economy.Balance);
        Parallel.For(0, 8, _ => _book.Tick());
        _book.Surrender();
        Assert.Single(_finished);
        Assert.Equal(1030, _economy.Balance);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(101)]
    [InlineData(-5)]
    public void Stake_stays_within_the_limits(long stake)
    {
        Assert.False(_book.Place("noSpend60", null, stake));
        Assert.Equal(BetDenial.Stake, Assert.Single(_denied));
        Assert.Equal(1000, _economy.Balance);
    }

    [Fact]
    public void Limits_are_a_tenth_of_the_balance_up_to_the_maximum()
    {
        var limits = _catalog.Limits;
        Assert.Equal([0L, 10, 500, 1000, 1000], new long[] { 99, 100, 5000, 10_000, long.MaxValue }.Select(limits.Most));
    }

    [Fact]
    public void Impossible_bets_are_not_offered()
    {
        Assert.Equal(_catalog.Bets.Count, _book.Offers.Count);

        _book.OnSites(new SiteWatchChanged(false, []));
        _book.OnCollection(new CollectionChanged([], []));
        _book.OnQuests(new QuestsChanged([Quest("a")]));
        _book.OnHardshipStatus(Hardships(HardshipMode.Off));
        _book.OnRandomEventStatus(new RandomEventStatus(RandomEventFrequency.Off, [new RandomEventEntry(Goblin, true)], null, null, null));
        Assert.Equal(["noSpend60", "noSpend120", "clicks500", "clicks1000", "earn60"], _book.Offers.Select(offer => offer.Id));

        Assert.False(_book.Place("hardships2", null, 50));
        Assert.Equal(BetDenial.Unavailable, _denied[^1]);
        Assert.Equal(1000, _economy.Balance);

        // «Не беспокоить» и чужой сайт тоже закрывают пари.
        _book.OnHardshipStatus(Hardships(HardshipMode.Normal, _clock.GetUtcNow().AddHours(1)));
        Assert.DoesNotContain(_book.Offers, offer => offer.Id == "hardships2");
        OfferEverything(_book);
        Assert.False(_book.Place("site30", "site:vk.com", 50));
    }

    [Fact]
    public void Opened_site_burns_the_stake_after_the_grace()
    {
        var watched = new List<string>();
        _bus.Subscribe<SiteWatchRequested>(request => watched.Add(string.Join(',', request.Domains)));
        _book.OnSites(new SiteWatchChanged(true, ["youtube.com"]));
        _book.Place("site30", "site:youtube.com", 100);
        Run(10);
        _book.OnSites(new SiteWatchChanged(true, []));
        Run(60);
        Assert.Empty(_finished);

        // Без расширения нарушения не видно, поэтому отсчёт стоит.
        var elapsed = _book.Active!.Elapsed;
        _book.OnSites(new SiteWatchChanged(false, []));
        Run(100);
        Assert.Equal((elapsed, BetWait.Extension), (_book.Active!.Elapsed, _book.Active.Wait));

        _book.OnSites(new SiteWatchChanged(true, ["youtube.com"]));
        Run(1);
        Assert.Equal(BetOutcome.Lost, Assert.Single(_finished).Outcome);
        Assert.Equal(900, _economy.Balance);
        Assert.Equal(["youtube.com", ""], watched);
    }

    [Fact]
    public void Spending_breaks_thrift_but_the_snake_does_not()
    {
        _book.Place("noSpend60", null, 100);
        _economy.TrySpend(1, "hardship:snake");
        Run(5);
        Assert.Empty(_finished);
        _economy.TrySpend(1, "upgrade:x");
        Run(1);
        Assert.Equal(BetOutcome.Lost, Assert.Single(_finished).Outcome);
    }

    [Fact]
    public void Abstinence_breaks_only_on_its_own_activity()
    {
        _book.Place("noGames60", null, 100);
        _book.OnMedia(new MediaTimeCounted("game", "x", 5));
        Run(20);
        _book.OnMedia(new MediaTimeCounted("video", "x", 5));
        Run(5);
        Assert.Empty(_finished);
        _book.OnMedia(new MediaTimeCounted("game", "x", 5));
        Run(1);
        Assert.Equal(BetOutcome.Lost, Assert.Single(_finished).Outcome);
    }

    [Fact]
    public void Clicks_must_fit_into_the_time()
    {
        _book.Place("clicks500", null, 100);
        for (var click = 0; click < 499; click++)
        {
            _book.OnClick(new ClickCounted(MouseButton.Left, default));
        }

        Run(299);
        Assert.Empty(_finished);
        _book.OnClick(new ClickCounted(MouseButton.Left, default));
        Run(1);
        Assert.Equal((BetOutcome.Won, 70L), (Assert.Single(_finished).Outcome, _finished[0].Earned));

        _book.Place("clicks500", null, 100);
        Run(300);
        Assert.Equal(BetOutcome.Lost, _finished[^1].Outcome);
    }

    [Fact]
    public void Survived_hardships_count_and_skipped_ones_burn_the_stake()
    {
        // Усложнение, начатое до пари, не засчитывается.
        _book.OnHardshipStarted(new HardshipStarted(Wind, default));
        _book.Place("hardships2", null, 100);
        _book.OnHardshipEnded(new HardshipEnded(Wind, HardshipEndReason.Survived, 0));
        Assert.Equal(0, _book.Active!.Progress);

        // Снятое защитой Windows — не вина игрока.
        End(HardshipEndReason.Survived);
        End(HardshipEndReason.Interrupted);
        Assert.Equal(1, _book.Active!.Progress);
        End(HardshipEndReason.Survived);
        Assert.Equal((BetOutcome.Won, 100L), (Assert.Single(_finished).Outcome, _finished[0].Earned));

        _book.Place("hardships2", null, 100);
        End(HardshipEndReason.Survived);
        _book.OnHardshipSkipped(new HardshipSkipped(Wind, 10));
        End(HardshipEndReason.Survived);
        Assert.Equal(BetOutcome.Lost, _finished[^1].Outcome);

        _book.Place("hardships2", null, 100);
        _book.OnHardshipStatus(Hardships(HardshipMode.Normal, _clock.GetUtcNow().AddHours(1)));
        End(HardshipEndReason.Interrupted);
        Assert.Equal((3, BetOutcome.Lost), (_finished.Count, _finished[^1].Outcome));
    }

    [Fact]
    public void Closing_the_program_does_not_count_as_giving_up()
    {
        _book.Place("hardships2", null, 100);
        _book.OnHardshipStarted(new HardshipStarted(Wind, default));
        _book.OnStopping();
        _book.OnHardshipEnded(new HardshipEnded(Wind, HardshipEndReason.Cancelled, 0));
        _book.Tick();
        _book.Flush();
        Assert.Empty(_finished);
        Assert.NotNull(Book().Active);
    }

    [Fact]
    public void Missed_event_burns_the_stake_and_passive_ones_do_not_count()
    {
        var hour = new RandomEventInfo("luckyHour", HardshipResources.None);
        _book.Place("event1", null, 100);
        _book.OnRandomEventStarted(new RandomEventStarted(hour, null, default));
        _book.OnRandomEventEnded(new RandomEventEnded(hour, RandomEventEndReason.Completed, 0));
        _book.OnRandomEventStarted(new RandomEventStarted(Goblin, RandomEventVariants.Manual, default));
        _book.OnRandomEventEnded(new RandomEventEnded(Goblin, RandomEventEndReason.Completed, 0));
        Run(1);
        Assert.Empty(_finished);
        _book.OnRandomEventStarted(new RandomEventStarted(Goblin, null, default));
        _book.OnRandomEventEnded(new RandomEventEnded(Goblin, RandomEventEndReason.Missed, 0));
        Run(1);
        Assert.Equal(BetOutcome.Lost, Assert.Single(_finished).Outcome);
    }

    [Fact]
    public void Earning_goal_follows_the_usual_income_and_ignores_bets()
    {
        Assert.Contains(_book.Offers, offer => offer.Title == "Заработаю 100 за час");
        _book.Place("earn60", null, 100);
        _economy.EarnExact(BetCodes.Source, 5000);
        _economy.Earn("developer", 5000);
        Run(1);
        Assert.Empty(_finished);
        _economy.Earn("click", 100);
        Run(1);
        Assert.Equal(BetOutcome.Won, Assert.Single(_finished).Outcome);

        for (var minute = 0; minute < 60 * 12; minute++)
        {
            _economy.Earn("click", 10);
            _clock.Advance(TimeSpan.FromSeconds(5));
            _book.Tick();
        }

        // 7200 монеток в час, средний доход ещё догоняет: цель круглая и больше прежней.
        var title = _book.Offers.Single(offer => offer.Id == "earn60").Title;
        var goal = int.Parse(title.Split(' ')[1]);
        Assert.InRange(goal, 1000, 11_000);
        Assert.Equal(0, goal % 100);
    }

    [Fact]
    public void Sleep_and_restart_pause_the_bet()
    {
        _book.Place("noSpend60", null, 100);
        Run(100);
        _clock.Advance(TimeSpan.FromHours(8));
        _book.Tick();
        Assert.InRange(_book.Active!.Elapsed, 100, 105);
        _book.Flush();

        _clock.Advance(TimeSpan.FromDays(1));
        var restarted = Book();
        restarted.Tick();
        Assert.Equal(_book.Active.Elapsed, restarted.Active!.Elapsed);
        Assert.Equal(900, _economy.Balance);
        restarted.Return();
        Assert.Equal(BetOutcome.Returned, Assert.Single(_finished).Outcome);
        Assert.Equal(1000, _economy.Balance);
        Assert.Null(Book().Active);
    }

    [Fact]
    public void Broken_records_are_skipped()
    {
        var good = new BetTemplate("a", BetKind.Clicks, BetTier.Easy, 1.5m, "dice", 10, 5);
        Assert.Null(BetCatalog.Check(good));
        Assert.All(
            new[]
            {
                good with { Multiplier = 3.1m }, good with { Multiplier = 1.2m }, good with { Goal = 0 }, good with { Minutes = 0 },
                good with { Id = "" }, good with { Kind = BetKind.NoSpend }, good with { Kind = BetKind.Hardships }, good with { Boost = 0 },
            },
            bet => Assert.NotNull(BetCatalog.Check(bet)));
    }
}

/// <summary>Путь игрока в окне пари. Открывает настоящее окно, поэтому не идёт одновременно с живыми тестами.</summary>
[Collection(nameof(EmergencyStopTests))]
public sealed class BetScreenTests
{
    [Fact]
    public void Bet_is_placed_and_surrendered_only_after_the_second_click() => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var bus = new EventBus(log);
        var store = new MemoryStore();
        var economy = new CoinEconomy(store, bus, TimeProvider.System);
        economy.Earn("click", 1000);
        var book = new BetBook(BetCatalog.Load(data, log), economy, bus, store, texts, TimeProvider.System, log);
        bus.Subscribe<BetPlaceRequested>(request => book.Place(request.Id, request.Subject, request.Stake));
        bus.Subscribe<BetSurrenderRequested>(_ => book.Surrender());
        using var screen = new BetsScreen(bus, economy, texts, () => true, Dispatcher.CurrentDispatcher);
        book.Publish();
        screen.Open();
        var window = screen.Window!;
        Assert.Equal(10, window.Stake);
        window.SetStake(50);

        Click(window.Rows.Single(row => row.Offer.Id == "noSpend60").Place);
        Wait(() => window.ShowsActive);
        Assert.Equal(950, economy.Balance);

        Click(window.Surrender);
        Thread.Sleep(100);
        Pump();
        Assert.True(window.ShowsActive);
        Click(window.Surrender);
        Wait(() => !window.ShowsActive);
        Assert.Equal(950, economy.Balance);
        Assert.Null(book.Active);
        Assert.Empty(log.Errors);
    });

    private static void Click(PixelButton button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    /// <summary>Просьбы окна уходят из фонового потока.</summary>
    private static void Wait(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++)
        {
            Thread.Sleep(20);
            Pump();
        }

        Assert.True(condition());
    }
}

/// <summary>Пари и карточки в настоящем ядре: запись на диск, сбой, аварийная остановка.</summary>
public sealed class BetHostTests : IDisposable
{
    private const string BalanceKey = "economy/balance";
    private const string BetKey = "modules/bets/active";

    private readonly TempDirectory _temp = new();
    private readonly RecordingLog _log = new();

    public void Dispose() => _temp.Dispose();

    private AppPaths Paths(string user) => new(_temp.Combine("install"), _temp.Combine(user));

    private GameHost Start(string user = "user")
    {
        var paths = Paths(user);
        if (!Directory.Exists(paths.ModulesDir))
        {
            foreach (var module in new[] { "Bets", "Cards", "Stats" })
            {
                RepositoryRoot.DeployModule("ADHDWindows.Modules." + module, paths.ModulesDir);
            }

            foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot.Find(), "data"), "*.json", SearchOption.AllDirectories))
            {
                var target = Path.Combine(paths.DataDir, Path.GetRelativePath(Path.Combine(RepositoryRoot.Find(), "data"), file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }

        var host = new GameHost(paths, new AppOptions(DeveloperMode: false), _log);
        host.Start();
        Assert.Equal(3, host.RunningModules.Count);
        return host;
    }

    private Dictionary<string, string> Disk()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(Paths("user").SavePath));
        return file.RootElement.GetProperty("values").EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetRawText());
    }

    private static StatsSnapshot Stats(GameHost host)
    {
        StatsSnapshot? snapshot = null;
        using (host.Events.Subscribe<StatsChanged>(change => snapshot = change.Snapshot))
        {
            host.Events.Publish(new StatsRequested());
        }

        return snapshot!;
    }

    [Fact]
    public void Crash_never_splits_the_stake_from_the_bet()
    {
        var crashed = _temp.Combine("crashed");
        using (var host = Start())
        {
            host.Economy.Earn("click", 1000);
            host.Save();
            var before = Disk();
            Dictionary<string, string>? during = null;
            using (host.Events.Subscribe<CoinsSpent>(_ =>
            {
                Task.Run(host.Save).Wait();
                during = Disk();
            }))
            {
                host.Events.Publish(new BetPlaceRequested("noSpend60", null, 100));
            }

            // В момент списания на диске прежнее состояние, после — сразу и ставка, и пари.
            Assert.Equal(before, during);
            Assert.Equal("900", Disk()[BalanceKey]);
            Assert.Contains("noSpend60", Disk()[BetKey]);
            Directory.CreateDirectory(crashed);
            File.Copy(Paths("user").SavePath, Path.Combine(crashed, Path.GetFileName(Paths("user").SavePath)));
        }

        using var restarted = Start("crashed");
        BetsChanged? state = null;
        restarted.Events.Subscribe<BetsChanged>(change => state = change);
        restarted.Events.Publish(new BetsRequested());
        Assert.Equal(("noSpend60", 100L), (state!.Active!.Id, state.Active.Stake));
        Assert.Equal(900, restarted.Economy.Balance);

        restarted.Events.Publish(new EmergencyStopping());
        Assert.Equal(1000, restarted.Economy.Balance);

        // Возврат — не доход. Прежний заработок статистика записать до «сбоя» не успела.
        Assert.Equal((0L, 0L), (Stats(restarted).TotalSpent, Stats(restarted).TotalEarned));
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public void Surrender_is_final_and_counted()
    {
        using var host = Start();
        host.Economy.Earn("click", 1000);
        var finished = new List<BetFinished>();
        host.Events.Subscribe<BetFinished>(finished.Add);
        host.Events.Publish(new BetPlaceRequested("noSpend60", null, 100));
        host.Events.Publish(new BetSurrenderRequested());
        host.Events.Publish(new BetSurrenderRequested());

        Assert.Equal(BetOutcome.Lost, Assert.Single(finished).Outcome);
        Assert.Equal(900, host.Economy.Balance);
        Assert.Equal(1, Stats(host).Counters[BetCodes.LostCounter]);
        Assert.DoesNotContain(BetKey, Disk().Keys);
        Assert.Empty(_log.Errors);
    }
}
