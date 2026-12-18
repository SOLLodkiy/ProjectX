using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Locks;

namespace ADHDWindows.App.Locks;

/// <summary>Связывает наблюдение за браузерами с окнами «Нужно расширение» и «Подключение расширения». Создаётся до запуска ядра, как экран покупки.</summary>
internal sealed class ExtensionScreen : IDisposable
{
    private readonly IEventBus _events;
    private readonly TextCatalog _texts;
    private readonly Func<bool> _designReady;
    private readonly Dispatcher _dispatcher;
    private readonly List<IDisposable> _subscriptions;
    private IReadOnlyList<ExtensionProblem> _problems = [];
    private ExtensionScreenWindow? _window;
    private ExtensionGuideWindow? _guide;

    public ExtensionScreen(IEventBus events, TextCatalog texts, Func<bool> designReady, Dispatcher dispatcher)
    {
        _events = events;
        _texts = texts;
        _designReady = designReady;
        _dispatcher = dispatcher;
        _subscriptions =
        [
            events.Subscribe<ExtensionProblemsChanged>(change => OnUi(() => Update(change.Problems))),
            events.Subscribe<ExtensionScreenRequested>(_ => OnUi(Open)),
            events.Subscribe<ExtensionSetupStarted>(setup => OnUi(() => ShowGuide(setup))),
            events.Subscribe<ExtensionConnected>(connected => OnUi(() => Connected(connected.BrowserId))),
        ];
    }

    public static string ExtensionFolder => Path.Combine(AppContext.BaseDirectory, "browser-extension");

    public void Open()
    {
        if (!_designReady() || _problems.Count == 0 || _window is not null)
        {
            return;
        }

        _window = new ExtensionScreenWindow(_texts, id => _events.Publish(new ExtensionPageRequested(id)), OpenFolder);
        _window.Closed += (_, _) => _window = null;
        _window.Update(_problems);
        _window.Show();
    }

    public void Dispose()
    {
        _subscriptions.ForEach(subscription => subscription.Dispose());
        _window?.Close();
        _guide?.Close();
    }

    private void ShowGuide(ExtensionSetupStarted setup)
    {
        _guide?.Close();
        _guide = new ExtensionGuideWindow(_texts, setup, ExtensionFolder);
        _guide.Closed += (_, _) => _guide = null;
        _guide.Show();
    }

    private void Connected(string browserId)
    {
        if (_guide?.BrowserId == browserId)
        {
            _guide.ShowConnected();
        }
    }

    private static void OpenFolder()
    {
        if (Directory.Exists(ExtensionFolder))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ExtensionFolder}\"") { UseShellExecute = false })?.Dispose();
        }
    }

    private void OnUi(Action action) => _dispatcher.BeginInvoke(action);

    private void Update(IReadOnlyList<ExtensionProblem> problems)
    {
        _problems = problems;
        if (problems.Count == 0)
        {
            _window?.Close();
        }
        else
        {
            _window?.Update(problems);
        }
    }
}
