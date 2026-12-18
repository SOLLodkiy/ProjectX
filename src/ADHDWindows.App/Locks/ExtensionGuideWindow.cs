using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using ADHDWindows.App.Design;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Locks;
using ADHDWindows.Platform;

namespace ADHDWindows.App.Locks;

/// <summary>
/// Шаги подключения расширения. Браузеры не дают программам ставить расширения мимо своих магазинов, поэтому окно
/// берёт на себя всё остальное: копирует адрес и папку и само видит, что расширение заработало.
/// </summary>
internal sealed class ExtensionGuideWindow : PixelWindow
{
    private const int ContentWidth = 250;
    private const int NumberWidth = 14;
    private const int ScreenMargin = 16;
    private const string FirefoxId = "firefox";

    private readonly TextCatalog _texts;
    private readonly Action<string> _copy;
    private readonly StackPanel _steps = new();
    private readonly PixelImage _statusIcon = new() { Sprite = "clock", VerticalAlignment = VerticalAlignment.Center };
    private readonly PixelText _status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };

    /// <param name="extensionFolder">Папка browser-extension рядом с программой.</param>
    /// <param name="copy">Кладёт текст в буфер обмена. Проверки подменяют его, чтобы не трогать буфер пользователя.</param>
    public ExtensionGuideWindow(TextCatalog texts, ExtensionSetupStarted setup, string extensionFolder, Action<string>? copy = null)
    {
        _texts = texts;
        _copy = copy ?? CopyToClipboard;
        BrowserId = setup.BrowserId;
        Title = texts.Get("extension.guide.title");
        IconSprite = "unlock";
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        SourceInitialized += (_, _) => WindowTraits.MakeNonActivating(new WindowInteropHelper(this).Handle);
        Loaded += (_, _) => MoveToCorner();

        var layout = new StackPanel { Width = ContentWidth };
        layout.Children.Add(new PixelText { Text = setup.BrowserName, Margin = new Thickness(0, 0, 0, 4), Foreground = PixelAssets.Current.Brush("gold") });
        layout.Children.Add(_steps);
        AddStep("extension.guide.address", "extension.guide.copyAddress", setup.ExtensionsPage);
        if (setup.Kind == ExtensionProblemKind.Incognito)
        {
            AddStep("extension.guide.incognito");
        }
        else if (BrowserId == FirefoxId)
        {
            AddStep("extension.guide.loadFirefox", "extension.guide.copyFile", Path.Combine(extensionFolder, "firefox", "manifest.json"));
            layout.Children.Add(new PixelText
            {
                Text = texts.Get("extension.guide.firefox"),
                Wrap = true,
                Foreground = PixelAssets.Current.Brush("mist"),
                Margin = new Thickness(0, 4, 0, 0),
            });
        }
        else
        {
            AddStep("extension.guide.developer");
            AddStep("extension.guide.load", "extension.guide.copyFolder", Path.Combine(extensionFolder, "chromium"));
        }

        var footer = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var close = new PixelButton { Content = texts.Get("extension.guide.close"), Focusable = false };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        _status.Text = texts.Get("extension.guide.waiting");
        var status = new StackPanel { Orientation = Orientation.Horizontal };
        status.Children.Add(_statusIcon);
        status.Children.Add(_status);
        footer.Children.Add(close);
        footer.Children.Add(status);
        layout.Children.Add(footer);

        TextElement.SetForeground(layout, PixelAssets.Current.Brush("text"));
        Content = layout;
        _copy(setup.ExtensionsPage);
    }

    public string BrowserId { get; }

    public void ShowConnected()
    {
        _statusIcon.Sprite = "check";
        _status.Text = _texts.Get("extension.guide.connected");
        _status.Foreground = PixelAssets.Current.Brush("green");
    }

    private void AddStep(string textKey, string? buttonKey = null, string? value = null)
    {
        var row = new DockPanel();
        row.Children.Add(new PixelText
        {
            Text = $"{_steps.Children.Count + 1}",
            Width = NumberWidth,
            Foreground = PixelAssets.Current.Brush("gold"),
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (buttonKey is not null)
        {
            var button = new PixelButton { Content = _texts.Get(buttonKey), Focusable = false, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(button, buttonKey);
            button.Click += (_, _) =>
            {
                _copy(value!);
                _status.Text = _texts.Get("extension.guide.copied");
            };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }

        row.Children.Add(new PixelText
        {
            Text = _texts.Get(textKey),
            Wrap = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 4, 0),
        });
        _steps.Children.Add(new PixelFrame { Sprite = "inset", Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 2), Child = row });
    }

    /// <summary>В углу окно не закрывает страницу расширений.</summary>
    private void MoveToCorner()
    {
        if (TestScreen.Corner() is null)
        {
            Left = SystemParameters.WorkArea.Right - ActualWidth - ScreenMargin;
            Top = SystemParameters.WorkArea.Bottom - ActualHeight - ScreenMargin;
        }
    }

    private static void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException)
        {
            // Буфер занят другой программой. Кнопку можно нажать ещё раз.
        }
    }
}
