using ADHDWindows.Core.Data;
using ADHDWindows.Core.Display;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Hud;
using ADHDWindows.Core.Storage;
using ADHDWindows.Modules.Hardships;
using ADHDWindows.Modules.Hardships.Physics;
using ADHDWindows.Modules.Hardships.Screen;
using ADHDWindows.Platform;

namespace ADHDWindows.Tests;

/// <summary>Комбо в планировщике на ручных часах (идея 019).</summary>
public sealed class ComboTests : IDisposable
{
    private static readonly HardshipInfo Wind = new("wind", HardshipLevel.Easy, HardshipResources.CursorMotion);
    private static readonly HardshipInfo Snail = new("snail", HardshipLevel.Easy, HardshipResources.CursorMotion);
    private static readonly HardshipInfo Snow = new("snow", HardshipLevel.Easy, HardshipResources.Screen);
    private static readonly HardshipInfo Blink = new("blink", HardshipLevel.Easy, HardshipResources.CursorLook);
    private static readonly HardshipInfo Ice = new("ice", HardshipLevel.Medium, HardshipResources.CursorMotion);
    private static readonly HardshipInfo Darkness = new("darkness", HardshipLevel.Hard, HardshipResources.Screen);

    private readonly TempDirectory _temp = new();
    private readonly RecordingLog _log = new();
    private readonly ManualClock _clock = new();
    private readonly EventBus _bus;
    private readonly JsonFileStore _store;
    private readonly CoinEconomy _economy;
    private readonly TextCatalog _texts;
    private readonly HashSet<string> _running = [];
    private readonly HashSet<string> _failing = [];
    private readonly List<HardshipEnded> _ended = [];
    private readonly List<HardshipWarned> _warned = [];
    private readonly List<HudStatusChanged> _hud = [];
    private HardshipStatus? _status;

