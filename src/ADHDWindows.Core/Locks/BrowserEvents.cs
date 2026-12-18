namespace ADHDWindows.Core.Locks;

/// <summary>Почему браузер нельзя оставить открытым.</summary>
public enum ExtensionProblemKind
{
    /// <summary>Расширение ADHDWindows не установлено или выключено.</summary>
    Missing,

    /// <summary>Расширению не разрешено работать в окнах инкогнито, а такое окно открыто.</summary>
    Incognito,
}

/// <summary>Браузер, который сворачивается, пока не включено расширение.</summary>
public sealed record ExtensionProblem(string BrowserId, string BrowserName, ExtensionProblemKind Kind);

/// <summary>Изменился список браузеров с проблемой. Пустой список — всё в порядке.</summary>
public sealed record ExtensionProblemsChanged(IReadOnlyList<ExtensionProblem> Problems);

/// <summary>Нужно показать экран с просьбой включить расширение.</summary>
public sealed record ExtensionScreenRequested;

/// <summary>Игрок подключает расширение: браузер нужно показать и на время перестать сворачивать.</summary>
public sealed record ExtensionPageRequested(string BrowserId);

/// <summary>Браузер показан и ждёт подключения расширения: пора показать шаги.</summary>
/// <param name="ExtensionsPage">Адрес страницы расширений в этом браузере.</param>
public sealed record ExtensionSetupStarted(string BrowserId, string BrowserName, string ExtensionsPage, ExtensionProblemKind Kind);

/// <summary>Расширение браузера, которое подключал игрок, вышло на связь.</summary>
public sealed record ExtensionConnected(string BrowserId);
