using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Progress;

namespace ADHDWindows.App.Cards;

/// <summary>
/// Связывает модуль карточек с окном и уведомлениями. Уведомления выключаются вместе с уведомлениями о достижениях.
/// </summary>
internal sealed class CardsScreen : IDisposable
{
    private readonly IEventBus _events;
    private readonly TextCatalog _texts;
    private readonly Func<bool> _designReady;
    private readonly Dispatcher _dispatcher;
    private readonly List<IDisposable> _subscriptions;
    private volatile CardsChanged? _latest;
    private volatile bool _notify = true;
    private CardsWindow? _window;

    public CardsScreen(IEventBus events, TextCatalog texts, Func<bool> designReady, Dispatcher dispatcher)
    {
        _events = events;
        _texts = texts;
        _designReady = designReady;
        _dispatcher = dispatcher;
        _subscriptions =
        [
            events.Subscribe<ProgressChanged>(change => _notify = change.Snapshot.Notifications),
            events.Subscribe<CardsChanged>(change =>
            {
                _latest = change;
                OnUi(() => _window?.Update(change.Sets));
            }),
            events.Subscribe<CardOpened>(opened => OnUi(() =>
            {
                _window?.Celebrate(opened.Card.Id);
                Notify(
                    ToastKind.Info,
                    _texts.Get("cards.toast.title"),
                    opened.Card.Title,
                    _designReady() && PixelAssets.Current.Find(opened.Card.Icon) is not null ? opened.Card.Icon : opened.Card.FallbackIcon);
            })),
            events.Subscribe<CardSetCompleted>(completed => OnUi(() => Notify(
                ToastKind.Reward,
                _texts.Get("cards.toast.set"),
                completed.Set.Cosmetic is { } cosmetic
                    ? _texts.Get("cards.toast.set.cosmetic", completed.Set.Title, CoinFormat.Short(completed.Earned), _texts.Get($"cosmetics.{cosmetic}.title"))
                    : _texts.Get("cards.toast.set.text", completed.Set.Title, CoinFormat.Short(completed.Earned)),
                completed.Set.Icon))),
        ];
    }

    /// <summary>Модуль карточек ответил хотя бы раз.</summary>
    public bool Available => _latest is not null;

    internal CardsWindow? Window => _window;

    public void Request() => _events.Publish(new CardsRequested());

    public void Open()
    {
        if (!_designReady() || _latest is not { } latest)
        {
            return;
        }

        if (_window is null)
        {
            _window = new CardsWindow(_texts);
            _window.Closed += (_, _) => _window = null;
            _window.Update(latest.Sets);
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

    private void Notify(ToastKind kind, string title, string text, string icon)
    {
        if (_notify && _designReady())
        {
            ToastManager.Show(kind, title, text, icon);
        }
    }
}
