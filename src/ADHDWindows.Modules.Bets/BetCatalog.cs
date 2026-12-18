using System.Text.Json;
using System.Text.Json.Serialization;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Modules.Bets;

/// <summary>Что проверяет пари.</summary>
public enum BetKind
{
    /// <summary>Не открывать купленный сайт <c>minutes</c> минут.</summary>
    Site,

    /// <summary>Не смотреть видео <c>minutes</c> минут.</summary>
    NoVideo,

    /// <summary>Не играть <c>minutes</c> минут.</summary>
    NoGames,

    /// <summary>Не тратить монетки <c>minutes</c> минут.</summary>
    NoSpend,

    /// <summary>Сделать <c>goal</c> кликов за <c>minutes</c> минут.</summary>
    Clicks,

    /// <summary>Заработать за <c>minutes</c> минут больше обычного: средний доход × <c>boost</c>, но не меньше <c>goal</c>.</summary>
    Earn,

    /// <summary>Выполнить <c>goal</c> заданий за <c>minutes</c> минут.</summary>
    Quests,

    /// <summary>Не упустить <c>goal</c> следующих случайных событий.</summary>
    Events,

    /// <summary>Пережить <c>goal</c> усложнений подряд, без пропусков.</summary>
    Hardships,
}

/// <summary>
/// Пари из data/bets. Название и описание лежат в текстах <c>bets.{Id}.title</c> и <c>bets.{Id}.text</c>,
/// в названии подставляются <c>{site}</c> и <c>{goal}</c>.
/// </summary>
public sealed record BetTemplate(
    string Id,
    BetKind Kind,
    BetTier Tier,
    decimal Multiplier,
    string Icon,
    double Goal = 0,
    double Minutes = 0,
    double Boost = 1)
{
    public double Seconds => Minutes * 60;
}

/// <summary>Читает пари и пределы ставки из data/bets. Неверная запись пропускается и не мешает остальным.</summary>
public sealed record BetCatalog(BetLimits Limits, IReadOnlyList<BetTemplate> Bets)
{
    public const string DataPrefix = "bets/";

    /// <summary>Пределы выигрыша из идеи 018.</summary>
    public const decimal MinMultiplier = 1.3m;
    public const decimal MaxMultiplier = 3m;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    public static BetCatalog Load(GameData data, ILog log)
    {
        var limits = new BetLimits();
        var bets = new Dictionary<string, BetTemplate>(StringComparer.Ordinal);
        foreach (var key in data.Keys.Where(key => key.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            if (!data.TryGet<JsonElement>(key, out var root) || root.ValueKind != JsonValueKind.Object)
            {
                log.Warn($"Файл {key} пропущен: ожидался объект");
                continue;
            }

            if (root.TryGetProperty("limits", out var limitsNode))
            {
                limits = ReadLimits(limitsNode, key, log) ?? limits;
            }

            if (!root.TryGetProperty("bets", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var element in list.EnumerateArray())
            {
                BetTemplate? bet = null;
                var problem = "неверный формат";
                try
                {
                    bet = element.Deserialize<BetTemplate>(Json);
                    problem = bet is null ? problem : Check(bet);
                }
                catch (JsonException exception)
                {
                    problem = exception.Message;
                }

                if (problem is not null)
                {
                    log.Warn($"Пари {bet?.Id ?? "?"} из {key} пропущено: {problem}");
                }
                else if (!bets.TryAdd(bet!.Id, bet))
                {
                    log.Warn($"Пари {bet.Id} из {key} пропущено: код уже занят");
                }
            }
        }

        return new BetCatalog(limits, [.. bets.Values]);
    }

    private static BetLimits? ReadLimits(JsonElement node, string key, ILog log)
    {
        try
        {
            if (node.Deserialize<BetLimits>(Json) is { Min: > 0, Percent: > 0 and <= 100 } limits && limits.Max >= limits.Min)
            {
                return limits;
            }
        }
        catch (JsonException)
        {
            // Сообщение одно на все ошибки.
        }

        log.Error($"Неверные пределы ставки в {key}, взяты прежние");
        return null;
    }

    /// <summary>Что не так с записью или null.</summary>
    internal static string? Check(BetTemplate bet)
    {
        if (string.IsNullOrWhiteSpace(bet.Id) || string.IsNullOrWhiteSpace(bet.Icon))
        {
            return "нет кода или значка";
        }

        if (bet.Multiplier is < MinMultiplier or > MaxMultiplier)
        {
            return $"выигрыш вне пределов {MinMultiplier}–{MaxMultiplier}";
        }

        var endless = bet.Kind is BetKind.Events or BetKind.Hardships;
        if (endless ? bet.Minutes != 0 : bet.Minutes is <= 0 or > 24 * 60)
        {
            return endless ? "у этого пари нет отсчёта" : "неверная длительность";
        }

        var counted = endless || bet.Kind is BetKind.Clicks or BetKind.Earn or BetKind.Quests;
        if (counted ? bet.Goal < 1 || !double.IsFinite(bet.Goal) : bet.Goal != 0)
        {
            return "неверная цель";
        }

        return bet.Boost is < 1 or > 10 ? "неверный множитель цели" : null;
    }
}
