using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Quests;

namespace ADHDWindows.App.Bets;

/// <summary>
/// Окно пари: идущее пари с прогрессом или выбор ставки и список того, на что можно поспорить сейчас.
/// </summary>
internal sealed class BetsWindow : PixelWindow
{
    private const int ContentWidth = 270;
    private const int ListHeight = 250;
    private const long StakeStep = 10;

    private readonly TextCatalog _texts;
    private readonly Action<string, string?, long> _onPlace;
    private readonly Action _onSurrender;
    private readonly StackPanel _active = new();
    private readonly StackPanel _choice = new();
    private readonly StackPanel _offers = new() { Margin = new Thickness(0, 0, 4, 0) };
    private readonly PixelText _stakeText = new() { TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly PixelText _note = new() { Wrap = true, Foreground = PixelAssets.Current.Brush("mist"), Margin = new Thickness(1, 2, 0, 3) };
    private readonly PixelImage _icon = new() { Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly PixelText _title = new() { Wrap = true };
    private readonly PixelMeter _meter = new() { Margin = new Thickness(0, 3, 0, 2) };
    private readonly PixelText _progress = new();
    private readonly PixelText _left = new() { TextAlignment = TextAlignment.Right };
    private readonly PixelText _prize = new() { Foreground = PixelAssets.Current.Brush("gold"), Margin = new Thickness(0, 2, 0, 0), Wrap = true };
    private readonly PixelText _wait = new() { Wrap = true, Foreground = PixelAssets.Current.Brush("mist"), Margin = new Thickness(0, 2, 0, 0) };
    private readonly List<BetRow> _rows = [];
    private BetsChanged? _state;
    private string? _offersShown;
    private string? _confirming;
    private long _balance;
    private long _stake;

    public BetsWindow(TextCatalog texts, Action<string, string?, long> onPlace, Action onSurrender)
    {
        _texts = texts;
        _onPlace = onPlace;
        _onSurrender = onSurrender;
        Title = texts.Get("bets.title");
        IconSprite = "dice";

        BuildActive();
        BuildChoice();
        var layout = new StackPanel { Width = ContentWidth, Children = { _active, _choice } };
        TextElement.SetForeground(layout, PixelAssets.Current.Brush("text"));
        Content = layout;
    }

    /// <summary>«Сдаться». Первый клик только спрашивает: ставка сгорит.</summary>
    public PixelButton Surrender { get; } = new() { Kind = PixelButtonKind.Danger, Focusable = false, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };

    internal IReadOnlyList<BetRow> Rows => _rows;

    internal long Stake => _stake;

    internal IReadOnlyList<string> ActiveTexts => [_title.Text, _progress.Text, _left.Text, _prize.Text, _wait.Text];

    internal bool ShowsActive => _active.Visibility == Visibility.Visible;

    internal string Note => _note.Text;

    public void Update(BetsChanged state, long balance)
    {
        _state = state;
        _balance = balance;
        if (state.Active is { } bet)
        {
            ShowActive(bet);
        }
        else
        {
            ShowChoice(state);
        }

        _active.Visibility = state.Active is null ? Visibility.Collapsed : Visibility.Visible;
        _choice.Visibility = state.Active is null ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ShowBalance(long balance)
    {
        if (_state is { } state)
        {
            Update(state, balance);
        }
    }

    internal void SetStake(long stake)
    {
        if (_state is { } state)
        {
            _stake = Math.Clamp(stake, state.Limits.Min, Math.Max(state.Limits.Min, state.Limits.Most(_balance)));
            ShowStake(state);
        }
    }

    private void BuildActive()
    {
        AutomationProperties.SetAutomationId(Surrender, "bets.surrender");
        Surrender.Click += (_, _) =>
        {
            if (_state?.Active is not { } bet)
            {
                return;
            }

            if (_confirming == bet.Title)
            {
                _confirming = null;
                _onSurrender();
                return;
            }

            _confirming = bet.Title;
            ShowActive(bet);
        };

        var numbers = new DockPanel();
        DockPanel.SetDock(_progress, Dock.Left);
        numbers.Children.Add(_progress);
        numbers.Children.Add(_left);
        var text = new StackPanel { Children = { _title, _meter, numbers, _prize, _wait } };
        var body = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        body.Children.Add(_icon);
        body.Children.Add(text);
        _active.Children.Add(new PixelFrame { Sprite = "inset", Padding = new Thickness(4), Child = body });
        _active.Children.Add(Surrender);
    }

    private void BuildChoice()
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 1) };
        var label = new PixelText { Text = _texts.Get("bets.stake"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 0, 4, 0) };
        DockPanel.SetDock(label, Dock.Left);
        row.Children.Add(label);
        AddStakeButton(row, Dock.Right, _texts.Get("bets.stake.max"), "bets.stake.max", () => long.MaxValue);
        AddStakeButton(row, Dock.Right, "+", "bets.stake.more", () => _stake + StakeStep);
        AddStakeButton(row, Dock.Left, _texts.Get("bets.stake.min"), "bets.stake.min", () => 0);
        AddStakeButton(row, Dock.Left, "-", "bets.stake.less", () => _stake - StakeStep);
        row.Children.Add(_stakeText);
        _choice.Children.Add(row);
        _choice.Children.Add(_note);
        _choice.Children.Add(new ScrollViewer
        {
            Content = _offers,
            MaxHeight = ListHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        });
    }

