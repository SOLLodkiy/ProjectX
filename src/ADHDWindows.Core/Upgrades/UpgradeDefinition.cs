using System.Globalization;
using System.Text.Json;
using ADHDWindows.Core.Economy;

namespace ADHDWindows.Core.Upgrades;

/// <summary>Чем платят за улучшение.</summary>
public enum UpgradeCurrency
{
    Coins,

    /// <summary>Звёзды престижа.</summary>
    Stars,
}

/// <summary>
/// Улучшение из data/upgrades. <paramref name="Effect"/> — код эффекта, который понимает какой-то модуль,
/// а <paramref name="Params"/> — его настройки. <paramref name="Requires"/> — уровни других улучшений, нужные для покупки.
/// Цена следующего уровня: <c>Price × Growth ^ текущий уровень</c>.
/// </summary>
public sealed record UpgradeDefinition(
    string Id,
    string Branch,
    string Name,
    string Description,
    string Icon,
    string Effect,
    IReadOnlyDictionary<string, JsonElement> Params,
    long Price,
    decimal Growth,
    int MaxLevel,
    IReadOnlyDictionary<string, int> Requires)
{
    /// <summary>В чём цена. Улучшения за звёзды престиж не сбрасывает.</summary>
    public UpgradeCurrency Currency { get; init; } = UpgradeCurrency.Coins;

    /// <summary>Разброс цен за монетки. Сдвиг общий для всех уровней, поэтому цена растёт так же, как в данных.</summary>
    public PriceSpread Spread { get; init; } = PriceSpread.None;

    /// <summary>Сколько всего стоят уровни с первого по <paramref name="level"/>.</summary>
    public long SpentAt(int level)
    {
        var total = 0L;
        for (var bought = 0; bought < level; bought++)
        {
            var price = PriceAt(bought);
            total = price > long.MaxValue - total ? long.MaxValue : total + price;
        }

        return total;
    }

    /// <summary>Цена покупки уровня <paramref name="level"/> + 1. Слишком большая цена упирается в предел типа.</summary>
    public long PriceAt(int level)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(level);
        try
        {
            decimal price = Price;
            for (var step = 0; step < level; step++)
            {
                price *= Growth;
                if (price >= long.MaxValue)
                {
                    return long.MaxValue;
                }
            }

            var rounded = (long)Math.Round(price, MidpointRounding.AwayFromZero);

            // Звёзд единицы: сдвиг либо ничего не изменит, либо удвоит цену.
            return Currency == UpgradeCurrency.Coins ? Spread.Apply($"upgrade:{Id}", rounded) : rounded;
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }

    /// <summary>Числовой параметр эффекта. Отсутствующий или нечисловой параметр даёт <paramref name="fallback"/>.</summary>
    public decimal Number(string name, decimal fallback = 0) =>
        Params.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
            ? number
            : fallback;

    /// <summary>Строковый параметр или список строк. Одна строка возвращается списком из одного элемента.</summary>
    public IReadOnlyList<string> Strings(string name)
    {
        if (!Params.TryGetValue(name, out var value))
        {
            return [];
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => [value.GetString()!],
            JsonValueKind.Array => value.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .ToList(),
            _ => [],
        };
    }

    public string? Text(string name) => Strings(name) is [var single] ? single : null;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Id} ({Effect})");
}

/// <summary>Ветка магазина: один файл data/upgrades/*.json.</summary>
/// <param name="Group">Общий заголовок соседних вкладок, например «Доход».</param>
public sealed record UpgradeBranch(string Id, string Name, string Icon, int Order, IReadOnlyList<UpgradeDefinition> Upgrades, string? Group = null);
