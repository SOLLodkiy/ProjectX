using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Modules.Pet;

/// <summary>
/// Возраст питомца: с какого уровня начинается и сколько находок самое большее он приносит за одно отсутствие.
/// <see cref="Id"/> — ещё и приставка картинок в pets.json: <c>baby.idle</c>. Без таких картинок берутся обычные.
/// </summary>
public sealed record PetAge(string Id, int Level, int Finds);

public static class PetLootKinds
{
    public const string Coins = "coins";
    public const string Booster = "booster";
    public const string Cosmetic = "cosmetic";
}

/// <summary>Возможная находка: <c>coins</c>, <c>booster</c> или <c>cosmetic</c>. Поля те же, что у содержимого сундука.</summary>
public sealed record PetLoot(string Kind, double Weight, long Min = 0, long Max = 0, decimal Multiplier = 1, double Minutes = 0)
{
    internal bool IsValid() => Weight > 0 && Kind switch
    {
        PetLootKinds.Coins => Min > 0 && Max >= Min,
        PetLootKinds.Booster => Multiplier > 1 && Minutes > 0,
        PetLootKinds.Cosmetic => true,
        _ => false,
    };
}

/// <summary>
/// Находки за отсутствие. <see cref="AbsenceMinutes"/> — после скольких минут питомец находит первую, вторую и так далее.
/// </summary>
public sealed record PetFindRules(IReadOnlyList<double> AbsenceMinutes, IReadOnlyList<PetLoot> Loot);

/// <summary>
/// Характер. <see cref="Points"/> — сколько очков даёт единица каждой привычки: <c>music</c>, <c>video</c> и <c>game</c> —
/// час, <c>quests</c> — одно задание. <see cref="Loves"/> — любимое занятие: от него питомец пляшет (music, video, game)
/// или радуется дольше (quests). <see cref="Loot"/> — свои находки, null — обычные.
/// </summary>
public sealed record PetTrait(
    string Id,
    IReadOnlyDictionary<string, double> Points,
    string? Loves = null,
    double SleepFactor = 1,
    double WalkFactor = 1,
    double AnimationFactor = 1,
    double JoyFactor = 1,
    IReadOnlyList<PetLoot>? Loot = null);

/// <summary>
/// Как складывается характер: привычки за <see cref="WindowDays"/> последних дней. Он меняется не чаще раза
/// в <see cref="MinDays"/> дней, и новая привычка должна быть сильнее прежней в <see cref="Lead"/> раз.
/// Меньше <see cref="MinScore"/> очков — характера ещё нет.
/// </summary>
public sealed record PetCharacterRules(int WindowDays, int MinDays, double MinScore, double Lead, IReadOnlyList<PetTrait> Traits);

/// <summary>
/// Правила питомца из data/cosmetics/pet.json. <see cref="Levels"/> — сколько очков роста всего нужно для каждого уровня,
/// начиная с первого (0): очко даёт порция еды и каждые <see cref="GrowthHours"/> часов вместе с игроком.
/// <see cref="Scales"/> — увеличение картинки на каждом уровне: питомец растёт.
/// </summary>
public sealed record PetRules(
    long FeedPrice,
    IReadOnlyList<long> Levels,
    IReadOnlyList<int> Scales,
    double SleepMinutes,
    double HappySeconds,
    double EatSeconds,
    int Fps,
    double GrowthHours,
    IReadOnlyList<PetAge> Ages,
    PetFindRules Finds,
    PetCharacterRules Character)
{
    public const string DataKey = "cosmetics/pet";

    public static PetRules Default { get; } = new(
        25,
        [0, 3, 8, 15, 25, 40, 60, 90],
        [2, 3, 3, 3, 4, 4, 4, 5],
        3,
        4,
        3,
        4,
        4,
        [new PetAge("baby", 1, 1), new PetAge("teen", 3, 2), new PetAge("adult", 6, 3)],
        new PetFindRules([60, 240, 480], [new PetLoot(PetLootKinds.Coins, 1, 8, 20)]),
        new PetCharacterRules(14, 3, 3, 1.2, []));

    public int MaxLevel => Levels.Count;

    public static PetRules Load(GameData data, ILog log)
    {
        if (!data.TryGet<PetRules>(DataKey, out var rules) || rules is null)
        {
            log.Warn($"Нет правил питомца {DataKey}, действуют значения по умолчанию");
            return Default;
        }

        if (!rules.IsValid())
        {
            log.Warn($"Правила питомца {DataKey} неверны, действуют значения по умолчанию");
            return Default;
        }

        return rules with { FeedPrice = PriceSpread.Load(data, log).Apply("pet:feed", rules.FeedPrice) };
    }

    /// <summary>Уровень питомца, у которого <paramref name="food"/> очков роста: от 1 до <see cref="MaxLevel"/>.</summary>
    public int LevelFor(long food) => Math.Max(1, Levels.Count(threshold => threshold <= food));

    /// <summary>Сколько очков роста всего нужно для следующего уровня, null — уровень максимальный.</summary>
    public long? NextFor(long food)
    {
        var level = LevelFor(food);
        return level >= MaxLevel ? null : Levels[level];
    }

    public int ScaleFor(long food) => Scales[LevelFor(food) - 1];

    public PetAge AgeFor(long food)
    {
        var level = LevelFor(food);
        return Ages.Last(age => age.Level <= level);
    }

    private bool IsValid() =>
        FeedPrice > 0
        && Levels is { Count: > 0 } && Levels[0] == 0 && Levels.Zip(Levels.Skip(1)).All(pair => pair.First < pair.Second)
        && Scales is not null && Scales.Count == Levels.Count && Scales.All(scale => scale is >= 1 and <= 6)
        && SleepMinutes > 0 && HappySeconds > 0 && EatSeconds > 0 && Fps > 0 && GrowthHours > 0
        && Ages is { Count: > 0 } && Ages[0].Level == 1 && Ages.Zip(Ages.Skip(1)).All(pair => pair.First.Level < pair.Second.Level)
        && Ages.All(age => !string.IsNullOrWhiteSpace(age.Id) && age.Finds >= 0)
        && Finds is { AbsenceMinutes.Count: > 0 } && Finds.AbsenceMinutes[0] > 0
        && Finds.AbsenceMinutes.Zip(Finds.AbsenceMinutes.Skip(1)).All(pair => pair.First < pair.Second)
        && IsValid(Finds.Loot)
        && Character is { WindowDays: > 0, MinDays: >= 0, MinScore: > 0, Lead: >= 1, Traits: not null }
        && Character.Traits.Select(trait => trait.Id).Distinct().Count() == Character.Traits.Count
        && Character.Traits.All(trait => !string.IsNullOrWhiteSpace(trait.Id) && trait.Id != PetCharacter.None
            && trait.Points is { Count: > 0 } && trait.Points.Values.All(points => points > 0)
            && trait is { SleepFactor: > 0, WalkFactor: > 0, AnimationFactor: > 0, JoyFactor: > 0 }
            && (trait.Loot is null || IsValid(trait.Loot)));

    private static bool IsValid(IReadOnlyList<PetLoot>? loot) => loot is { Count: > 0 } && loot.All(item => item.IsValid());
}
