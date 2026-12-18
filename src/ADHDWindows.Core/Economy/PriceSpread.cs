using System.Text;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Core.Economy;

/// <summary>
/// Разброс цен (идея 013): базовая цена из данных сдвигается не больше чем на <paramref name="Percent"/> процентов.
/// Сдвиг зависит только от кода товара, поэтому одинаков у всех игроков и между запусками.
/// </summary>
public sealed record PriceSpread(decimal Percent)
{
    public const string DataKey = "economy/prices";

    /// <summary>Итоговая цена не делится на это число, чтобы не выглядеть ровной.</summary>
    public const int RoundStep = 5;

    private const decimal MaxPercent = 50;

    /// <summary>Цены как в данных.</summary>
    public static PriceSpread None { get; } = new(0m);

    public static PriceSpread Load(GameData data, ILog log)
    {
        if (!data.TryGet<PriceFile>(DataKey, out var file) || file is null)
        {
            log.Warn($"Нет данных {DataKey}, цены без разброса");
            return None;
        }

        if (file.SpreadPercent is < 0 or > MaxPercent)
        {
            log.Error($"Неверный разброс в {DataKey}: нужно от 0 до {MaxPercent} процентов, цены без разброса");
            return None;
        }

        return new PriceSpread(file.SpreadPercent);
    }

    /// <summary>Цена товара <paramref name="key"/>, например <c>site:youtube.com</c>.</summary>
    public long Apply(string key, long price)
    {
        ArgumentNullException.ThrowIfNull(key);

        // Цены у предела типа сдвигать некуда, их всё равно не накопить.
        if (Percent <= 0 || price <= 0 || price > long.MaxValue / 2)
        {
            return price;
        }

        var lowest = Math.Max(1, (long)Math.Ceiling(price * (1 - (Percent / 100))));
        var highest = (long)Math.Floor(price * (1 + (Percent / 100)));
        var hash = Hash(key);

        // Старшие биты дают сдвиг от −1 до 1, младшие — сколько монеток добавить к круглому числу.
        var shift = ((decimal)(hash >> 32) / uint.MaxValue * 2) - 1;
        var shifted = Math.Clamp((long)Math.Round(price * (1 + (shift * Percent / 100)), MidpointRounding.AwayFromZero), lowest, highest);
        if (shifted % RoundStep != 0)
        {
            return shifted;
        }

        var direction = shift < 0 ? -1 : 1;
        var step = 1 + (int)(hash % (RoundStep - 1));
        long[] candidates = [shifted + (direction * step), shifted + direction, shifted - direction];
        foreach (var candidate in candidates)
        {
            if (candidate >= lowest && candidate <= highest)
            {
                return candidate;
            }
        }

        // У цены в несколько монеток места для сдвига нет.
        return price;
    }

    /// <summary>FNV-1a с перемешиванием. string.GetHashCode не подходит: он меняется при каждом запуске.</summary>
    private static ulong Hash(string key)
    {
        var hash = 14695981039346656037UL;
        foreach (var value in Encoding.UTF8.GetBytes(key))
        {
            hash = unchecked((hash ^ value) * 1099511628211UL);
        }

        hash = unchecked((hash ^ (hash >> 33)) * 0xff51afd7ed558ccdUL);
        hash = unchecked((hash ^ (hash >> 33)) * 0xc4ceb9fe1a85ec53UL);
        return hash ^ (hash >> 33);
    }

    private sealed record PriceFile(decimal SpreadPercent);
}
