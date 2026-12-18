using System.Globalization;
using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Prestige;
using ADHDWindows.Core.Upgrades;

namespace ADHDWindows.App.Shop;

/// <summary>
/// Связывает магазин улучшений с его окном. Создаётся до запуска ядра, чтобы не пропустить первое состояние магазина.
/// Если модуль магазина не загружен, состояния нет и окно не открывается.
/// </summary>
internal sealed class ShopScreen : IDisposable
{
    private readonly IEventBus _events;
    private readonly IEconomy _economy;
    private readonly TextCatalog _texts;
    private readonly Func<bool> _designReady;
    private readonly Dispatcher _dispatcher;
    private readonly List<IDisposable> _subscriptions;
    private IReadOnlyList<UpgradeShopBranch>? _branches;
    private long _stars;
    private PrestigeStatus? _prestige;
    private ShopWindow? _window;

    public ShopScreen(IEventBus events, IEconomy economy, TextCatalog texts, Func<bool> designReady, Dispatcher dispatcher)
    {
        _events = events;
        _economy = economy;
        _texts = texts;
        _designReady = designReady;
        _dispatcher = dispatcher;
        _subscriptions =
        [
            events.Subscribe<UpgradeShopChanged>(change => OnUi(() => Update(change.Branches, change.Stars))),
            events.Subscribe<UpgradePurchased>(purchased => OnUi(() => _window?.Celebrate(purchased.Id))),
            events.Subscribe<UpgradePurchaseDenied>(denied => OnUi(() => _window?.Refuse(denied.Id))),
            events.Subscribe<CoinsEarned>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CoinsSpent>(_ => OnUi(RefreshBalance)),
            events.Subscribe<CoinsRefunded>(_ => OnUi(RefreshBalance)),
            events.Subscribe<PrestigeChanged>(change => OnUi(() => ShowPrestige(change.Status))),
            events.Subscribe<PrestigeCompleted>(done => OnUi(() => Congratulate(done))),
        ];
    }

    /// <summary>Магазин загружен, и окно можно открыть.</summary>
    public bool Available => _branches is not null;

    /// <summary>Окно, если оно открыто, для проверок.</summary>
    internal ShopWindow? Window => _window;

    public void Open()
    {
        if (!_designReady() || _branches is null)
        {
            return;
        }

        if (_window is null)
        {
            _window = new ShopWindow(_texts, id => _events.Publish(new UpgradePurchaseRequested(id)), ConfirmPrestige);
            _window.Closed += (_, _) => _window = null;
            _window.Update(_branches, _economy.Balance, _stars);
            if (_prestige is { } prestige)
            {
                _window.ShowPrestige(prestige);
            }

            _window.Show();
        }

        _window.Activate();
    }

    public void Dispose()
    {
        _subscriptions.ForEach(subscription => subscription.Dispose());
        _window?.Close();
    }

    private void OnUi(Action action) => _dispatcher.BeginInvoke(action);

    private void Update(IReadOnlyList<UpgradeShopBranch> branches, long stars)
    {
        _branches = branches;
        _stars = stars;
        _window?.Update(branches, _economy.Balance, stars);
    }

    private void RefreshBalance() => _window?.ShowBalance(_economy.Balance, _stars);

    private void ShowPrestige(PrestigeStatus status)
    {
        // О пороге сообщается в момент, когда он взят, а не при каждом запуске программы.
        if (_prestige is { IsReached: false } before && before.Count == status.Count && status.IsReached && _designReady())
        {
            ToastManager.Show(ToastKind.Reward, _texts.Get("prestige.open.title"), _texts.Get("prestige.open.text"), "star");
        }

        _prestige = status;
        _window?.ShowPrestige(status);
    }

    private void ConfirmPrestige()
    {
        if (_prestige is { IsAvailable: true } status && new PrestigeWindow(_texts, status) { Owner = _window }.ShowDialog() == true)
        {
            _events.Publish(new PrestigeRequested());
        }
    }

    private void Congratulate(PrestigeCompleted done)
    {
        RefreshBalance();
        if (_designReady())
        {
            ToastManager.Show(
                ToastKind.Reward,
                _texts.Get("prestige.done.title", done.Count),
                _texts.Get("prestige.done.text", done.Stars, done.BonusPercent.ToString("0.##", CultureInfo.CurrentCulture)),
                "star");
        }
    }
}
