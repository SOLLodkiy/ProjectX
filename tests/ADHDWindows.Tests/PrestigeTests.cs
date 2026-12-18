using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.App.Shop;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hosting;
using ADHDWindows.Core.Prestige;
using ADHDWindows.Core.Progress;
using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Prestige;
using ADHDWindows.Modules.Upgrades;

namespace ADHDWindows.Tests;

public sealed class PrestigeRulesTests
{
    private static readonly PrestigeRules Rules = new();

    [Fact]
    public void Threshold_grows_with_every_prestige()
    {
        Assert.Equal([150_000L, 300_000, 600_000], Enumerable.Range(0, 3).Select(Rules.ThresholdAt));
        Assert.Equal(long.MaxValue, Rules.ThresholdAt(5000));
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 149_999, 0)]
    [InlineData(0, 150_000, 5)]
    [InlineData(0, 600_000, 10)]
    [InlineData(1, 299_999, 0)]
    [InlineData(1, 300_000, 7)]
    public void Stars_start_at_the_threshold_and_grow_above_it(int count, long earned, long stars) =>
        Assert.Equal(stars, Rules.StarsFor(count, earned));

    [Fact]
    public void Repository_numbers_load_cleanly()
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();

        Assert.Equal(Rules, PrestigeRules.Load(data, log));
        Assert.Empty(log.Errors);
        Assert.Empty(log.Warnings);
    }
}

public sealed class StarShopTests
{
    private readonly RecordingLog _log = new();
    private readonly EventBus _bus;
    private readonly MemoryStore _saves = new();
    private readonly CoinEconomy _economy;
    private readonly UpgradeShop _shop;

    public StarShopTests()
    {
        _bus = new EventBus(_log);
        _economy = new CoinEconomy(_saves, _bus, TimeProvider.System);
        _shop = Create();
    }

    private UpgradeShop Create() => new(UpgradeCatalogTests.LoadRepository(_log), _economy, _bus, _saves, TimeProvider.System, _log);

    [Fact]
    public void Star_upgrades_cost_stars_and_not_coins()
    {
        _economy.Earn("developer", 1000);
        Assert.Equal(UpgradeDenial.NotEnoughStars, _shop.Buy("stars.start"));

        _shop.SetStars(3);
        Assert.Null(_shop.Buy("stars.start"));
        Assert.Null(_shop.Buy("stars.start"));
        Assert.Equal(0, _shop.FreeStars);
        Assert.Equal(UpgradeDenial.NotEnoughStars, _shop.Buy("stars.start"));
        Assert.Equal(1000, _economy.Balance);
    }

    [Fact]
    public void New_cycle_drops_coin_upgrades_and_keeps_star_ones()
    {
        _saves.Set(UpgradeShop.LevelsKey, new Dictionary<string, int> { ["removed.from.data"] = 2 });
        var shop = Create();
        shop.SetStars(5);
        _economy.Earn("developer", 1000);
        shop.Buy("clicks.left.plus");
        shop.Buy("stars.start");
        IReadOnlyList<UpgradeLevel> owned = [];
        _bus.Subscribe<UpgradesChanged>(change => owned = change.Owned);

        shop.ResetCycle();

        Assert.Equal("stars.start", Assert.Single(owned).Upgrade.Id);
        Assert.Equal(4, shop.FreeStars);
        var saved = _saves.Get<Dictionary<string, int>>(UpgradeShop.LevelsKey)!;
        Assert.Equal(["removed.from.data", "stars.start"], saved.Keys.Order());
    }

    /// <summary>Требование к улучшению за монетки закрывало бы ветку звёзд после каждого престижа.</summary>
    [Fact]
    public void Star_branch_requires_only_itself()
    {
        var all = UpgradeCatalogTests.LoadRepository(_log).SelectMany(branch => branch.Upgrades).ToDictionary(upgrade => upgrade.Id);
        var stars = all.Values.Where(upgrade => upgrade.Currency == UpgradeCurrency.Stars).ToList();
        Assert.True(stars.Count >= 5);
        Assert.All(stars.SelectMany(upgrade => upgrade.Requires.Keys), id => Assert.Equal(UpgradeCurrency.Stars, all[id].Currency));
    }
}

/// <summary>Престиж в настоящем ядре: модули из папки modules, файл сохранения на диске.</summary>
public sealed class PrestigeHostTests : IDisposable
{
    private const string StateKey = "modules/prestige/state";
    private const string LevelsKey = "modules/upgrades/levels";

    private readonly TempDirectory _temp = new();
    private readonly RecordingLog _log = new();
    private readonly AppPaths _paths;

