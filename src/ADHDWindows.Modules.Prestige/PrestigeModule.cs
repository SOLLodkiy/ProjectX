using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Modules;
using ADHDWindows.Core.Prestige;
using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Upgrades;

namespace ADHDWindows.Modules.Prestige;

/// <summary>
/// Престиж: сброс монеток, обычных улучшений и уровней в обмен на звёзды (идея 017). Звёзды дают вечный бонус
/// к доходу и тратятся в своей ветке магазина.
/// </summary>
public sealed class PrestigeModule : IModule
{
    private PrestigeTracker? _tracker;

    public string Id => "prestige";

    public string Name => "Престиж";

    public void Start(IModuleContext context)
    {
        var tracker = _tracker = new PrestigeTracker(PrestigeRules.Load(context.Data, context.Log), context.Economy, context.Events, context.Saves, context.Log);
        context.Events.Subscribe<CoinsEarned>(tracker.OnEarned);
        context.Events.Subscribe<UpgradesChanged>(change => tracker.OnUpgrades(change.Owned));
        context.Events.Subscribe<PrestigeStatusRequested>(_ => tracker.Publish());
        context.Events.Subscribe<PrestigeRequested>(_ => tracker.Prestige());
        context.Events.Subscribe<PrestigeCompleted>(done => context.Events.Publish(
            new FeedPosted("star", context.Texts.Get("feed.prestige", done.Count, done.Stars))));

        // Заработок до появления престижа знает только статистика. Она отвечает сразу, когда все модули запущены.
        context.Events.Subscribe<StatsChanged>(change => tracker.Seed(change.Snapshot.TotalEarned));
        context.Events.Subscribe<AppStarted>(_ => context.Events.Publish(new StatsRequested()));
        context.Events.Subscribe<BetsChanged>(change => tracker.SetBlocked(change.Active is not null));
        context.Events.Publish(new BetsRequested());
        context.Events.Publish(new UpgradesRequested());
        tracker.Publish();
    }

    public void Stop()
    {
        _tracker?.Dispose();
        _tracker = null;
    }
}
