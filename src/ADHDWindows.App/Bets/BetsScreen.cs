using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Prestige;

namespace ADHDWindows.App.Bets;

/// <summary>Связывает модуль пари с окном и уведомлениями. Без модуля окно не открывается.</summary>
internal sealed class BetsScreen : IDisposable
{
    private readonly IEventBus _events;
    private readonly IEconomy _economy;
    private readonly TextCatalog _texts;
    private readonly Func<bool> _designReady;
    private readonly Dispatcher _dispatcher;
    private readonly List<IDisposable> _subscriptions;
    private volatile BetsChanged? _latest;
    private BetsWindow? _window;

    public BetsScreen(IEventBus events, IEconomy economy, TextCatalog texts, Func<bool> designReady, Dispatcher dispatcher)
    {
        _events = events;
        _economy = economy;
        _texts = texts;
        _designReady = designReady;
        _dispatcher = dispatcher;
        _subscriptions =
        [
            events.Subscribe<BetsChanged>(change =>
            {
                _latest = change;
                OnUi(() => _window?.Update(change, _economy.Balance));
            }),
            events.Subscribe<CoinsEarned>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CoinsSpent>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CoinsRefunded>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CycleReset>(_ => OnUi(RefreshBalance)),
            events.Subscribe<BetDenied>(denied => OnUi(() => Notify(
                ToastKind.Danger, "bets.denied.title", _texts.Get($"bets.denied.{denied.Reason}"), "dice"))),
            events.Subscribe<BetFinished>(finished => OnUi(() => Finish(finished))),
        ];
    }

    /// <summary>Модуль пари ответил хотя бы раз.</summary>
    public bool Available => _latest is not null;

    internal BetsWindow? Window => _window;

    public void Request() => _events.Publish(new BetsRequested());

    public void Open()
    {
        if (!_designReady() || _latest is not { } latest)
        {
            return;
        }

        if (_window is null)
        {
            // Списание пишет на диск, поэтому просьбы уходят из фонового потока.
            _window = new BetsWindow(
                _texts,
                (id, subject, stake) => Task.Run(() => _events.Publish(new BetPlaceRequested(id, subject, stake))),
                () => Task.Run(() => _events.Publish(new BetSurrenderRequested())));
            _window.Closed += (_, _) => _window = null;
            _window.Update(latest, _economy.Balance);
            _window.Show();
        }

        _window.Activate();
    }

    public void Dispose()
    {
        _subscriptions.ForEach(subscription => subscription.Dispose());
        _window?.Close();
    }

    private void Finish(BetFinished finished)
    {
        var title = finished.Bet.Title;
        switch (finished.Outcome)
        {
            case BetOutcome.Won:
                Notify(ToastKind.Reward, "bets.won.title", _texts.Get("bets.won.text", title, CoinFormat.Short(finished.Earned)), "coin");
                break;
            case BetOutcome.Lost:
                Notify(ToastKind.Danger, "bets.lost.title", _texts.Get("bets.lost.text", title, CoinFormat.Short(finished.Bet.Stake)), "dice");
                break;
            default:
                Notify(ToastKind.Info, "bets.returned.title", _texts.Get("bets.returned.text", title, CoinFormat.Short(finished.Bet.Stake)), "coin");
                break;
        }
    }

    private void RefreshBalance() => _window?.ShowBalance(_economy.Balance);

    private void OnUi(Action action) => _dispatcher.BeginInvoke(action);

    private void Notify(ToastKind kind, string title, string text, string icon)
    {
        if (_designReady())
        {
            ToastManager.Show(kind, _texts.Get(title), text, icon);
        }
    }
}
