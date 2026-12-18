using System.Text;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Modules;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Storage;
using ADHDWindows.Modules.Events;
using ADHDWindows.Modules.Hardships;

namespace ADHDWindows.Tests;

/// <summary>
/// Совместимость механик по настоящим сборкам модулей. Новое усложнение или событие попадает в проверку само.
/// С переменной среды ADHDWINDOWS_MATRIX тест записывает матрицу усложнений в указанный файл.
/// </summary>
public sealed class CompatibilityTests : IDisposable
{
    private const string MatrixVariable = "ADHDWINDOWS_MATRIX";

#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static readonly Lazy<IReadOnlyList<IModule>> Modules = new(() => ModuleLoader.Load(
        Path.Combine(RepositoryRoot.Find(), "src", "ADHDWindows.App", "bin", Configuration, "net10.0-windows", "modules"),
        new RecordingLog()));

    private readonly TempDirectory _temp = new();
    private readonly RecordingLog _log = new();

    private static IReadOnlyList<HardshipInfo> Hardships =>
        [.. Modules.Value.OfType<HardshipModule>().Select(module => module.Info).OrderBy(info => info.Level).ThenBy(info => info.Id, StringComparer.Ordinal)];

    private static IReadOnlyList<RandomEventInfo> RandomEvents =>
        [.. Modules.Value.OfType<RandomEventModule>().Select(module => module.Info).OrderBy(info => info.Id, StringComparer.Ordinal)];

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Every_pair_of_hardships_has_a_rule()
    {
        Assert.True(Hardships.Count >= 30, $"усложнений: {Hardships.Count}");
        Assert.Equal(Hardships.Count, Hardships.Select(info => info.Id).Distinct().Count());
        var matrix = new StringBuilder("| | " + string.Join(" | ", Hardships.Select(info => info.Id)) + " |\n|");
        matrix.Append(string.Concat(Enumerable.Repeat(" --- |", Hardships.Count + 1))).Append('\n');
        foreach (var first in Hardships)
        {
            matrix.Append($"| {first.Id} |");
            foreach (var second in Hardships)
            {
                var together = HardshipInfo.CanCombine(first, second);
                Assert.Equal(together, HardshipInfo.CanCombine(second, first));
                if (together)
                {
                    Assert.Equal(HardshipResources.None, first.Resources & second.Resources);
                }

                matrix.Append(first.Id == second.Id ? " — |" : together ? " + |" : (first.Resources & second.Resources) != 0 ? " Р |" : " У |");
            }

            matrix.Append('\n');
        }

        if (Environment.GetEnvironmentVariable(MatrixVariable) is { Length: > 0 } path)
        {
            File.WriteAllText(path, matrix.ToString());
        }
    }

    /// <summary>Оба планировщика вместе на настоящих усложнениях и событиях: десять суток игры на ручных часах.</summary>
    [Fact]
    public void Two_schedulers_never_share_a_resource()
    {
        var clock = new ManualClock();
        var bus = new EventBus(_log);
        var store = new JsonFileStore(_temp.Combine("save.json"), _log);
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), _log);
        data.Load();
        var texts = new TextCatalog(data, "ru", _log);
        texts.Use("ru");
        var economy = new CoinEconomy(store, bus, clock);
        var random = new Random(26);
        using var hardships = new HardshipScheduler(
            HardshipRules.Load(data, _log), economy, bus, new ScopedStore(store, "h"), new ScopedStore(store, "hs"), texts, clock, new Random(1), _log);
        using var events = new EventScheduler(
            EventRules.Load(data, _log), bus, new ScopedStore(store, "e"), new ScopedStore(store, "es"), texts, clock, new Random(2), _log);
        bus.Subscribe<HardshipStatus>(events.OnHardshipStatus);
        bus.Subscribe<HardshipWarned>(events.OnHardshipWarned);
        bus.Subscribe<HardshipStarted>(_ => events.OnHardshipStarted());
        bus.Subscribe<HardshipEnded>(_ => events.OnHardshipEnded());

        var running = new Dictionary<string, HardshipResources>();
        var resources = Hardships.ToDictionary(info => info.Id, info => info.Resources);
        var started = 0;
        var happened = 0;
        bus.Subscribe<HardshipStartRequested>(request =>
        {
            Assert.DoesNotContain(running, item => (item.Value & resources[request.Id]) != 0);
            running.Add(request.Id, resources[request.Id]);
            started++;
        });
        bus.Subscribe<HardshipStopRequested>(request => running.Remove(request.Id));
        bus.Subscribe<RandomEventStarted>(item =>
        {
            happened++;
            Assert.True(item.Event.Resources == HardshipResources.None || running.Count == 0, item.Event.Id);
        });
        foreach (var info in Hardships)
        {
            hardships.Offer(info);
        }

        foreach (var info in RandomEvents)
        {
            events.Offer(info);
        }

        string? blocked = null;
        for (var i = 0; i < 10 * 24 * 60 * 12; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(5));
            if (random.Next(400) == 0)
            {
                blocked = blocked is null ? "fullscreen" : null;
            }

            if (random.Next(3000) == 0)
            {
                hardships.SetQuiet(TimeSpan.FromMinutes(random.Next(0, 60)));
            }

            if (random.Next(5000) == 0)
            {
                clock.Advance(TimeSpan.FromHours(-random.Next(1, 4)));
            }

            hardships.Tick(blocked);
            events.Tick(blocked);
            if (blocked is not null)
            {
                Assert.Null(hardships.Active);
                Assert.True(events.Active is null || events.Active.Resources == HardshipResources.None);
            }
        }

        // Ошибки проверок внутри подписчиков шина записывает в журнал.
        Assert.Empty(_log.Errors);
        Assert.True(started > 200, $"усложнений начато: {started}");
        Assert.True(happened > 100, $"событий начато: {happened}");
    }

    [Fact]
    public void Clock_moved_back_does_not_prolong_a_hardship()
    {
        var clock = new ManualClock();
        var bus = new EventBus(_log);
        var store = new JsonFileStore(_temp.Combine("save.json"), _log);
        var texts = new TextCatalog(new GameData(_temp.Path, _log), "ru", _log);
        using var scheduler = new HardshipScheduler(
            HardshipRules.Default, new CoinEconomy(store, bus, clock), bus, new ScopedStore(store, "h"), new ScopedStore(store, "s"), texts, clock, new Random(1), _log);
        scheduler.Offer(new HardshipInfo("wind", HardshipLevel.Easy, HardshipResources.CursorMotion));
        Assert.True(scheduler.Test("wind", null));

        clock.Advance(TimeSpan.FromHours(-3));
        scheduler.Tick(null);
        Assert.NotNull(scheduler.Active);
        clock.Advance(TimeSpan.FromMinutes(6));
        scheduler.Tick(null);

        Assert.Null(scheduler.Active);
    }

    [Fact]
    public void Wheel_opened_by_the_player_stays_during_quiet_time_and_yields_to_safety()
    {
        var clock = new ManualClock();
        var bus = new EventBus(_log);
        var store = new JsonFileStore(_temp.Combine("save.json"), _log);
        var texts = new TextCatalog(new GameData(_temp.Path, _log), "ru", _log);
        using var scheduler = new EventScheduler(
            EventRules.Default, bus, new ScopedStore(store, "e"), new ScopedStore(store, "s"), texts, clock, new Random(1), _log);
        scheduler.Offer(new RandomEventInfo("wheel", HardshipResources.Screen, Manual: true));
        scheduler.OnHardshipStatus(new HardshipStatus(
            HardshipMode.Normal, 1, [], null, null, null, clock.GetUtcNow() + TimeSpan.FromHours(1), "quiet"));
        Assert.False(scheduler.Open("wheel", "fullscreen"));

        Assert.True(scheduler.Open("wheel"));
        clock.Advance(TimeSpan.FromSeconds(1));
        scheduler.Tick(null);
        Assert.NotNull(scheduler.Active);
        scheduler.Tick("fullscreen");

        Assert.Null(scheduler.Active);
    }
}
