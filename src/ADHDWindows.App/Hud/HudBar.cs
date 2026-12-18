using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Economy;

namespace ADHDWindows.App.Hud;

/// <summary>Полоска HUD: золотая оправа, в ней ручка, монетка и окошко с балансом.</summary>
public sealed class HudBar : PixelFrame
{
    public const int BarWidth = 92;
    public const int BarHeight = 26;

    /// <summary>Ширина левой части полоски, за которую она перетаскивается.</summary>
    public const int HandleWidth = 13;

    /// <summary>За сколько шагов счётчик докручивается до нового баланса.</summary>
    private const int RollSteps = 8;

    private static readonly TimeSpan RollInterval = TimeSpan.FromMilliseconds(40);

    private readonly PixelText _balance;
    private readonly PixelImage _coin;
    private readonly DispatcherTimer _roll;
    private long _shown;
    private long _target;
    private int _stepsLeft;

    public HudBar()
    {
        Sprite = "hud";
        Padding = new Thickness(6, 4, 6, 4);
        Width = BarWidth;
        Height = BarHeight;

        var row = new DockPanel { LastChildFill = true };
        var grip = new PixelImage { Sprite = "grip", Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(grip, Dock.Left);
        row.Children.Add(grip);

        _coin = new PixelImage { Sprite = "coin", Margin = new Thickness(0, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_coin, Dock.Left);
        row.Children.Add(_coin);

        _balance = new PixelText
        {
            FontRole = PixelFontRole.Title,
            Shadow = true,
            TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = PixelAssets.Current.Brush("gold"),
        };
        row.Children.Add(new PixelFrame { Sprite = "hud_well", Margin = new Thickness(0, 2, 0, 2), Child = _balance });
        Child = row;

        _roll = new DispatcherTimer(DispatcherPriority.Render) { Interval = RollInterval };
        _roll.Tick += (_, _) => Roll();
        Unloaded += (_, _) => _roll.Stop();
        Write(0);
    }

    /// <summary>Показывает баланс. На экране счётчик докручивается, а монетка подпрыгивает от начисления.</summary>
    public void ShowBalance(long balance)
    {
        if (balance == _target)
        {
            return;
        }

        var earned = balance > _target;
        _target = balance;
        if (!IsLoaded || !IsVisible)
        {
            _roll.Stop();
            Write(balance);
            return;
        }

        if (earned)
        {
            PixelAnimations.Hop(_coin);
        }

        _stepsLeft = RollSteps;
        _roll.Start();
        Roll();
    }

    /// <summary>Число на шаге докрутки: разница делится поровну на оставшиеся шаги, последний шаг точный.</summary>
    internal static long Next(long shown, long target, int stepsLeft) =>
        stepsLeft <= 1 ? target : (long)(shown + (((decimal)target - shown) / stepsLeft));

    private void Roll()
    {
        Write(Next(_shown, _target, _stepsLeft--));
        if (_shown == _target)
        {
            _roll.Stop();
        }
    }

    private void Write(long value)
    {
        _shown = value;
        _balance.Text = CoinFormat.Short(value);
    }
}
