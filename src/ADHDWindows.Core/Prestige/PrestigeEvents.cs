namespace ADHDWindows.Core.Prestige;

/// <summary>
/// Состояние престижа. <paramref name="CycleEarned"/> — сколько заработано с прошлого престижа,
/// <paramref name="Threshold"/> — сколько нужно для следующего. <paramref name="Stars"/> — все полученные звёзды,
/// включая потраченные: вечный бонус <paramref name="BonusPercent"/> считается от них и от трат не уменьшается.
/// <paramref name="NextStars"/> — сколько звёзд даст престиж сейчас, 0 — порог не достигнут.
/// <paramref name="Blocked"/> — идёт пари: престиж ждёт его конца, потому что ставка уже списана.
/// </summary>
public sealed record PrestigeStatus(int Count, long CycleEarned, long Threshold, long Stars, decimal BonusPercent, long NextStars, bool Blocked = false)
{
    /// <summary>Порог взят.</summary>
    public bool IsReached => NextStars > 0;

    public bool IsAvailable => IsReached && !Blocked;

    /// <summary>Доля порога от 0 до 1.</summary>
    public double Share => Threshold <= 0 ? 1 : Math.Clamp((double)CycleEarned / Threshold, 0, 1);
}

/// <summary>Престиж изменился: заработаны монетки, получены звёзды или вырос бонус.</summary>
public sealed record PrestigeChanged(PrestigeStatus Status);

/// <summary>Кому-то нужно состояние престижа. Его владелец отвечает <see cref="PrestigeChanged"/>.</summary>
public sealed record PrestigeStatusRequested;

/// <summary>Игрок подтвердил престиж. До порога просьба ничего не меняет.</summary>
public sealed record PrestigeRequested;

/// <summary>Престиж номер <paramref name="Count"/> состоялся и уже записан на диск.</summary>
public sealed record PrestigeCompleted(int Count, long Stars, long TotalStars, decimal BonusPercent);

/// <summary>
/// Просьба к ядру начать новый круг. Ядро вызывает <paramref name="Apply"/>, ставит баланс <paramref name="StartBalance"/>
/// и рассылает <see cref="CycleReset"/>. Всё это попадает на диск одной записью: после сбоя в сохранении
/// либо старый круг целиком, либо новый целиком.
/// </summary>
public sealed record CycleResetRequested(long StartBalance, Action Apply);

/// <summary>
/// Начался новый круг, баланс уже сброшен. Модуль, который хранит сбрасываемое, обнуляет его и записывает
/// в своё хранилище прямо в обработчике, не откладывая в другой поток: иначе сброс не попадёт в общую запись.
/// </summary>
public sealed record CycleReset;