    private void AddStakeButton(DockPanel row, Dock side, string text, string id, Func<long> stake)
    {
        var button = new PixelButton { Content = text, Focusable = false, Margin = new Thickness(1, 0, 1, 0) };
        button.Click += (_, _) => SetStake(stake());
        AutomationProperties.SetAutomationId(button, id);
        DockPanel.SetDock(button, side);
        row.Children.Add(button);
    }

    private void ShowActive(BetView bet)
    {
        if (_confirming != bet.Title)
        {
            _confirming = null;
        }

        _icon.Sprite = bet.Icon;
        _title.Text = bet.Title;
        _meter.Share = bet.Share;
        _meter.Color = bet.Wait == BetWait.None ? "gold" : "mist";
        _progress.Text = bet.Goal > 0
            ? $"{Math.Floor(bet.Progress).ToString(CultureInfo.InvariantCulture)}/{bet.Goal.ToString(CultureInfo.InvariantCulture)}"
            : string.Empty;
        _left.Text = bet.Limit > 0 ? _texts.Get("bets.left", QuestFormat.Remaining(TimeSpan.FromSeconds(bet.Left))) : string.Empty;
        _prize.Text = _texts.Get("bets.prize", CoinFormat.Short(bet.Stake), CoinFormat.Short(bet.Stake + bet.Win));
        _wait.Text = bet.Wait == BetWait.None ? _texts.Get("bets.pauseHint") : _texts.Get($"bets.wait.{bet.Wait}");
        Surrender.Content = _texts.Get(_confirming is null ? "bets.surrender" : "bets.surrender.sure", CoinFormat.Short(bet.Stake));
    }

    private void ShowChoice(BetsChanged state)
    {
        _confirming = null;

        // Список перестраивается, только когда он изменился: иначе сбивались бы выбранный сайт и прокрутка.
        var signature = string.Join('|', state.Offers.Select(offer => $"{offer.Id}:{offer.Title}:{string.Join(',', offer.Subjects)}"));
        if (signature != _offersShown)
        {
            _offersShown = signature;
            var chosen = _rows.ToDictionary(row => row.Offer.Id, row => row.Subject?.Key);
            _rows.Clear();
            _offers.Children.Clear();
            foreach (var offer in state.Offers)
            {
                var row = new BetRow(_texts, offer, chosen.GetValueOrDefault(offer.Id), (id, subject) => _onPlace(id, subject, _stake));
                _rows.Add(row);
                _offers.Children.Add(row);
            }
        }

        SetStake(_stake);
    }

