using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;

namespace ADHDWindows.App.Hud;

/// <summary>Содержимое мини-панели HUD.</summary>
public sealed class HudPanel : PixelFrame
{
    public const int PanelWidth = 184;

    private readonly TextCatalog _texts;
    private readonly PixelText _balance;
    private readonly PixelText _rate;
    private readonly PixelText _hardship;
    private readonly PixelText _quest;
    private readonly PixelText _booster;
    private readonly PixelText _bet;
    private readonly UIElement _betRow;

    public HudPanel(TextCatalog texts)
    {
        _texts = texts;
        Sprite = "panel";
        Padding = new Thickness(6);
        Width = PanelWidth;

        var rows = new StackPanel();
        var money = AddCard(rows);
        _balance = AddRow(money, "coin", "hud.balance");
        _balance.Foreground = PixelAssets.Current.Brush("gold");
        _rate = AddRow(money, "chart", "hud.rate");
        var status = AddCard(rows);
        _hardship = AddTextRow(status, "warning", "hud.hardship");
        _quest = AddTextRow(status, "quest", "hud.quest");
        _booster = AddTextRow(status, "star", "hud.booster");
        _bet = AddTextRow(status, "dice", "hud.bet");
        _betRow = status.Children[^1];
        _betRow.Visibility = Visibility.Collapsed;

        var buttons = new UniformGrid { Columns = 2, Margin = new Thickness(-1, 0, -1, -1) };
        Shop = AddButton(buttons, "shop", "hud.shop");
        Quests = AddButton(buttons, "quest", "hud.quests");
        Bets = AddButton(buttons, "dice", "hud.bets");
        Cards = AddButton(buttons, "book", "hud.cards");
        Progress = AddButton(buttons, "crown", "hud.progress");
        Logs = AddButton(buttons, "chart", "hud.logs");
        rows.Children.Add(buttons);
        Child = rows;
    }

    /// <summary>Открывает окно магазина, подключается через <see cref="HudWindow.ConnectShop"/>.</summary>
    public PixelButton Shop { get; }

    /// <summary>Открывает окно логов, подключается через <see cref="HudWindow.ConnectLogs"/>.</summary>
    public PixelButton Logs { get; }

    /// <summary>Открывает окно заданий, подключается через <see cref="HudWindow.ConnectQuests"/>.</summary>
    public PixelButton Quests { get; }

    /// <summary>Открывает окно прогресса, подключается через <see cref="HudWindow.ConnectProgress"/>.</summary>
    public PixelButton Progress { get; }

    /// <summary>Открывает окно пари, подключается через <see cref="HudWindow.ConnectBets"/>.</summary>
    public PixelButton Bets { get; }

    /// <summary>Открывает карточки, подключается через <see cref="HudWindow.ConnectCards"/>.</summary>
    public PixelButton Cards { get; }

    public void Show(long balance, long perMinute, string? hardship, string? quest, string? booster = null, string? bet = null)
    {
        _betRow.Visibility = bet is null ? Visibility.Collapsed : Visibility.Visible;
        _bet.Text = bet ?? string.Empty;
        _booster.Text = booster ?? _texts.Get("hud.none");
        _balance.Text = balance.ToString(CultureInfo.InvariantCulture);
        _rate.Text = CoinFormat.Gain(perMinute);
        _hardship.Text = hardship ?? _texts.Get("hud.none");
        _quest.Text = quest ?? _texts.Get("hud.none");
    }

    /// <summary>Утопленная карточка, в которой лежат строки одной темы.</summary>
    private static StackPanel AddCard(StackPanel rows)
    {
        var card = new StackPanel();
        rows.Children.Add(new PixelFrame { Sprite = "inset", Padding = new Thickness(5, 4, 5, 3), Margin = new Thickness(0, 0, 0, 3), Child = card });
        return card;
    }

    private PixelButton AddButton(UniformGrid grid, string icon, string key)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new PixelImage { Sprite = icon, Margin = new Thickness(0, 0, 3, 0) });
        content.Children.Add(new PixelText { Text = _texts.Get(key), VerticalAlignment = VerticalAlignment.Center });
        var button = new PixelButton
        {
            Content = content,
            Padding = new Thickness(4, 2, 5, 4),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsEnabled = false,
            Margin = new Thickness(1),
        };
        grid.Children.Add(button);
        return button;
    }

    /// <summary>Строка с числом: подпись слева, значение справа.</summary>
    private PixelText AddRow(StackPanel rows, string icon, string label)
    {
        var row = StartRow(rows, icon);
        var name = Label(label);
        DockPanel.SetDock(name, Dock.Left);
        row.Children.Add(name);

        var value = new PixelText { TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(value);
        return value;
    }

    /// <summary>Строка с названием: значение идёт под подписью, потому что может быть длинным.</summary>
    private PixelText AddTextRow(StackPanel rows, string icon, string label)
    {
        var row = StartRow(rows, icon);
        var value = new PixelText { Wrap = true };
        row.Children.Add(new StackPanel { Children = { Label(label), value } });
        return value;
    }

    private static DockPanel StartRow(StackPanel rows, string icon)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2), LastChildFill = true };
        var image = new PixelImage { Sprite = icon, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(image, Dock.Left);
        row.Children.Add(image);
        rows.Children.Add(row);
        return row;
    }

    private PixelText Label(string key) => new()
    {
        Text = _texts.Get(key),
        Foreground = PixelAssets.Current.Brush("mist"),
        VerticalAlignment = VerticalAlignment.Center,
    };
}
