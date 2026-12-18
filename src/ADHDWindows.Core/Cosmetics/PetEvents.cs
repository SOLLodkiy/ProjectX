namespace ADHDWindows.Core.Cosmetics;

/// <summary>Где живёт питомец.</summary>
public enum PetPlace
{
    /// <summary>Рядом с HUD, а если HUD скрыт — над панелью задач.</summary>
    Hud,

    /// <summary>Над панелью задач.</summary>
    Taskbar,
}

/// <summary>Настроение питомца — какая анимация играет.</summary>
public enum PetMood
{
    Idle,
    Happy,
    Eat,
    Sleep,
}

/// <summary>
/// Состояние питомца. <paramref name="Species"/> — код надетого вида (косметика места Pet), null — питомца нет.
/// <paramref name="Food"/> — очки роста: порции еды и время вместе, <paramref name="NextLevelFood"/> — сколько нужно
/// для следующего уровня, null — уровень максимальный. <paramref name="FeedPrice"/> — цена одной порции.
/// <paramref name="Age"/> — код возраста, <paramref name="Character"/> — код характера: тексты <c>pet.age.*</c> и
/// <c>pet.character.*</c>. <paramref name="GrowthHours"/> — сколько часов вместе дают очко роста.
/// </summary>
public sealed record PetState(
    string? Species,
    bool Enabled,
    PetPlace Place,
    int Level,
    int MaxLevel,
    long Food,
    long? NextLevelFood,
    long FeedPrice,
    PetMood Mood,
    string Age,
    string Character,
    double GrowthHours);

public sealed record PetRequested;

public sealed record PetChanged(PetState State);

/// <summary>Покормить питомца: списывает цену порции.</summary>
public sealed record PetFeedRequested;

/// <summary>Питомца покормили. <paramref name="Grew"/> — он вырос до уровня <paramref name="Level"/>.</summary>
public sealed record PetFed(string Species, long Price, int Level, bool Grew);

/// <summary>
/// Питомец вырос от еды или от времени вместе. <paramref name="Age"/> — новый возраст, null — возраст прежний.
/// </summary>
public sealed record PetGrew(string Species, int Level, string? Age);

/// <summary>Характер питомца сменился. <paramref name="Character"/> — код, <c>none</c> — характера больше нет.</summary>
public sealed record PetCharacterChanged(string Species, string Character);

/// <summary>
/// Питомец отдал находки вернувшемуся игроку. Они уже выданы, <paramref name="Items"/> — готовые строки для показа.
/// </summary>
public sealed record PetFound(string Species, TimeSpan Absence, IReadOnlyList<string> Items);

/// <summary>Режим разработчика: питомец отдаёт находки так, будто игрока не было <paramref name="Absence"/>.</summary>
public sealed record PetFindTestRequested(TimeSpan Absence);

/// <summary>Покормить не удалось: не хватает монеток, питомца нет или он выключен.</summary>
public sealed record PetFeedDenied(string Reason);

/// <summary>Показывать ли питомца и где.</summary>
public sealed record PetSettingsRequested(bool Enabled, PetPlace Place);

/// <summary>Питомец отреагировал на событие: радуется, ест, уснул.</summary>
public sealed record PetReacted(PetMood Mood, string Reason);
