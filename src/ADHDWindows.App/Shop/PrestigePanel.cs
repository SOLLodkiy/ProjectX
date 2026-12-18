using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Prestige;

namespace ADHDWindows.App.Shop;

/// <summary>Верх вкладки звёзд: сколько осталось до престижа, что он даст сейчас и кнопка.</summary>
internal sealed class PrestigePanel : PixelFrame
{
    private readonly TextCatalog _texts;
    private readonly PixelText _cycle = new() { Wrap = true };
    private readonly PixelMeter _meter = new() { Margin = new Thickness(0, 2, 0, 3) };
    private readonly PixelText _gain = new() { Wrap = true };
    private readonly PixelText _bonus = new() { Wrap = true, Margin = new Thickness(0, 2, 0, 0) };

    public PrestigePanel(TextCatalog texts, Action onPrestige)
    {
        _texts = texts;
        Sprite = "inset";
        Padding = new Thickness(4);
        Margin = new Thickness(0, 0, 0, 2);
        Visibility = Visibility.Collapsed;

        Button = new PixelButton
        {
            Content = texts.Get("prestige.button"),
            Kind = PixelButtonKind.Primary,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 0),
            Focusable = false,
            IsEnabled = false,
        };
        AutomationProperties.SetAutomationId(Button, "prestige.button");
        Button.Click += (_, _) => onPrestige();
        DockPanel.SetDock(Button, Dock.Right);

        _bonus.Foreground = PixelAssets.Current.Brush("mist");
        var text = new StackPanel();
        text.Children.Add(_cycle);
        text.Children.Add(_meter);
        text.Children.Add(_gain);
        text.Children.Add(_bonus);

        var row = new DockPanel();
        row.Children.Add(Button);
        row.Children.Add(text);
        Child = row;
    }

    public PixelButton Button { get; }

    public void Show(PrestigeStatus status)
    {
        Visibility = Visibility.Visible;
        _cycle.Text = _texts.Get("prestige.cycle", CoinFormat.Short(status.CycleEarned), CoinFormat.Short(status.Threshold));
        _meter.Share = status.Share;
        _gain.Text = status is { IsReached: true, Blocked: true } ? _texts.Get("prestige.blocked")
            : status.IsAvailable ? _texts.Get("prestige.ready", status.NextStars) : _texts.Get("prestige.locked");
        _gain.Foreground = PixelAssets.Current.Brush(status.IsAvailable ? "gold" : "mist");
        _bonus.Text = _texts.Get("prestige.bonus", status.BonusPercent.ToString("0.##", CultureInfo.CurrentCulture), status.Count);
        Button.IsEnabled = status.IsAvailable;
    }
}

/// <summary>Подтверждение престижа: что пропадёт, что останется и что игрок получит.</summary>
internal sealed class PrestigeWindow(TextCatalog texts, PrestigeStatus status)
    : ConfirmWindow(texts, "prestige", "star", PixelButtonKind.Primary, texts.Get("prestige.text", status.NextStars));
