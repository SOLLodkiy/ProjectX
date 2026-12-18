using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Input;
using ADHDWindows.Core.Locks;
using ADHDWindows.Core.Media;
using ADHDWindows.Core.Modules;
using ADHDWindows.Core.Prestige;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;

namespace ADHDWindows.Modules.Bets;

/// <summary>Пари с самим собой (идея 018): ставка, условие и выигрыш по сложности. Список пари лежит в data/bets.</summary>
public sealed class BetsModule : IModule
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly CancellationTokenSource _stop = new();
    private IModuleContext? _context;
    private BetBook? _book;
    private Thread? _worker;

    public string Id => "bets";

    public string Name => "Пари";

    /// <summary>Книга пари, для проверок.</summary>
    internal BetBook? Book => _book;

    public void Start(IModuleContext context)
    {
        _context = context;
        var catalog = BetCatalog.Load(context.Data, context.Log);
        var book = _book = new BetBook(catalog, context.Economy, context.Events, context.Saves, context.Texts, TimeProvider.System, context.Log);
        context.Log.Info($"Пари в данных: {catalog.Bets.Count}");

        var events = context.Events;
        events.Subscribe<ClickCounted>(book.OnClick);
        events.Subscribe<CoinsEarned>(book.OnEarned);
        events.Subscribe<CoinsSpent>(book.OnSpent);
        events.Subscribe<MediaTimeCounted>(book.OnMedia);
        events.Subscribe<QuestsChanged>(book.OnQuests);
        events.Subscribe<QuestCompleted>(book.OnQuestCompleted);
        events.Subscribe<SiteWatchChanged>(book.OnSites);
        events.Subscribe<CollectionChanged>(book.OnCollection);
        events.Subscribe<HardshipStatus>(book.OnHardshipStatus);
        events.Subscribe<HardshipStarted>(book.OnHardshipStarted);
        events.Subscribe<HardshipEnded>(book.OnHardshipEnded);
        events.Subscribe<HardshipSkipped>(book.OnHardshipSkipped);
        events.Subscribe<RandomEventStatus>(book.OnRandomEventStatus);
        events.Subscribe<RandomEventStarted>(book.OnRandomEventStarted);
        events.Subscribe<RandomEventEnded>(book.OnRandomEventEnded);
        events.Subscribe<BetsRequested>(_ => book.Publish());
        events.Subscribe<BetPlaceRequested>(request => book.Place(request.Id, request.Subject, request.Stake));
        events.Subscribe<BetSurrenderRequested>(_ => book.Surrender());
        events.Subscribe<CycleReset>(_ => book.OnCycleReset());
        events.Subscribe<EmergencyStopping>(_ => book.Return());
        events.Subscribe<AppStopping>(_ => book.OnStopping());

        // Остальные модули запускаются позже, поэтому их состояние спрашивается, когда готовы все.
        events.Subscribe<AppStarted>(_ => Ask(events, book));
        events.Subscribe<ProgressReset>(_ => Ask(events, book));
        book.Publish();

        _worker = new Thread(Work) { IsBackground = true, Name = "Bets", Priority = ThreadPriority.BelowNormal };
        _worker.Start();
    }

    public void Stop()
    {
        _stop.Cancel();
        if (_worker?.Join(StopTimeout) == false)
        {
            _context?.Log.Warn("Поток пари не закрылся вовремя");
        }

        _book?.Flush();
    }

    private static void Ask(IEventBus events, BetBook book)
    {
        events.Publish(new CollectionRequested());
        events.Publish(new QuestsRequested());
        events.Publish(new HardshipStatusRequested());
        events.Publish(new RandomEventStatusRequested());
        events.Publish(new SiteWatchStatusRequested());
        book.Watch(force: true);
    }

    private void Work()
    {
        while (!_stop.Token.WaitHandle.WaitOne(TickInterval))
        {
            try
            {
                _book!.Tick();
            }
            catch (Exception exception)
            {
                _context!.Log.Error("Ошибка таймера пари", exception);
            }
        }
    }
}