    public ComboTests()
    {
        _bus = new EventBus(_log);
        _store = new JsonFileStore(_temp.Combine("save.json"), _log);
        _store.Load();
        _economy = new CoinEconomy(_store, _bus, _clock);
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), _log);
        data.Load();
        _texts = new TextCatalog(data, "ru", _log);
        _texts.Use("ru");
        _bus.Subscribe<HardshipStatus>(value => _status = value);
        _bus.Subscribe<HardshipEnded>(_ended.Add);
        _bus.Subscribe<HardshipWarned>(_warned.Add);
        _bus.Subscribe<HudStatusChanged>(_hud.Add);
        _bus.Subscribe<HardshipStartRequested>(request =>
        {
            if (_failing.Contains(request.Id))
            {
                _bus.Publish(new HardshipFailed(request.Id, "test"));
            }
            else
            {
                _running.Add(request.Id);
            }
        });
        _bus.Subscribe<HardshipStopRequested>(request => _running.Remove(request.Id));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Combo_takes_only_easy_hardships_without_a_shared_resource()
    {
        using var scheduler = Create(AlwaysCombo, Wind, Snail, Snow, Blink, Ice, Darkness);
        var seen = new HashSet<string>();
        for (var i = 0; i < 150; i++)
        {
            GoToNext(scheduler);
            var combo = scheduler.Warned!;
            Assert.True(combo.IsCombo);
            Assert.All(combo.Parts, part => Assert.Equal(HardshipLevel.Easy, part.Level));
            Assert.Equal(HardshipResources.None, combo.Parts[0].Resources & combo.Parts[1].Resources);
            seen.Add(combo.Id);
            scheduler.Cancel();
        }

        Assert.Equal(["combo:blink+snail", "combo:blink+snow", "combo:blink+wind", "combo:snail+snow", "combo:snow+wind"], seen.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Combo_comes_about_every_tenth_time_and_never_in_soft_mode()
    {
        using var scheduler = Create(HardshipRules.Default, Wind, Snow, Blink, Ice);
        Assert.InRange(Combos(1500), 110, 190);
        scheduler.SetMode(HardshipMode.Soft);
        Assert.Equal(0, Combos(200));

        int Combos(int rounds)
        {
            var count = 0;
            for (var i = 0; i < rounds; i++)
            {
                GoToNext(scheduler);
                count += scheduler.Warned!.IsCombo ? 1 : 0;
                scheduler.Cancel();
            }

            return count;
        }
    }

    [Fact]
    public void Combo_runs_both_parts_pays_one_big_bonus_and_removes_both()
    {
        using var scheduler = Create(AlwaysCombo, Wind, Snow);
        GoToNext(scheduler);
        Assert.Equal(200, Assert.Single(_warned).SkipPrice);
        Assert.Equal("Комбо: Снегопад + Ветер", _texts.HardshipTitle(_warned[0].Hardship));
        Step(scheduler, 10);

        Assert.Equal(["snow", "wind"], _running.Order());
        Assert.Contains(_hud, status => status.Text == "Комбо 3:00");
        Step(scheduler, 180);

        Assert.Empty(_running);
        Assert.Equal(60, Assert.Single(_ended).Bonus);
        Assert.Equal(60, _economy.Balance);
    }

    [Fact]
    public void Skipping_a_combo_costs_its_own_price_and_removes_both_parts()
    {
        using var scheduler = Create(AlwaysCombo, Wind, Snow);
        _economy.Earn("developer", 250);
        GoToNext(scheduler);
        Step(scheduler, 10);
        Assert.Equal(200, _status!.SkipPrice);

        Assert.True(scheduler.Skip());

        Assert.Empty(_running);
        Assert.Equal(50, _economy.Balance);
        Assert.Equal(0, Assert.Single(_ended).Bonus);
    }

    [Fact]
    public void Failed_part_stops_the_whole_combo()
    {
        _failing.Add("wind");
        using var scheduler = Create(AlwaysCombo, Wind, Snow);
        GoToNext(scheduler);
        Step(scheduler, 10);

        Assert.Null(scheduler.Active);
        Assert.Empty(_running);
        Assert.Equal(HardshipEndReason.Failed, Assert.Single(_ended).Reason);
    }

    [Fact]
    public void Combo_is_switched_off_by_itself_by_its_part_and_by_safety()
    {
        using var scheduler = Create(AlwaysCombo, Wind, Snow);
        Assert.Contains(_status!.Hardships, entry => entry is { Enabled: true, Hardship.Id: HardshipInfo.ComboId });

        Assert.True(scheduler.Test(HardshipInfo.ComboId, null));
        scheduler.SetEnabled(HardshipInfo.ComboId, false);
        Assert.Empty(_running);
        GoToNext(scheduler);
        Assert.False(scheduler.Warned!.IsCombo);
        scheduler.Cancel();
        scheduler.SetEnabled(HardshipInfo.ComboId, true);

        Assert.True(scheduler.Test("combo:snow+wind", null));
        scheduler.SetEnabled("wind", false);
        Assert.Empty(_running);
        scheduler.SetEnabled("wind", true);

        Assert.True(scheduler.Test("combo:snow+wind", null));
        scheduler.Tick("fullscreen");
        Assert.Empty(_running);
        Assert.Equal(HardshipEndReason.Interrupted, _ended[^1].Reason);
        Assert.False(scheduler.Test("combo:ice+wind", null), "такой пары нет");
    }

    private static HardshipRules AlwaysCombo { get; } = HardshipRules.Default with
    {
        Combo = ComboRules.Default with { Chance = new Dictionary<HardshipMode, double> { [HardshipMode.Normal] = 1 } },
    };

    private HardshipScheduler Create(HardshipRules rules, params HardshipInfo[] hardships)
    {
        var scheduler = new HardshipScheduler(rules, _economy, _bus, new ScopedStore(_store, "saves"), new ScopedStore(_store, "settings"), _texts, _clock, new Random(1), _log);
        _bus.Subscribe<HardshipFailed>(scheduler.OnFailed);
        foreach (var hardship in hardships)
        {
            scheduler.Offer(hardship);
        }

        return scheduler;
    }

    private void GoToNext(HardshipScheduler scheduler)
    {
        _clock.Advance(scheduler.Next - _clock.GetUtcNow());
        scheduler.Tick(null);
    }

    private void Step(HardshipScheduler scheduler, int seconds)
    {
        _clock.Advance(TimeSpan.FromSeconds(seconds));
        scheduler.Tick(null);
    }
}

/// <summary>Логика лавы и змейки без системы.</summary>
public sealed class LavaSnakePartsTests
{
    private static readonly ScreenRect Main = new(0, 0, 1920, 1080);
    private static readonly ScreenRect Right = new(1920, 100, 1600, 900);

    [Fact]
    public void Lava_rises_slowly_to_a_third_and_stops()
    {
        var lava = new LavaPool([Main, Right], new Random(1));
        Assert.Equal(Main.Bottom, lava.Surface(Main));
        lava.Step(20);
        Assert.InRange(Main.Bottom - lava.Surface(Main), 60, 130);
        lava.Step(1000);
        Assert.Equal(720, lava.Surface(Main));
        Assert.Equal(700, lava.Surface(Right));
    }

    [Fact]
    public void Cursor_never_gets_into_lava_but_moves_freely_above_it()
    {
        var lava = new LavaPool([Main, Right], new Random(1));
        lava.Step(1000);

        // Вниз и за край экрана: курсор упирается в поверхность и скользит вдоль неё.
        Assert.Equal(new ScreenPoint(640, 719), lava.Confine(new(600, 500), new(640, 900)));
        Assert.Equal(new ScreenPoint(640, 719), lava.Confine(new(600, 700), new(640, 5000)));
        Assert.Equal(new ScreenPoint(0, 719), lava.Confine(new(10, 719), new(-50, 1200)));

        // Выше лавы движение не меняется, в том числе на соседний монитор и за край.
        Assert.Null(lava.Confine(new(600, 500), new(640, 719)));
        Assert.Null(lava.Confine(new(1900, 500), new(1950, 500)));
        Assert.Null(lava.Confine(new(5, 5), new(-20, -20)));
        Assert.Equal(new ScreenPoint(1950, 699), lava.Confine(new(1900, 600), new(1950, 800)));
    }

    [Fact]
    public void Lava_does_not_cut_off_a_monitor_below()
    {
        var below = new ScreenRect(0, 1080, 1920, 1080);
        var lava = new LavaPool([Main, below], new Random(1));
        lava.Step(1000);
        Assert.Equal([below], lava.Screens);
        Assert.Null(lava.Confine(new(600, 1070), new(600, 1090)));
        Assert.Equal(new ScreenPoint(600, 1799), lava.Confine(new(600, 1700), new(600, 2000)));
    }

    [Fact]
    public void Drawn_lava_covers_everything_the_cursor_cannot_reach()
    {
        var lava = new LavaPool([Main], new Random(1));
        for (var i = 0; i < 30; i++)
        {
            List<ScreenRect> body = [];
            List<ScreenRect> crust = [];
            List<ScreenRect> bubbles = [];
            lava.Draw(body, crust, bubbles);
            var surface = lava.Surface(Main);
            if (surface < Main.Bottom)
            {
                Assert.Equal(new ScreenRect(0, surface, 1920, 1080 - surface), Assert.Single(body));
                Assert.Equal(1920, crust.Sum(rect => rect.Width));
                Assert.All(crust, rect => Assert.Equal(surface, rect.Bottom));
                Assert.All(bubbles, bubble => Assert.True(body[0].Contains(bubble), $"{bubble}"));
            }

            lava.Step(4);
        }
    }

    [Fact]
    public void Tail_grows_with_time_and_halves_after_a_hit()
    {
        var tail = new SnakeTail(1);
        Walk(tail, new(0, 0), new(1400, 0), 60);
        Assert.InRange(tail.Length, SnakeTail.StartLength + 59, SnakeTail.StartLength + 61);
        Assert.Equal((int)tail.Length, tail.Points.Count);

        // Петля: вверх, назад и вниз сквозь собственный хвост.
        Walk(tail, new(1400, 0), new(1400, -200), 1);
        Walk(tail, new(1400, -200), new(1100, -200), 1);
        Assert.Equal(0, tail.Hits);
        var before = tail.Length;
        Walk(tail, new(1100, -200), new(1100, 200), 1);
        Assert.Equal(1, tail.Hits);
        Assert.InRange(tail.Length, (before / 2) - 1, (before / 2) + 2);

        tail.Step(100_000, new(1100, 200));
        Assert.Equal(SnakeTail.MaxLength, tail.Length);
    }

    [Fact]
    public void Fast_jerk_through_the_tail_is_a_hit_at_any_offset()
    {
        for (var offset = 0; offset < SnakeTail.Spacing; offset++)
        {
            var tail = new SnakeTail(0);
            Assert.False(tail.Step(0, new(0, 0)));
            Assert.False(tail.Step(0, new(140, 0)));
            Assert.False(tail.Step(0, new(140, 42)));
            Assert.False(tail.Step(0, new(98 + offset, 42)));
            Assert.True(tail.Step(0, new(98 + offset, -300)), $"сдвиг {offset}");
        }
    }

    [Fact]
    public void Resting_and_trembling_cursor_never_hits_the_tail()
    {
        var tail = new SnakeTail(1);
        Walk(tail, new(0, 0), new(900, 0), 30);
        var random = new Random(3);
        for (var i = 0; i < 6000; i++)
        {
            tail.Step(1 / 60.0, new(900 + random.Next(-6, 7), random.Next(-6, 7)));
        }

        Assert.Equal(0, tail.Hits);
    }

    [Fact]
    public void Moving_back_along_the_tail_is_a_single_hit()
    {
        var tail = new SnakeTail(1);
        Walk(tail, new(0, 0), new(900, 0), 40);
        Walk(tail, new(900, 0), new(870, 0), 0.2);
        Assert.Equal(0, tail.Hits);
        Walk(tail, new(870, 0), new(600, 0), 5);
        Assert.Equal(1, tail.Hits);
    }

    private static void Walk(SnakeTail tail, ScreenPoint from, ScreenPoint to, double seconds)
    {
        const int steps = 100;
        for (var i = 1; i <= steps; i++)
        {
            tail.Step(seconds / steps, new(from.X + ((to.X - from.X) * i / steps), from.Y + ((to.Y - from.Y) * i / steps)));
        }
    }
}

/// <summary>Лава и змейка в настоящей системе, только на тестовом мониторе.</summary>
[Collection(nameof(EmergencyStopTests))]
public sealed class LavaSnakeLiveTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly RecordingLog _log = new();
    private readonly ScreenPoint _cursor = CursorControl.Position();
    private readonly ScreenRect _area = TestScreen.Find()?.Bounds ?? new ScreenRect(0, 0, 1280, 720);

    public void Dispose()
    {
        CursorControl.MoveTo(_cursor);
        _temp.Dispose();
    }

    [Fact]
    public void Lava_lifts_the_cursor_and_frees_it_at_the_end()
    {
        var bottom = new ScreenPoint(_area.Left + 300, _area.Bottom - 60);
        CursorControl.MoveTo(bottom);
        var hardship = new LavaHardship();
        using var harness = new HardshipHarness(_temp, _log, hardship);
        harness.Bus.Publish(new HardshipStartRequested("lava"));
        try
        {
            hardship.Advance(1000);
            var surface = hardship.Surface(_area)!.Value;
            UserHardshipPartsTests.WaitUntil(() => HardshipCatalogTests.OverlayWindowCount() > 0, "лава видна");
            UserHardshipPartsTests.WaitUntil(() => CursorControl.Position().Y == surface - 1, "курсор поднят");

            // Программа ставит курсор на панель задач: он снова наверху. Рывок мышью тоже не проходит.
            CursorControl.MoveTo(bottom);
            UserHardshipPartsTests.WaitUntil(() => CursorControl.Position().Y == surface - 1, "курсор возвращён");
            Assert.Equal(surface - 1, hardship.Confine(CursorControl.Position(), bottom)!.Value.Y);
        }
        finally
        {
            harness.Bus.Publish(new HardshipStopRequested("lava"));
        }

        Assert.Equal(0, HardshipCatalogTests.OverlayWindowCount());
        CursorControl.MoveTo(bottom);
        Thread.Sleep(100);
        Assert.Equal(bottom, CursorControl.Position());
        Assert.Empty(_log.Errors);
    }

    [Theory]
    [InlineData(5, 4)]
    [InlineData(0, 0)]
    public void Snake_takes_one_coin_per_hit_and_never_goes_below_zero(long balance, long expected)
    {
        var x = _area.Left + 300;
        var y = _area.Top + 300;
        CursorControl.MoveTo(new ScreenPoint(x, y));
        using var harness = new HardshipHarness(_temp, _log, new SnakeHardship());
        harness.Economy.Earn("developer", balance);
        harness.Bus.Publish(new HardshipStartRequested("snake"));
        try
        {
            Glide(new(x, y), new(x + 140, y));
            UserHardshipPartsTests.WaitUntil(() => HardshipCatalogTests.OverlayWindowCount() > 0, "хвост виден");
            Glide(new(x + 140, y), new(x + 140, y + 42));
            Glide(new(x + 140, y + 42), new(x + 98, y + 42));
            Glide(new(x + 98, y + 42), new(x + 98, y - 70));
            Thread.Sleep(200);
            Assert.Equal(expected, harness.Economy.Balance);
        }
        finally
        {
            harness.Bus.Publish(new HardshipStopRequested("snake"));
        }

        Assert.Equal(0, HardshipCatalogTests.OverlayWindowCount());
        Assert.Contains(_log.Infos, line => line.Contains("столкновений 1", StringComparison.Ordinal));
        Assert.Empty(_log.Errors);
    }

    private static void Glide(ScreenPoint from, ScreenPoint to)
    {
        for (var i = 1; i <= 10; i++)
        {
            CursorControl.MoveTo(new ScreenPoint(from.X + ((to.X - from.X) * i / 10), from.Y + ((to.Y - from.Y) * i / 10)));
            Thread.Sleep(20);
        }
    }
}
