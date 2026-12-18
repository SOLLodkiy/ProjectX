namespace ADHDWindows.Core.Locks;

/// <summary>
/// Механике нужно знать, смотрит ли игрок на эти сайты. Расширение сообщает только о сайтах из списка
/// <paramref name="Domains"/>, об остальных программа ничего не узнаёт. Пустой список выключает наблюдение.
/// </summary>
public sealed record SiteWatchRequested(IReadOnlyList<string> Domains);

/// <summary>Кому-то нужно состояние наблюдения. Его владелец отвечает <see cref="SiteWatchChanged"/>.</summary>
public sealed record SiteWatchStatusRequested;

/// <summary>
/// <paramref name="Available"/> — браузер с расширением подключён, и все подключённые умеют сообщать о сайтах.
/// <paramref name="OnScreen"/> — сайты из списка, открытые в выбранной вкладке окна браузера, которое в фокусе.
/// Приходит не в потоке интерфейса.
/// </summary>
public sealed record SiteWatchChanged(bool Available, IReadOnlyList<string> OnScreen);
