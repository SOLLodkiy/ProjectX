using ADHDWindows.Core.Data;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Modules.Prestige;

/// <summary>Числа престижа из data/prestige/rules.json.</summary>
/// <param name="Threshold">Сколько нужно заработать за первый круг.</param>
/// <param name="Growth">Во сколько раз дорожает каждый следующий престиж.</param>
/// <param name="Stars">Звёзд за порог первого круга.</param>
/// <param name="StarsStep">На столько звёзд больше за порог каждого следующего круга.</param>
/// <param name="OverPower">Степень для заработка сверх порога: при 0.5 вчетверо больший заработок даёт вдвое больше звёзд.</param>
/// <param name="BonusPercent">Вечный бонус за звезду в процентах ко всему доходу.</param>
public sealed record PrestigeRules(
    long Threshold = 150_000,
    double Growth = 2,
    int Stars = 5,
    int StarsStep = 2,
    double OverPower = 0.5,
    decimal BonusPercent = 5)
{
    public const string DataKey = "prestige/rules";

    private const long MaxStars = 1_000_000_000;

    public static PrestigeRules Load(GameData data, ILog log)
    {
        if (!data.TryGet<PrestigeRules>(DataKey, out var rules) || rules is null)
        {
            log.Warn($"Нет данных {DataKey}, взяты числа по умолчанию");
            return new PrestigeRules();
        }

        if (rules.Threshold < 1 || rules.Growth < 1 || rules.Stars < 1 || rules.StarsStep < 0 || rules.OverPower is < 0 or > 1 || rules.BonusPercent < 0)
        {
            log.Error($"Неверные числа в {DataKey}, взяты числа по умолчанию");
            return new PrestigeRules();
        }

        return rules;
    }

    /// <summary>Порог круга после <paramref name="count"/> престижей.</summary>
    public long ThresholdAt(int count)
    {
        var value = Threshold * Math.Pow(Growth, count);
        return value >= long.MaxValue ? long.MaxValue : (long)Math.Round(value);
    }

    /// <summary>Сколько звёзд даст престиж при заработке <paramref name="earned"/> за круг. До порога — ноль.</summary>
    public long StarsFor(int count, long earned)
    {
        var threshold = ThresholdAt(count);
        if (earned < threshold)
        {
            return 0;
        }

        // Крошечная добавка гасит погрешность степени: ровно вчетверо больше — ровно вдвое, а не на звезду меньше.
        var stars = (Stars + ((double)StarsStep * count)) * Math.Pow((double)earned / threshold, OverPower);
        return (long)Math.Min(MaxStars, Math.Floor(stars + 1e-9));
    }
}
