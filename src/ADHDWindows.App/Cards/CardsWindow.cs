using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;

namespace ADHDWindows.App.Cards;

/// <summary>
/// Окно карточек: наборы с прогрессом и наградой, внизу — подробности карточки под курсором.
/// Закрытая карточка видна силуэтом, а у выключенной в настройках показано, что набор с ней не собрать.
/// </summary>
internal sealed class CardsWindow : PixelWindow
{
    private const int ContentWidth = 312;
    private const int ListHeight = 250;
    private const int DetailsHeight = 52;

    /// <summary>Все символы палитры: силуэт закрашивает картинку одним цветом.</summary>
    private const string PaletteKeys = "KDPHLMTWYOBGgRrCcVvN";
    private const char SilhouetteKey = 'L';
    private const string SilhouetteSuffix = "#closed";

    private readonly TextCatalog _texts;
    private readonly StackPanel _sets = new() { Margin = new Thickness(0, 0, 4, 0) };
    private readonly PixelText _total = new() { Margin = new Thickness(1, 0, 0, 3) };
    private readonly PixelImage _icon = new() { Zoom = 2, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly PixelText _title = new();
    private readonly PixelText _text = new() { Wrap = true, Foreground = PixelAssets.Current.Brush("mist") };
    private readonly PixelText _state = new() { Wrap = true, Margin = new Thickness(0, 1, 0, 0) };
    private readonly Dictionary<string, FrameworkElement> _tiles = new(StringComparer.Ordinal);
    private IReadOnlyList<CardSetView> _shown = [];
    private string? _selected;

    public CardsWindow(TextCatalog texts)
    {
        _texts = texts;
        Title = texts.Get("cards.title");
        IconSprite = "book";

        var layout = new StackPanel { Width = ContentWidth };
        layout.Children.Add(_total);
        layout.Children.Add(new ScrollViewer
        {
            Content = _sets,
            Height = ListHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        });

        var details = new DockPanel { Height = DetailsHeight };
        DockPanel.SetDock(_icon, Dock.Left);
        details.Children.Add(_icon);
        details.Children.Add(new StackPanel { Children = { _title, _text, _state } });
        layout.Children.Add(new PixelFrame { Sprite = "inset", Padding = new Thickness(4), Margin = new Thickness(0, 4, 0, 0), Child = details });
        TextElement.SetForeground(layout, PixelAssets.Current.Brush("text"));
        Content = layout;
        ShowDetails(null);
    }

    /// <summary>Тексты под списком, для проверок.</summary>
    internal IReadOnlyList<string> Details => [_title.Text, _text.Text, _state.Text];

    internal string Total => _total.Text;

    internal int TileCount => _tiles.Count;

    public void Update(IReadOnlyList<CardSetView> sets)
    {
        _shown = sets;
        _sets.Children.Clear();
        _tiles.Clear();
        _total.Text = _texts.Get("cards.total", sets.Sum(set => set.OpenCount), sets.Sum(set => set.Cards.Count));
        foreach (var set in sets)
        {
            _sets.Children.Add(Build(set));
        }

        ShowDetails(Find(_selected));
    }

    /// <summary>Подсвечивает только что открытую карточку.</summary>
    public void Celebrate(string id)
    {
        if (_tiles.TryGetValue(id, out var tile))
        {
            tile.BringIntoView();
            PixelAnimations.Flash(tile);
            Select(id);
        }
    }

    internal void Select(string id)
    {
        _selected = id;
        ShowDetails(Find(id));
    }

    private CardView? Find(string? id) => _shown.SelectMany(set => set.Cards).FirstOrDefault(card => card.Id == id);

    private StackPanel Build(CardSetView set)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 5) };
        var header = new DockPanel { Margin = new Thickness(1, 0, 0, 1) };
        var icon = new PixelImage { Sprite = set.Completed is null ? set.Icon : "check", Margin = new Thickness(0, 0, 3, 0) };
        var count = new PixelText { Text = $"{set.OpenCount}/{set.Cards.Count}", VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(icon, Dock.Left);
        DockPanel.SetDock(count, Dock.Right);
        header.Children.Add(icon);
        header.Children.Add(count);
        header.Children.Add(new PixelText
        {
            Text = set.Title.ToUpper(System.Globalization.CultureInfo.CurrentCulture),
            FontRole = PixelFontRole.Title,
            Foreground = PixelAssets.Current.Brush(set.Completed is null ? "gold" : "green"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(header);
        if (RewardText(set) is { } reward)
        {
            panel.Children.Add(new PixelText { Text = reward, Wrap = true, Foreground = PixelAssets.Current.Brush("mist"), Margin = new Thickness(1, 0, 0, 2) });
        }

        var tiles = new WrapPanel();
        foreach (var card in set.Cards)
        {
            tiles.Children.Add(Tile(card));
        }

        panel.Children.Add(tiles);
        return panel;
    }

    private string? RewardText(CardSetView set)
    {
        if (set.Completed is not null)
        {
            return _texts.Get("cards.set.done");
        }

        if (set.Reward <= 0 && set.Cosmetic is null)
        {
            return null;
        }

        var reward = set.Cosmetic is { } cosmetic
            ? _texts.Get("cards.set.rewardCosmetic", CoinFormat.Short(set.Reward), _texts.Get($"cosmetics.{cosmetic}.title"))
            : _texts.Get("cards.set.reward", CoinFormat.Short(set.Reward));
        return set.Cards.Any(card => card is { IsOpen: false, Obtainable: false }) ? $"{reward} {_texts.Get("cards.set.blocked")}" : reward;
    }

    private PixelFrame Tile(CardView card)
    {
        var content = new Grid { Children = { new PixelImage { Sprite = SpriteOf(card), Zoom = 2 } } };
        if (card is { IsOpen: false, Obtainable: false })
        {
            content.Children.Add(new PixelImage { Sprite = "lock", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom });
        }

        // Прозрачный фон ловит курсор и между точками картинки.
        content.Background = Brushes.Transparent;
        var tile = new PixelFrame { Sprite = card.IsOpen ? "panel" : "inset", Padding = new Thickness(2), Margin = new Thickness(0, 0, 1, 1), Child = content };
        tile.MouseEnter += (_, _) => Select(card.Id);
        AutomationProperties.SetAutomationId(tile, "cards.card:" + card.Id);
        _tiles[card.Id] = tile;
        return tile;
    }

    private void ShowDetails(CardView? card)
    {
        if (card is null)
        {
            _icon.Sprite = "quest";
            _title.Text = _texts.Get("cards.hint.title");
            _text.Text = _texts.Get("cards.hint.text");
            _state.Text = string.Empty;
            return;
        }

        _icon.Sprite = SpriteOf(card);
        if (card.Opened is { } opened)
        {
            _title.Text = card.Title;
            _text.Text = card.Text;
            _state.Text = _texts.Get("cards.opened", opened.LocalDateTime.ToString("dd.MM.yyyy", CultureInfo.CurrentCulture));
            _state.Foreground = PixelAssets.Current.Brush("green");
            return;
        }

        // Название выключенного нужно, чтобы найти его в меню и включить.
        _title.Text = card.Obtainable ? "???" : card.Title;
        _text.Text = _texts.Get(card.Id.StartsWith(CardCodes.EventPrefix, StringComparison.Ordinal) ? "cards.closed.event" : "cards.closed.hardship");
        _state.Text = card.Obtainable ? string.Empty : _texts.Get("cards.disabled");
        _state.Foreground = PixelAssets.Current.Brush("red");
    }

    private static string SpriteOf(CardView card)
    {
        var assets = PixelAssets.Current;
        var sprite = assets.Find(card.Icon) is null ? card.FallbackIcon : card.Icon;
        if (card.IsOpen)
        {
            return sprite;
        }

        var closed = sprite + SilhouetteSuffix;
        if (assets.Find(closed) is null)
        {
            assets.RegisterRecolored(closed, sprite, PaletteKeys.ToDictionary(key => key, _ => SilhouetteKey));
        }

        return closed;
    }
}
