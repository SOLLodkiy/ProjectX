using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Modules;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;

namespace ADHDWindows.Modules.Cards;

/// <summary>Карточки усложнений и событий (идея 021). Наборы лежат в data/cards.</summary>
public sealed class CardsModule : IModule
{
    private CardAlbum? _album;

    public string Id => "cards";

    public string Name => "Карточки";

    /// <summary>Коллекция, для проверок.</summary>
    internal CardAlbum? Album => _album;

    public void Start(IModuleContext context)
    {
        var album = _album = new CardAlbum(
            CardSet.Load(context.Data, context.Log), context.Economy, context.Events, context.Saves, context.Texts, TimeProvider.System, context.Log);
        var events = context.Events;
        events.Subscribe<HardshipStatus>(album.OnHardshipStatus);
        events.Subscribe<RandomEventStatus>(album.OnRandomEventStatus);
        events.Subscribe<HardshipEnded>(album.OnHardshipEnded);
        events.Subscribe<RandomEventEnded>(album.OnRandomEventEnded);
        events.Subscribe<CardsRequested>(_ => album.Publish());

        // Планировщики и статистика запускаются позже и отвечают сразу, когда готовы все модули.
        events.Subscribe<AppStarted>(_ => Ask(events, album));
        events.Subscribe<ProgressReset>(_ => Ask(events, album));
    }

    public void Stop()
    {
    }

    private static void Ask(IEventBus events, CardAlbum album)
    {
        events.Publish(new HardshipStatusRequested());
        events.Publish(new RandomEventStatusRequested());
        using (events.Subscribe<StatsChanged>(change => album.Seed(change.Snapshot.Counters)))
        {
            events.Publish(new StatsRequested());
        }

        album.Ready();
    }
}