    private void ShowStake(BetsChanged state)
    {
        var most = state.Limits.Most(_balance);
        _stakeText.Text = CoinFormat.Short(_stake);
        _stakeText.Foreground = PixelAssets.Current.Brush(most > 0 ? "gold" : "mist");
        _note.Text = most == 0 ? _texts.Get("bets.poor", NeededBalance(state.Limits))
            : state.Offers.Count == 0 ? _texts.Get("bets.none")
            : _texts.Get("bets.hint", CoinFormat.Short(most));
        foreach (var row in _rows)
        {
            row.ShowStake(_stake, most > 0);
        }
    }

    private static long NeededBalance(BetLimits limits) => (long)Math.Ceiling(limits.Min / (limits.Percent / 100));
}

/// <summary>Одно пари в списке: условие, сложность, выигрыш и выбор сайта, если он нужен.</summary>
internal sealed class BetRow : PixelFrame
{
    private readonly TextCatalog _texts;
    private readonly PixelText _title = new() { Wrap = true };
    private readonly PixelText _prize = new() { Foreground = PixelAssets.Current.Brush("gold"), VerticalAlignment = VerticalAlignment.Center };
    private int _index;

    public BetRow(TextCatalog texts, BetOffer offer, string? subject, Action<string, string?> onPlace)
    {
        _texts = texts;
        Offer = offer;
        _index = Math.Max(0, offer.Subjects.ToList().FindIndex(item => item.Key == subject));
        Sprite = "inset";
        Padding = new Thickness(4);
        Margin = new Thickness(0, 0, 0, 2);
        AutomationProperties.SetAutomationId(this, "bets.row:" + offer.Id);

        Place = new PixelButton { Content = texts.Get("bets.place"), Kind = PixelButtonKind.Primary, Focusable = false };
        Place.Click += (_, _) => onPlace(offer.Id, Subject?.Key);
        AutomationProperties.SetAutomationId(Place, "bets.place:" + offer.Id);

        var footer = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        DockPanel.SetDock(Place, Dock.Right);
        footer.Children.Add(Place);
        if (offer.Subjects.Count > 1)
        {
            footer.Children.Add(Switch(">", 1));
            footer.Children.Add(Switch("<", -1));
        }

        footer.Children.Add(_prize);

        var text = new StackPanel
        {
            Children =
            {
                _title,
                new PixelText { Text = $"{texts.Get($"bets.tier.{offer.Tier}")}. {offer.Text}", Foreground = PixelAssets.Current.Brush("mist"), Wrap = true },
                footer,
            },
        };
        var icon = new PixelImage { Sprite = offer.Icon, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, Dock.Left);
        Child = new DockPanel { Children = { icon, text } };
        _title.Text = offer.TitleFor(Subject);
    }

    public BetOffer Offer { get; }

    public PixelButton Place { get; }

    public BetSubject? Subject => Offer.Subjects.Count == 0 ? null : Offer.Subjects[_index];

    internal string TitleText => _title.Text;

    internal string PrizeText => _prize.Text;

    internal void Next(int step)
    {
        _index = (_index + step + Offer.Subjects.Count) % Offer.Subjects.Count;
        _title.Text = Offer.TitleFor(Subject);
    }

    public void ShowStake(long stake, bool enabled)
    {
        _prize.Text = _texts.Get("bets.win", CoinFormat.Short(Offer.WinFor(stake)));
        Place.IsEnabled = enabled;
    }

    private PixelButton Switch(string text, int step)
    {
        var button = new PixelButton { Content = text, Focusable = false, Margin = new Thickness(0, 0, 2, 0) };
        button.Click += (_, _) => Next(step);
        AutomationProperties.SetAutomationId(button, $"bets.site{(step > 0 ? "Next" : "Previous")}:{Offer.Id}");
        DockPanel.SetDock(button, Dock.Right);
        return button;
    }
}
