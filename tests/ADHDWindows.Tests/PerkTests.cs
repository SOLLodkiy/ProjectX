using System.Text.Json;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Input;
using ADHDWindows.Core.Locks;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Clicks;
using ADHDWindows.Modules.Events;
using ADHDWindows.Modules.Events.Basic;
using ADHDWindows.Modules.Hardships;
using ADHDWindows.Modules.Locks;
using ADHDWindows.Modules.Passive;
using ADHDWindows.Modules.Quests;
using ADHDWindows.Platform;

namespace ADHDWindows.Tests;

/// <summary>Эффекты улучшений этапа 20: каждый проверяется отдельно от магазина, на ручных часах.</summary>
public sealed class PerkTests
{
    private static readonly HardshipInfo Wind = new("wind", HardshipLevel.Easy, HardshipResources.CursorMotion);

    private readonly RecordingLog _log = new();
    private readonly ManualClock _clock = new();
    private readonly MemoryStore _saves = new();
    private readonly EventBus _bus;
    private readonly CoinEconomy _economy;
    private readonly TextCatalog _texts;

    public PerkTests()
    {
        _bus = new EventBus(_log);
        _economy = new CoinEconomy(new MemoryStore(), _bus, _clock);
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), _log);
        data.Load();
        _texts = new TextCatalog(data, "ru", _log);
        _texts.Use("ru");
    }

    private static UpgradeLevel Owned(string effect, int level, string parameters) => new(
        new UpgradeDefinition(effect, "test", effect, "", "star", effect, JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(parameters)!, 1, 1, 10, new Dictionary<string, int>()),
        level);

    // ---- Клики ----

    [Fact]
    public void Combo_starts_after_enough_clicks_and_breaks_on_a_pause()
    {
        var perks = ClickPerks.From([Owned(ClickPerks.ComboEffect, 2, """{ "percent": 10, "after": 3 }""")]);
        var combo = new ClickCombo();
        Assert.Equal([1m, 1m, 1m, 1.2m, 1.2m], Enumerable.Range(0, 5).Select(index => combo.Factor(TimeSpan.FromSeconds(index * 0.5), perks)));
        Assert.Equal(1m, combo.Factor(TimeSpan.FromSeconds(10), perks));
        Assert.Equal(1m, new ClickCombo().Factor(TimeSpan.Zero, ClickPerks.None));
    }

    [Fact]
    public void Critical_chance_and_power_add_up_by_levels()
    {
        var perks = ClickPerks.From(
        [
            Owned(ClickPerks.CriticalEffect, 3, """{ "percent": 1, "multiplier": 10 }"""),
            Owned(ClickPerks.CriticalPowerEffect, 2, """{ "amount": 5 }"""),
        ]);
        Assert.Equal(0.03m, perks.CriticalChance);
        Assert.Equal(20m, perks.CriticalMultiplier);
        Assert.Equal(0, ClickPerks.None.CriticalChance);
    }

    [Fact]
    public void Scaled_base_multiplies_the_whole_click_including_flat_bonuses()
    {
        // Улучшения дают +4 к базе и ×1,5: обычный клик — 7,5, критический — ровно в 10 раз больше.
        using var bonus = _economy.AddModifier(new IncomeModifier(IncomeStep.Bonus, 4, "click"));
        using var multiplier = _economy.AddModifier(new IncomeModifier(IncomeStep.Upgrade, 1.5m, "click"));
        var scaled = ClicksModule.ScaledBase(_economy.Preview("click", 0), _economy.Preview("click", 1), 10);
        Assert.Equal(75m, _economy.Preview("click", scaled));
        Assert.Equal(1m, ClicksModule.ScaledBase(0, 0, 10));
    }

    [Fact]
    public void Wheel_counts_notches_but_not_a_spinning_wheel_or_programs()
    {
        var wheel = new WheelMeter();
        Assert.Equal(0, wheel.Turn(new MouseWheelTurned(9, false, TimeSpan.Zero), 10));
        Assert.Equal(1, wheel.Turn(new MouseWheelTurned(1, false, TimeSpan.Zero), 10));
        Assert.Equal(0, wheel.Turn(new MouseWheelTurned(1000, true, TimeSpan.FromSeconds(2)), 10));

        // За секунду — не больше 15 делений, сколько бы их ни прислало колесо.
        Assert.Equal(1, wheel.Turn(new MouseWheelTurned(1000, false, TimeSpan.FromSeconds(4)), 10));
        Assert.Equal(0, wheel.Turn(new MouseWheelTurned(1000, false, TimeSpan.FromSeconds(4.5)), 10));
        Assert.Equal(new MouseWheelTurned(1, false, TimeSpan.Zero), MouseHook.TranslateWheel(-120, 0, TimeSpan.Zero));
        Assert.True(MouseHook.TranslateWheel(30, 1, TimeSpan.Zero) is { Notches: 0.25, Injected: true });
    }

    // ---- Клавиатура и пассивный доход ----

    [Fact]
    public void Held_key_counts_once_and_nothing_is_blocked()
    {
        var keys = new KeyCounter();
        Assert.False(keys.OnKey(Key(0x41, true)));
        Assert.False(keys.OnKey(Key(0x41, true)));
        keys.OnKey(Key(0x41, false));
        keys.OnKey(Key(0x41, true));
        Assert.Equal(2, keys.Take());
        Assert.Equal(0, keys.Take());

        static KeyStroke Key(int code, bool down) => new(code, 0, down, false);
    }

    [Fact]
    public void Typing_pays_per_keys_with_a_session_bonus_and_a_speed_limit()
    {
        var income = new PassiveIncome(_economy, _saves);
        income.Tick(TimeSpan.FromSeconds(1), 1000);
        Assert.Equal(0, _economy.Balance);

        UpgradeLevel[] owned =
        [
            Owned(PassiveIncome.TypingEffect, 1, """{ "per": 25 }"""),
            Owned(PassiveIncome.SessionEffect, 2, """{ "percent": 50, "minutes": 10 }"""),
        ];
        income.Apply(owned);
        Assert.True(PassiveIncome.NeedsKeyboard(owned));

        // Макрос на 1000 клавиш в секунду засчитывается как 15.
        income.Tick(TimeSpan.FromSeconds(1), 1000);
        Assert.Equal(0, _economy.Balance);
        Type(income, 4, 5);
        Assert.Equal(1, _economy.Balance);

        // Через 10 минут без пауз каждая монетка становится двумя, после паузы — снова одной.
        Type(income, 600, 5);
        var before = _economy.Balance;
        Type(income, 10, 5);
        Assert.Equal(4, _economy.Balance - before);
        Type(income, 60, 0);
        before = _economy.Balance;
        Type(income, 10, 5);
        Assert.Equal(2, _economy.Balance - before);
    }

    [Fact]
    public void Generator_pays_every_minute_and_sleep_is_not_paid()
    {
        var income = new PassiveIncome(_economy, _saves);
        income.Apply([Owned(PassiveIncome.GeneratorEffect, 3, """{ "amount": 1 }""")]);
        Type(income, 59, 0);
        Assert.Equal(0, _economy.Balance);
        Type(income, 1, 0);
        Assert.Equal(3, _economy.Balance);
        income.Tick(TimeSpan.FromHours(8), 0);
        Assert.Equal(3, _economy.Balance);
    }

    [Fact]
    public void Interest_is_capped_and_its_hour_survives_a_restart()
    {
        UpgradeLevel[] owned = [Owned(PassiveIncome.InterestEffect, 2, """{ "percent": 0.5, "cap": 50 }""")];
        _economy.Earn("developer", 1000);
        var income = new PassiveIncome(_economy, _saves);
        income.Apply(owned);
        Type(income, 3540, 0);
        Assert.Equal(1000, _economy.Balance);

        income = new PassiveIncome(_economy, _saves);
        income.Apply(owned);
        Type(income, 60, 0);
        Assert.Equal(1010, _economy.Balance);

        _economy.Earn("developer", 1_000_000);
        var before = _economy.Balance;
        Type(income, 3600, 0);
        Assert.Equal(100, _economy.Balance - before);
    }

    private static void Type(PassiveIncome income, int seconds, int keysPerSecond)
    {
        for (var second = 0; second < seconds; second++)
        {
            income.Tick(TimeSpan.FromSeconds(1), keysPerSecond);
        }
    }

    // ---- Задания ----

    [Fact]
    public void Second_slot_gives_a_different_quest_and_both_are_paid_and_saved()
    {
        var board = Board();
        board.Tick();
        Assert.Single(board.Snapshot());

        board.OnUpgrades([Owned(QuestBoard.SlotsEffect, 1, """{ "tier": "easy" }""")]);
        board.Tick();
        var quests = board.Snapshot();
        Assert.Equal(2, quests.Count);
        Assert.NotEqual(quests[0].Template, quests[1].Template);

        for (var click = 0; click < 10; click++)
        {
            board.OnClick(new ClickCounted(MouseButton.Left, TimeSpan.FromSeconds(click)));
        }

        Assert.All(board.Snapshot(), quest => Assert.True(quest.Completed));
        Assert.Equal(60, _economy.Balance);
        Assert.Equal(2, board.Chain);

        // После перезапуска оба задания на месте ещё до того, как магазин расскажет об улучшениях.
        Assert.Equal(quests.Select(quest => quest.Id), Board().Snapshot().Select(quest => quest.Id));
    }

    [Fact]
    public void Reroll_is_limited_per_day_and_keeps_the_chain()
    {
        var board = Board();
        board.Tick();
        var first = board.Snapshot().Single();
        Assert.Null(board.Rerolls);
        Assert.False(board.Reroll(first.Id));

        board.OnUpgrades([Owned(QuestBoard.RerollEffect, 1, """{ "count": 1 }""")]);
        Assert.Equal(1, board.Rerolls);
        Assert.False(board.Reroll("нет такого"));
        Assert.True(board.Reroll(first.Id));
        var second = board.Snapshot().Single();
        Assert.NotEqual(first.Template, second.Template);
        Assert.Equal(0, board.Rerolls);
        Assert.False(board.Reroll(second.Id));

        _clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, board.Rerolls);
    }

    [Fact]
    public void Faster_quests_change_sooner_but_never_twice_as_fast()
    {
        var board = Board();
        board.OnUpgrades([Owned(QuestBoard.SpeedEffect, 5, """{ "percent": 6 }""")]);
        board.Tick();
        Assert.Equal(TimeSpan.FromMinutes(10.5), board.Snapshot().Single().Refresh - _clock.GetUtcNow());

        board.OnUpgrades([Owned(QuestBoard.SpeedEffect, 10, """{ "percent": 60 }""")]);
        board.RefreshAll();
        board.Tick();
        Assert.Equal(TimeSpan.FromMinutes(7.5), board.Snapshot().Single().Refresh - _clock.GetUtcNow());
    }

    private QuestBoard Board() => new(
        [.. new[] { "a", "b", "c" }.Select((id, index) => new QuestTemplate(id, QuestTier.Easy, QuestTypes.Clicks, 5 + index, 30, 30, $"Клики {id}", "cursor"))],
        QuestOptions.Default, _economy, _bus, _saves, _texts, _clock, new Random(7), _log);

    // ---- Усложнения ----

    [Fact]
    public void Warning_comes_earlier_and_the_hardship_is_shorter()
    {
        var warned = new List<HardshipWarned>();
        var started = new List<HardshipStarted>();
        _bus.Subscribe<HardshipWarned>(warned.Add);
        _bus.Subscribe<HardshipStarted>(started.Add);
        using var scheduler = Hardships(
            Owned(HardshipScheduler.WarningEffect, 2, """{ "seconds": 10 }"""),
            Owned(HardshipScheduler.DurationEffect, 9, """{ "percent": 10 }"""));
        GoTo(scheduler);
        Assert.Equal(TimeSpan.FromSeconds(HardshipRules.Default.WarningSeconds + 20), Assert.Single(warned).Delay);

        _clock.Advance(warned[0].Delay);
        scheduler.Tick(null);
        var rules = HardshipRules.Default.For(HardshipLevel.Easy);

        // 90% скидки упираются в предел 50%.
        Assert.InRange((Assert.Single(started).Ends - _clock.GetUtcNow()).TotalSeconds, rules.Min / 2, rules.Max / 2);
    }

    [Fact]
    public void Shield_cancels_one_hardship_and_recharges()
    {
        var warned = new List<HardshipWarned>();
        var shielded = new List<HardshipShielded>();
        _bus.Subscribe<HardshipWarned>(warned.Add);
        _bus.Subscribe<HardshipShielded>(shielded.Add);
        var shield = Owned(HardshipScheduler.ShieldEffect, 2, """{ "hours": 24 }""");
        using (var scheduler = Hardships(shield))
        {
            GoTo(scheduler);
            Assert.Equal(_clock.GetUtcNow() + TimeSpan.FromHours(12), Assert.Single(shielded).Ready);
            Assert.Empty(warned);
            Assert.True(scheduler.Next > _clock.GetUtcNow());
        }

        // Перезапуск не заряжает щит.
        using (var scheduler = Hardships(shield))
        {
            GoTo(scheduler);
            Assert.Single(warned);
            scheduler.Cancel();
            _clock.Advance(TimeSpan.FromHours(12));
            scheduler.Tick(null);
            Assert.Equal(2, shielded.Count);
        }
    }

    [Fact]
    public void Skipping_costs_coins_by_level_and_gives_no_bonus()
    {
        var started = new List<HardshipStarted>();
        var ended = new List<HardshipEnded>();
        var skipped = new List<HardshipSkipped>();
        var denied = new List<HardshipSkipDenied>();
        HardshipStatus? status = null;
        _bus.Subscribe<HardshipStarted>(started.Add);
        _bus.Subscribe<HardshipEnded>(ended.Add);
        _bus.Subscribe<HardshipSkipped>(skipped.Add);
        _bus.Subscribe<HardshipSkipDenied>(denied.Add);
        _bus.Subscribe<HardshipStatus>(value => status = value);
        using var scheduler = Hardships();
        Assert.False(scheduler.Skip(), "пропускать нечего");
        Assert.Empty(denied);

        // Предупреждение: монеток не хватает, усложнение начинается как обычно.
        var price = HardshipRules.Default.For(HardshipLevel.Easy).Skip;
        GoTo(scheduler);
        Assert.Equal(price, status!.SkipPrice);
        Assert.False(scheduler.Skip());
        Assert.Equal(price, Assert.Single(denied).Price);
        _clock.Advance(TimeSpan.FromSeconds(HardshipRules.Default.WarningSeconds));
        scheduler.Tick(null);
        Assert.Single(started);

        // Работающее усложнение снимается за монетки, бонуса нет.
        _economy.Earn("developer", price * 2);
        Assert.True(scheduler.Skip());
        Assert.Null(scheduler.Active);
        Assert.Equal(price, _economy.Balance);
        Assert.Equal(0, Assert.Single(ended).Bonus);
        Assert.Null(status.SkipPrice);

        // Объявленное усложнение пропускается, не начавшись.
        GoTo(scheduler);
        Assert.True(scheduler.Skip());
        Assert.Equal(0, _economy.Balance);
        _clock.Advance(TimeSpan.FromMinutes(1));
        scheduler.Tick(null);
        Assert.Single(started);
        Assert.Equal(2, skipped.Count);

        // Чем сложнее усложнение, тем дороже пропуск.
        var prices = Enum.GetValues<HardshipLevel>().Select(level => HardshipRules.Default.For(level).Skip).ToList();
        Assert.Equal(prices.Order(), prices);
        Assert.Equal(3, prices.Distinct().Count());
    }

    private HardshipScheduler Hardships(params UpgradeLevel[] owned)
    {
        var scheduler = new HardshipScheduler(HardshipRules.Default, _economy, _bus, _saves, new MemoryStore(), _texts, _clock, new Random(1), _log);
        scheduler.Offer(Wind);
        scheduler.SetUpgrades(owned);
        return scheduler;
    }

    private void GoTo(HardshipScheduler scheduler)
    {
        _clock.Advance(scheduler.Next - _clock.GetUtcNow());
        scheduler.Tick(null);
    }

    // ---- Экономия ----

    [Fact]
    public void Discounts_add_up_by_kind_and_stop_at_ninety_percent()
    {
        var sales = new SaleBook(_saves, _clock);
        sales.SetUpgrades(
        [
            Owned(SaleBook.DiscountEffect, 2, """{ "percent": 3 }"""),
            Owned(SaleBook.DiscountEffect, 1, """{ "percent": 5, "kind": "site" }"""),
        ]);
        Assert.Equal(890, sales.Apply(Offer(LockKind.Site)).Price);
        Assert.Equal(940, sales.Apply(Offer(LockKind.Game)).Price);

        sales.SetUpgrades([Owned(SaleBook.DiscountEffect, 10, """{ "percent": 20 }""")]);
        Assert.Equal(100, sales.Apply(Offer(LockKind.Game)).Price);
    }

    [Fact]
    public void Coupon_works_once_a_day_and_prices_are_announced()
    {
        _economy.Earn("developer", 10_000);
        var sales = new SaleBook(_saves, _clock);
        var changed = 0;
        sales.Changed += () => changed++;
        sales.SetUpgrades([Owned(SaleBook.CouponEffect, 2, """{ "percent": 10 }""")]);
        Assert.Equal(1, changed);
        Assert.Equal(800, sales.TryBuy(Offer(LockKind.Site), _economy)!.Price);
        Assert.Equal(9200, _economy.Balance);
        Assert.Equal(2, changed);
        Assert.Equal(1000, sales.Apply(Offer(LockKind.Site)).Price);

        // Перезапуск купон не возвращает, а новый день — да.
        sales = new SaleBook(_saves, _clock);
        sales.SetUpgrades([Owned(SaleBook.CouponEffect, 2, """{ "percent": 10 }""")]);
        Assert.Equal(1000, sales.Apply(Offer(LockKind.Site)).Price);
        _clock.Advance(TimeSpan.FromDays(1));
        Assert.True(sales.Tick());
        Assert.Equal(800, sales.Apply(Offer(LockKind.Site)).Price);
    }

    [Fact]
    public void Lucky_purchase_is_free_but_needs_enough_coins()
    {
        var sales = new SaleBook(_saves, _clock);
        var lucky = new List<LockOffer>();
        sales.Lucky += lucky.Add;
        sales.SetUpgrades([Owned(SaleBook.LuckyEffect, 10, """{ "percent": 10 }""")]);
        Assert.Null(sales.TryBuy(Offer(LockKind.Site), _economy));
        Assert.Empty(lucky);

        _economy.Earn("developer", 1000);
        Assert.Equal(0, sales.TryBuy(Offer(LockKind.Site), _economy)!.Price);
        Assert.Equal(1000, _economy.Balance);
        Assert.Equal(1000, Assert.Single(lucky).Price);
    }

    private static LockOffer Offer(LockKind kind) => new("test:offer", "Покупка", 1000, kind);

    // ---- События ----

    [Fact]
    public void Events_come_sooner_and_the_chosen_one_comes_more_often()
    {
        var rules = EventRules.Default with
        {
            IntervalMinutes = 20,
            SpreadMinutes = 0,
            HardshipGapSeconds = 0,
            Events = new Dictionary<string, EventRule> { ["a"] = new(1, 10, 0), ["b"] = new(1, 10, 0), ["c"] = new(1, 10, 0) },
        };
        Assert.Equal((200, 20), Run());
        var (picked, minutes) = Run(
            Owned(EventScheduler.SpeedEffect, 5, """{ "percent": 6 }"""),
            Owned(EventScheduler.WeightEffect, 4, """{ "event": "a", "percent": 100 }"""));
        Assert.Equal(14, minutes);
        Assert.True(picked > 240, picked.ToString(System.Globalization.CultureInfo.InvariantCulture));

        // Сколько раз из 600 выпало событие a и сколько минут между событиями.
        (int Picked, double Minutes) Run(params UpgradeLevel[] owned)
        {
            var bus = new EventBus(_log);
            var count = 0;
            bus.Subscribe<RandomEventStarted>(started => count += started.Event.Id == "a" ? 1 : 0);
            using var scheduler = new EventScheduler(rules, bus, new MemoryStore(), new MemoryStore(), _texts, _clock, new Random(5), _log);
            foreach (var id in new[] { "a", "b", "c" })
            {
                scheduler.Offer(new RandomEventInfo(id, HardshipResources.None));
            }

            scheduler.SetUpgrades(owned);
            var interval = TimeSpan.Zero;
            for (var index = 0; index < 600; index++)
            {
                _clock.Advance(scheduler.Next - _clock.GetUtcNow());
                scheduler.Tick(null);
                interval = scheduler.Next - _clock.GetUtcNow();
                scheduler.OnFinished(new RandomEventFinished(scheduler.Active!.Id, true, 0));
            }

            return (owned.Length == 0 ? (int)Math.Round(count / 20.0) * 20 : count, interval.TotalMinutes);
        }
    }

    [Fact]
    public void Chest_luck_raises_the_share_of_rare_chests()
    {
        Assert.InRange(Rare(), 150, 250);
        Assert.InRange(Rare(Owned(ChestOpener.LuckEffect, 4, """{ "percent": 25 }""")), 280, 390);

        int Rare(params UpgradeLevel[] owned)
        {
            var opener = new ChestOpener(_economy, _bus, _texts, _log, new Random(11));
            opener.SetUpgrades(owned);
            return Enumerable.Range(0, 1000).Count(_ => opener.RandomTier() != ChestTiers.Common);
        }
    }
}
