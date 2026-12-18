using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using ADHDWindows.Core.Data;

namespace ADHDWindows.App.Design;

/// <summary>
/// Подтверждение необратимого действия. Кнопка включается через несколько секунд: случайный двойной клик или Enter
/// ничего не сотрёт. Подписи берутся из текстов <c>prefix.title</c>, <c>prefix.confirm</c>, <c>prefix.wait</c> и <c>prefix.cancel</c>.
/// </summary>
internal abstract class ConfirmWindow : PixelWindow
{
    public const int DelaySeconds = 3;

    private readonly TextCatalog _texts;
    private readonly string _prefix;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int _left = DelaySeconds;

    protected ConfirmWindow(TextCatalog texts, string prefix, string icon, PixelButtonKind kind, string text)
    {
        _texts = texts;
        _prefix = prefix;
        Title = texts.Get($"{prefix}.title");
        IconSprite = icon;
        ShowInTaskbar = false;

        var layout = new StackPanel { Width = 220 };
        layout.Children.Add(new PixelText { Text = text, Wrap = true, Margin = new Thickness(0, 0, 0, 6) });

        var buttons = new DockPanel { LastChildFill = false };
        Confirm = new PixelButton { Kind = kind, IsEnabled = false, Focusable = false };
        Confirm.Click += (_, _) =>
        {
            DialogResult = true;
            Close();
        };
        AutomationProperties.SetAutomationId(Confirm, $"{prefix}.confirm");
        DockPanel.SetDock(Confirm, Dock.Right);

        var cancel = new PixelButton { Content = texts.Get($"{prefix}.cancel"), IsCancel = true, IsDefault = true, Margin = new Thickness(0, 0, 3, 0) };
        cancel.Click += (_, _) => Close();
        DockPanel.SetDock(cancel, Dock.Right);
        buttons.Children.Add(Confirm);
        buttons.Children.Add(cancel);
        layout.Children.Add(buttons);

        TextElement.SetForeground(layout, PixelAssets.Current.Brush("text"));
        Content = layout;

        ShowCountdown();
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public PixelButton Confirm { get; }

    /// <summary>Секунда ожидания, для проверок вызывается напрямую.</summary>
    internal void Tick()
    {
        _left = Math.Max(0, _left - 1);
        ShowCountdown();
        if (_left == 0)
        {
            _timer.Stop();
        }
    }

    private void ShowCountdown()
    {
        Confirm.IsEnabled = _left == 0;
        Confirm.Content = _left == 0 ? _texts.Get($"{_prefix}.confirm") : _texts.Get($"{_prefix}.wait", _left);
    }
}