    public PrestigeHostTests()
    {
        _paths = new AppPaths(_temp.Combine("install"), _temp.Combine("user"));
        var data = Path.Combine(RepositoryRoot.Find(), "data");
        foreach (var file in Directory.EnumerateFiles(data, "*.json", SearchOption.AllDirectories))
        {
            var target = Path.Combine(_paths.DataDir, Path.GetRelativePath(data, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        foreach (var module in new[] { "Upgrades", "Prestige", "Progress", "Stats" })
        {
            RepositoryRoot.DeployModule("ADHDWindows.Modules." + module, _paths.ModulesDir);
        }
    }

    public void Dispose() => _temp.Dispose();

    private GameHost Start(string? user = null)
    {
        var host = new GameHost(user is null ? _paths : new AppPaths(_temp.Combine("install"), user), new AppOptions(DeveloperMode: false), _log);
        host.Start();
        Assert.Equal(4, host.RunningModules.Count);
        return host;
    }

    private static PrestigeStatus Status(GameHost host) => Ask<PrestigeChanged, PrestigeStatusRequested>(host, new()).Status;

    private static ProgressSnapshot Progress(GameHost host) => Ask<ProgressChanged, ProgressRequested>(host, new()).Snapshot;

    private static TAnswer Ask<TAnswer, TRequest>(GameHost host, TRequest request)
        where TAnswer : class
    {
        TAnswer? answer = null;
        using var subscription = host.Events.Subscribe<TAnswer>(value => answer = value);
        host.Events.Publish(request);
        return answer!;
    }

    private static Dictionary<string, int> Levels(GameHost host) => host.Saves.Get<Dictionary<string, int>>(LevelsKey) ?? [];

    private Dictionary<string, string> Disk()
    {
        using var file = JsonDocument.Parse(File.ReadAllText(_paths.SavePath));
        return file.RootElement.GetProperty("values").EnumerateObject().ToDictionary(item => item.Name, item => item.Value.GetRawText());
    }

    /// <summary>Игрок взял порог, купил улучшения и программу.</summary>
    private static void Play(GameHost host)
    {
        host.Saves.Set("modules/locks/unlocked", "site:youtube.com");
        host.Economy.Earn("click", 225_000);
        host.Events.Publish(new UpgradePurchaseRequested("clicks.left.plus"));
    }

    [Fact]
    public void Prestige_is_closed_before_the_threshold()
    {
        using var host = Start();
        host.Economy.Earn("click", 50_000);
        var before = host.Economy.Balance;

        host.Events.Publish(new PrestigeRequested());

        Assert.False(Status(host).IsAvailable);
        Assert.Equal((0, 0L), (Status(host).Count, Status(host).Stars));
        Assert.Equal(before, host.Economy.Balance);
    }

    [Fact]
    public void Prestige_waits_until_the_bet_is_over()
    {
        using var host = Start();
        Play(host);
        var view = new BetView("a", "a", "dice", 10, 3, 0, 0, 0, 60, BetWait.None);
        host.Events.Publish(new BetsChanged(new BetLimits(), [], view));
        Assert.True(Status(host) is { IsReached: true, IsAvailable: false });
        host.Events.Publish(new PrestigeRequested());
        Assert.Equal(0, Status(host).Count);

        host.Events.Publish(new BetsChanged(new BetLimits(), [], null));
        host.Events.Publish(new PrestigeRequested());
        Assert.Equal(1, Status(host).Count);
    }

    [Fact]
    public void Prestige_resets_coins_upgrades_and_level_and_survives_restarts()
    {
        using (var host = Start())
        {
            Play(host);
            var before = Progress(host);
            Assert.True(before.Level > 1);
            Assert.NotEmpty(Levels(host));
            var completed = new List<PrestigeCompleted>();
            var balanceAtReset = -1L;
            host.Events.Subscribe<PrestigeCompleted>(completed.Add);
            host.Events.Subscribe<CycleReset>(_ => balanceAtReset = host.Economy.Balance);

            host.Events.Publish(new PrestigeRequested());
            host.Events.Publish(new PrestigeRequested());

            var done = Assert.Single(completed);
            Assert.Equal((1, 6L, 30m), (done.Count, done.Stars, done.BonusPercent));
            Assert.Equal(0, balanceAtReset);
            Assert.Empty(Levels(host));
            Assert.Equal("\"site:youtube.com\"", Disk()["modules/locks/unlocked"]);

            var after = Progress(host);
            Assert.True(after.Level < before.Level);
            Assert.True(after.UnlockedCount >= before.UnlockedCount);
            Assert.Equal(before.Streak, after.Streak);
            Assert.Equal(300_000, Status(host).Threshold);
            Assert.Equal(130m, host.Economy.Preview("click", 100));

            host.Events.Publish(new UpgradePurchaseRequested("stars.start"));
            host.Events.Publish(new UpgradePurchaseRequested("clicks.left.plus"));
            Assert.Equal(1, Levels(host)["stars.start"]);
        }

        using var second = Start();
        Assert.Equal((1, 6L, 30m), (Status(second).Count, Status(second).Stars, Status(second).BonusPercent));
        Assert.Equal(1, Levels(second)["stars.start"]);
        var start = -1L;
        second.Events.Subscribe<CycleReset>(_ => start = second.Economy.Balance);
        second.Economy.Earn("click", 300_000);

        second.Events.Publish(new PrestigeRequested());

        // Улучшение за звёзды пережило и этот престиж и сработало: круг начался с заначки.
        Assert.Equal(2, Status(second).Count);
        Assert.True(Status(second).Stars >= 13);
        Assert.Equal(1000, start);
        Assert.Equal(1, Assert.Single(Levels(second)).Value);
        Assert.Empty(_log.Errors);
    }

    /// <summary>Сбой посередине сброса: автосохранение в этот момент ничего не пишет, на диске остаётся прежний круг целиком.</summary>
    [Fact]
    public void Crash_during_the_reset_keeps_the_old_cycle_whole()
    {
        var crashed = _temp.Combine("crashed");
        using (var host = Start())
        {
            Play(host);
            host.Save();
            var before = Disk();
            Dictionary<string, string>? during = null;
            host.Events.Subscribe<CycleReset>(_ =>
            {
                // Отдельный поток, как у автосохранения.
                Task.Run(host.Save).Wait();
                during = Disk();
                Directory.CreateDirectory(crashed);
                File.Copy(_paths.SavePath, Path.Combine(crashed, Path.GetFileName(_paths.SavePath)));
            });

            host.Events.Publish(new PrestigeRequested());

            Assert.Equal(before, during);
            var after = Disk();
            Assert.Contains("\"count\": 1", after[StateKey]);
            Assert.DoesNotContain("clicks.left.plus", after[LevelsKey]);
        }

        using var restarted = Start(crashed);
        var status = Status(restarted);
        Assert.Equal((0, 0L), (status.Count, status.Stars));
        Assert.True(status.IsAvailable);
        Assert.True(restarted.Economy.Balance > 100_000);
        Assert.Equal(1, Levels(restarted)["clicks.left.plus"]);
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public void Save_older_than_prestige_counts_everything_earned_before()
    {
        using (var host = Start())
        {
            Play(host);
            Assert.True(Ask<StatsChanged, StatsRequested>(host, new()).Snapshot.TotalEarned >= 150_000);
        }

        // Программа прошлой версии ничего не знала о престиже.
        var store = new Core.Storage.JsonFileStore(_paths.SavePath, _log);
        store.Load();
        store.Remove(StateKey);
        store.Flush();

        using var updated = Start();
        Assert.True(Status(updated).CycleEarned >= 150_000);
        Assert.True(Status(updated).IsAvailable);
    }
}

/// <summary>Путь игрока в окне магазина. Открывает настоящие окна, поэтому не идёт одновременно с живыми тестами.</summary>
[Collection(nameof(EmergencyStopTests))]
public sealed class PrestigeScreenTests
{
    [Fact]
    public void Prestige_starts_only_after_the_confirmation() => WpfThread.Run(() =>
    {
        var log = new RecordingLog();
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), log);
        data.Load();
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        var bus = new EventBus(log);
        var store = new MemoryStore();
        var economy = new CoinEconomy(store, bus, TimeProvider.System);
        using var screen = new ShopScreen(bus, economy, texts, () => true, Dispatcher.CurrentDispatcher);
        var requests = 0;
        bus.Subscribe<PrestigeRequested>(_ => requests++);
        new UpgradeShop(UpgradeCatalog.Load(data, log), economy, bus, store, TimeProvider.System, log).Publish();
        bus.Publish(new PrestigeChanged(new PrestigeStatus(0, 150_000, 100_000, 0, 0, 6)));
        Pump();
        screen.Open();
        var button = screen.Window!.Prestige.Button;
        Assert.True(button.IsEnabled);

        Answer(screen, dialog => dialog.Close());
        Click(button);
        Assert.Equal(0, requests);

        Answer(screen, dialog =>
        {
            for (var second = 0; second < ConfirmWindow.DelaySeconds; second++)
            {
                dialog.Tick();
            }

            Click(dialog.Confirm);
        });
        Click(button);
        Assert.Equal(1, requests);

        // Новый круг: кнопка снова закрыта, звёзды видны.
        bus.Publish(new PrestigeChanged(new PrestigeStatus(1, 0, 200_000, 6, 30, 0)));
        Pump();
        Assert.False(button.IsEnabled);
        Assert.Empty(log.Errors);
    });

    private static void Click(PixelButton button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    /// <summary>Окно подтверждения модальное: ответ ставится в очередь до того, как оно откроется.</summary>
    private static void Answer(ShopScreen screen, Action<PrestigeWindow> answer) => Dispatcher.CurrentDispatcher.BeginInvoke(
        () => answer(Assert.IsType<PrestigeWindow>(Assert.Single(screen.Window!.OwnedWindows.Cast<Window>()))),
        DispatcherPriority.ApplicationIdle);
}
