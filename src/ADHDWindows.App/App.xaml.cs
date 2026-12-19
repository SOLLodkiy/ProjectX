using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ADHDWindows.App.Bets;
using ADHDWindows.App.Cards;
using ADHDWindows.App.Cosmetics;
using ADHDWindows.App.Design;
using ADHDWindows.App.Events;
using ADHDWindows.App.Hardships;
using ADHDWindows.App.Hud;
using ADHDWindows.App.Locks;
using ADHDWindows.App.Progress;
using ADHDWindows.App.Quests;
using ADHDWindows.App.Shop;
using ADHDWindows.App.Stats;
using ADHDWindows.App.Time;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Hosting;
using ADHDWindows.Core.Input;
using ADHDWindows.Core.Hud;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.Safety;
using ADHDWindows.Platform;

namespace ADHDWindows.App;

public partial class App : Application
{
    /// <summary>Столько ошибок интерфейса подряд означает, что окна уже не работают: программа закрывается с откатом.</summary>
    private const int MaxUiErrors = 10;

    private static readonly TimeSpan UiErrorWindow = TimeSpan.FromSeconds(30);

    private const string DeveloperGrantSource = "developer";
    private const int DeveloperGrant = 1000;

    /// <summary>Столько стоит первый престиж: иначе его пришлось бы ждать несколько дней.</summary>
    private const int DeveloperCycleGrant = 150_000;
    private const string ManualProbeToken = "tray";

    /// <summary>Настройка: сочетание клавиш окна «Логи».</summary>
    private const string StatsHotkeySetting = "stats/hotkey";
    private const string SkipHotkeySetting = "hardships/skipHotkey";

