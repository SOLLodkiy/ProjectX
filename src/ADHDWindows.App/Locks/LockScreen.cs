using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Locks;
using ADHDWindows.Core.Prestige;

namespace ADHDWindows.App.Locks;

/// <summary>
/// Связывает блокировку с окном покупки. Создаётся до запуска ядра: иначе первое событие модуля потерялось бы.
/// Окна открываются через очередь интерфейса, то есть после завершения запуска.
/// </summary>
internal sealed class LockScreen : IDisposable
{
    private readonly IEventBus _events;
    private readonly IEconomy _economy;
    private readonly TextCatalog _texts;
    private readonly Func<bool> _designReady;
    private readonly Dispatcher _dispatcher;
    private readonly List<IDisposable> _subscriptions;
    private IReadOnlyList<LockOffer> _offers = [];
    private LockScreenWindow? _window;
    private string? _asked;

    public LockScreen(IEventBus events, IEconomy economy, TextCatalog texts, Func<bool> designReady, Dispatcher dispatcher)
    {
        _events = events;
        _economy = economy;
        _texts = texts;
        _designReady = designReady;
        _dispatcher = dispatcher;
        _subscriptions =
        [
            events.Subscribe<LockOffersChanged>(change => OnUi(() => Update(change.Offers))),
            events.Subscribe<LockScreenRequested>(request => OnUi(() => Ask(request.Key))),
            events.Subscribe<UnlockDenied>(_ => OnUi(() => _window?.Refuse())),
            events.Subscribe<ItemUnlocked>(unlocked => OnUi(() => Celebrate(unlocked.Offer))),
            events.Subscribe<CoinsEarned>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CoinsSpent>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CoinsRefunded>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CycleReset>(_ => OnUi(RefreshBalance)),
        ];
    }

    public bool HasOffers => _offers.Count > 0;

    /// <summary>Пункт меню: если покупать пока нечего, объясняет, откуда берётся этот список.</summary>
    public void OpenFromMenu()
    {
        if (_designReady() && _offers.Count == 0)
        {
            ToastManager.Show(ToastKind.Info, _texts.Get("lock.none.title"), _texts.Get("lock.none.text"), "unlock");
            return;
        }

        _asked = null;
        Open();
    }

    public void Open()
    {
        if (!_designReady() || _offers.Count == 0)
        {
            return;
        }

        if (_window is null)
        {
            _window = new LockScreenWindow(_texts, key => _events.Publish(new UnlockRequested(key)));
            _window.Closed += (_, _) => _window = null;
            _window.Update(Ordered(), _economy.Balance);
            _window.Show();
        }
        else
        {
            _window.Update(Ordered(), _economy.Balance);
            _window.Raise();
        }
    }

    public void Dispose()
    {
        _subscriptions.ForEach(subscription => subscription.Dispose());
        _window?.Close();
    }

    /// <summary>Игрок попытался открыть программу: она встаёт в списке первой.</summary>
    private void Ask(string key)
    {
        _asked = key;
        Open();
        _window?.Highlight(key);
    }

    private IReadOnlyList<LockOffer> Ordered() => [.. _offers.OrderByDescending(offer => offer.Key == _asked)];

    private void OnUi(Action action) => _dispatcher.BeginInvoke(action);

    private void Update(IReadOnlyList<LockOffer> offers)
    {
        _offers = offers;
        if (offers.Count == 0)
        {
            _window?.Close();
        }
        else
        {
            _window?.Update(Ordered(), _economy.Balance);
        }
    }

    private void RefreshBalance() => _window?.ShowBalance(_economy.Balance);

    private void Celebrate(LockOffer offer)
    {
        if (_designReady())
        {
            ToastManager.Show(ToastKind.Success, _texts.Get("lock.unlocked.title"), offer.Name, "unlock");
        }
    }
}