    private static readonly Hotkey DefaultStatsHotkey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 'L');
    private static readonly Hotkey DefaultSkipHotkey = new(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift, 'P');

    private FileLog? _log;
    private SingleInstanceGuard? _instanceGuard;
    private GameHost? _host;
    private WatchdogProcess? _watchdog;
    private NamedSignal? _emergencyStop;
    private NamedSignal? _hotkeyBusy;
    private NamedSignal? _quit;
    private GlobalHotkey? _fallbackHotkey;
    private readonly ErrorBurst _uiErrors = new(MaxUiErrors, UiErrorWindow);
    private Hotkey _hotkey = Hotkey.Default;
    private MouseHook? _mouseHook;
    private TrayIcon? _tray;
    private HudWindow? _hud;
    private LockScreen? _lockScreen;
    private ExtensionScreen? _extensionScreen;
    private PresenceScreen? _presenceScreen;
    private ShopScreen? _shopScreen;
    private StatsScreen? _statsScreen;
    private QuestScreen? _questScreen;
    private ProgressScreen? _progressScreen;
    private HardshipScreen? _hardshipScreen;
    private EventScreen? _eventScreen;
    private CosmeticsScreen? _cosmeticsScreen;
    private BetsScreen? _betsScreen;
    private CardsScreen? _cardsScreen;
    private GlobalHotkey? _statsHotkey;
    private GlobalHotkey? _skipHotkey;
    private ShowcaseWindow? _showcase;
    private bool _designReady;
    private bool _started;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var options = AppOptions.Parse(e.Args);
        var paths = AppPaths.ForCurrentUser(options.UserDir);
        var log = new FileLog(paths.LogsDir);
        _log = log;
        DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainException;
        TaskScheduler.UnobservedTaskException += OnTaskException;

        _instanceGuard = new SingleInstanceGuard(SingleInstanceGuard.NameFor(options.UserDir));
        if (!_instanceGuard.TryAcquire())
        {
            log.Info("Программа уже запущена, вторая копия закрывается");
            Shutdown();
            return;
        }

        log.Info($"Запуск, режим разработчика: {options.DeveloperMode}");
        _host = new GameHost(paths, options, log);
        _lockScreen = new LockScreen(_host.Events, _host.Economy, _host.Texts, () => _designReady, Dispatcher);
        _extensionScreen = new ExtensionScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher);
        _presenceScreen = new PresenceScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher);
        _shopScreen = new ShopScreen(_host.Events, _host.Economy, _host.Texts, () => _designReady, Dispatcher);
        _statsScreen = new StatsScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher, _host.ResetProgress, log);
        _questScreen = new QuestScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher);
        _progressScreen = new ProgressScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher);
        _hardshipScreen = new HardshipScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher, options.DeveloperMode);
        _eventScreen = new EventScreen(_host.Events, _host.Economy, _host.Texts, () => _designReady, Dispatcher, options.DeveloperMode);
        _cosmeticsScreen = new CosmeticsScreen(_host.Events, _host.Economy, _host.Texts, () => _designReady, Dispatcher);
        _betsScreen = new BetsScreen(_host.Events, _host.Economy, _host.Texts, () => _designReady, Dispatcher);
        _cardsScreen = new CardsScreen(_host.Events, _host.Texts, () => _designReady, Dispatcher);
        _host.Start(() => StartWatchdog(paths, log));
        _statsScreen.Request();
        _questScreen.Request();
        _progressScreen.Request();
        _hardshipScreen.Request();
        _eventScreen.Request();
        _cosmeticsScreen.Request();
        _betsScreen.Request();
        _cardsScreen.Request();
        _mouseHook = new MouseHook(_host.Events.Publish, log, _host.Events.Publish);
        var mouseHook = _mouseHook;
        _host.Events.Subscribe<MouseButtonsSwapped>(swap => mouseHook.Unswap = swap.Swapped);
        _mouseHook.Start();

        _designReady = InstallDesignSystem(paths, log);
        if (_designReady)
        {
            _cosmeticsScreen.ApplyLook();
        }

        var hudSettings = _designReady ? new HudSettings(_host.Settings) : null;
        _tray = new TrayIcon(
            _host.Texts,
            Path.Combine(paths.AssetsDir, "app.ico"),
            options.DeveloperMode,
            new TrayActions(
                hudSettings,
                _designReady ? OpenShowcase : null,
                () => _host.Economy.Earn(DeveloperGrantSource, DeveloperGrant),
                () => _host.Economy.Earn(DeveloperGrantSource, DeveloperCycleGrant),
                () => _host.Events.Publish(new RecoveryProbeRequested(ManualProbeToken)),
                () => _host.Events.Publish(new QuestsRefreshRequested()),
                () => _shopScreen.Open(),
                () => _questScreen.Open(),
                () => _progressScreen.Open(),
                () => _statsScreen.Open(),
                () => _lockScreen.OpenFromMenu(),
                () => Shutdown(),
                _hotkey.ToString(),
                _hardshipScreen.Fill,
                _eventScreen.Fill,
                () => _cosmeticsScreen.Open(),
                () => _betsScreen.Open(),
                () => _cardsScreen.Open(),
                options.DeveloperMode ? null : new Autostart(Environment.ProcessPath!)));

        if (hudSettings is not null)
        {
            _hud = new HudWindow(_host.Economy, _host.Events, _host.Texts, hudSettings, log);
            _hud.ConnectShop(_shopScreen.Open, () => _shopScreen.Available);
            _hud.ConnectLogs(_statsScreen.Open, () => _statsScreen.Available);
            _hud.ConnectQuests(_questScreen.Open, () => _questScreen.Available);
            _hud.ConnectProgress(_progressScreen.Open, () => _progressScreen.Available);
            _hud.ConnectBets(_betsScreen.Open, () => _betsScreen.Available);
            _hud.ConnectCards(_cardsScreen.Open, () => _cardsScreen.Available);
            _hud.Start();
        }

        StartHotkeys(log);
        _progressScreen.ShowPending();

        // Модуль мог заблокировать уже открытые программы раньше, чем загрузилась дизайн-система.
        _lockScreen.Open();
        _extensionScreen.Open();

        // Установщик просит закрыться перед обновлением и удалением.
        _quit = new NamedSignal(ScopedName.Quit(paths.InstallDir), () => Dispatcher.BeginInvoke(() => Shutdown()));

        _started = true;
        if (_designReady && options.OpenShowcase)
        {
            OpenShowcase();
        }

        if (options.RecoveryProbe is { } token)
        {
            _host.Events.Publish(new RecoveryProbeRequested(token));
        }

        if (options.Hardship is { } hardship)
        {
            // Модули усложнений отвечают из потока планировщика, поэтому запуск не задерживает интерфейс.
            Task.Run(() => _host.Events.Publish(new HardshipTestRequested(hardship == "random" ? null : hardship)));
        }

        if (double.TryParse(options.PetAway, System.Globalization.CultureInfo.InvariantCulture, out var away) && away is > 0 and < 100_000)
        {
            Task.Run(() => _host.Events.Publish(new ADHDWindows.Core.Cosmetics.PetFindTestRequested(TimeSpan.FromMinutes(away))));
        }

        if (options.Event is { } randomEvent)
        {
            var parts = randomEvent.Split(':', 2);
            Task.Run(() => _host.Events.Publish(new ADHDWindows.Core.RandomEvents.RandomEventTestRequested(
                parts[0] == "random" ? null : parts[0],
                parts.Length > 1 ? parts[1] : null)));
        }
    }

    /// <summary>Горячие клавиши окна «Логи» и пропуска усложнения.</summary>
    private void StartHotkeys(FileLog log)
    {
        _statsHotkey = StartHotkey(StatsHotkeySetting, DefaultStatsHotkey, "stats.hotkeyBusy", () => Dispatcher.BeginInvoke(() => _statsScreen?.Open()), log);
        _skipHotkey = StartHotkey(SkipHotkeySetting, DefaultSkipHotkey, "hardships.skipBusy", () => _hardshipScreen?.Skip(), log, _statsHotkey?.Hotkey);
        _hardshipScreen!.SkipHotkey = _skipHotkey?.Hotkey.ToString();
    }

    /// <summary>
    /// Подключает сочетание из настройки <paramref name="setting"/>. Занятое сочетание не мешает работе: то же самое
    /// есть в трее. Null — клавиша не подключена.
    /// </summary>
    private GlobalHotkey? StartHotkey(string setting, Hotkey fallback, string busyKey, Action action, FileLog log, Hotkey? taken = null)
    {
        var text = _host!.Settings.Get<string>(setting);
        if (!Hotkey.TryParse(text, out var hotkey))
        {
            if (text is not null)
            {
                log.Warn($"Неверное сочетание клавиш в настройке {setting}: {text}");
            }

            hotkey = fallback;
        }

        if (hotkey == _hotkey || hotkey == taken)
        {
            log.Warn($"Сочетание {hotkey} из настройки {setting} уже занято самой программой и не подключено");
            return null;
        }

        var listener = new GlobalHotkey(hotkey, action, log);
        if (listener.Start())
        {
            return listener;
        }

        log.Warn($"Сочетание {hotkey} из настройки {setting} занято");
        ShowSafetyWarning(busyKey, hotkey);
        listener.Dispose();
        return null;
    }

    private void StartWatchdog(AppPaths paths, FileLog log)
    {
        _hotkey = Hotkey.FromSettings(_host!.Settings, log);
        var session = _host.Recovery.Session;
        _emergencyStop = new NamedSignal(ScopedName.EmergencyStop(session), OnEmergencyStop);
        _hotkeyBusy = new NamedSignal(
            ScopedName.HotkeyBusy(session),
            () => ShowSafetyWarning("safety.hotkeyBusy", _hotkey));

        using var current = Process.GetCurrentProcess();
        _watchdog = new WatchdogProcess(
            paths.WatchdogPath,
            new WatchdogArguments(
                current.Id,
                current.StartTime.ToFileTimeUtc(),
                session,
                paths.InstallDir,
                paths.UserDir,
                _hotkey.ToString()),
            log,
            OnWatchdogLost);
        if (!_watchdog.Start())
        {
            OnWatchdogLost();
        }
    }

    /// <summary>
    /// Без сторожа аварийную клавишу держит сама программа: при зависании она не поможет, но усложнения и блокировки
    /// по-прежнему снимаются одним нажатием.
    /// </summary>
    private void OnWatchdogLost()
    {
        var fallback = new GlobalHotkey(_hotkey, OnEmergencyStop, _log!);
        if (fallback.Start())
        {
            _fallbackHotkey = fallback;
            _log!.Warn("Сторожевого процесса нет: аварийную клавишу слушает программа");
        }
        else
        {
            fallback.Dispose();
        }

        ShowSafetyWarning("safety.noWatchdog");
    }

    /// <summary>Вызывается вне потока интерфейса: он может быть занят. Если он завис, программу завершит сторож.</summary>
    private void OnEmergencyStop()
    {
        _log?.Warn("Аварийная остановка");
        _host?.Events.Publish(new EmergencyStopping());
        _host?.Save();
        Dispatcher.BeginInvoke(() => Shutdown());
    }

    private void ShowSafetyWarning(string key, params object[] args) => Dispatcher.BeginInvoke(() =>
    {
        if (_designReady)
        {
            ToastManager.Show(ToastKind.Danger, _host!.Texts.Get($"{key}.title"), _host.Texts.Get($"{key}.text", args));
        }
    });

    private bool InstallDesignSystem(AppPaths paths, FileLog log)
    {
        try
        {
            PixelAssets.Install(Resources, paths.AssetsDir, _host!.Texts);
            return true;
        }
        catch (Exception exception) when (exception is IOException or FormatException or UnauthorizedAccessException)
        {
            log.Error("Не удалось загрузить ресурсы интерфейса", exception);
            return false;
        }
    }

    private void OpenShowcase()
    {
        if (_showcase is null)
        {
            _showcase = new ShowcaseWindow();
            _showcase.Closed += (_, _) => _showcase = null;
            _showcase.Show();
        }

        _showcase.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mouseHook?.Dispose();
        _lockScreen?.Dispose();
        _extensionScreen?.Dispose();
        _presenceScreen?.Dispose();
        _shopScreen?.Dispose();
        _statsHotkey?.Dispose();
        _skipHotkey?.Dispose();
        _statsScreen?.Dispose();
        _questScreen?.Dispose();
        _progressScreen?.Dispose();
        _hardshipScreen?.Dispose();
        _eventScreen?.Dispose();
        _cosmeticsScreen?.Dispose();
        _betsScreen?.Dispose();
        _cardsScreen?.Dispose();
        _hud?.Dispose();
        _tray?.Dispose();
        _watchdog?.Dispose();
        _fallbackHotkey?.Dispose();
        _host?.Dispose();
        _emergencyStop?.Dispose();
        _hotkeyBusy?.Dispose();
        _quit?.Dispose();
        _instanceGuard?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Ошибка одного окна не должна закрывать всю программу. Во время запуска или при потоке ошибок она закрывается.</summary>
    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error("Необработанная ошибка в потоке интерфейса", e.Exception);
        if (_started && _uiErrors.Allow())
        {
            e.Handled = true;
        }
    }

    private void OnDomainException(object sender, UnhandledExceptionEventArgs e) =>
        _log?.Error("Необработанная ошибка", e.ExceptionObject as Exception);

    private void OnTaskException(object? sender, UnobservedTaskExceptionEventArgs e) =>
        _log?.Error("Необработанная ошибка в фоновой задаче", e.Exception);
}
