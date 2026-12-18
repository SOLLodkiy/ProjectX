using System.Text.Json;
using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Modules.Cards;

/// <summary>
/// Набор из data/cards. Название лежит в тексте <c>cards.set.{Id}</c>. <paramref name="Cards"/> — коды карточек
/// <c>hardship:код</c> и <c>event:код</c>.
/// </summary>
public sealed record CardSet(string Id, string Icon, long Reward, IReadOnlyList<string> Cards, string? Cosmetic = null)
{
    public const string DataPrefix = "cards/";

    /// <summary>Читает наборы из всех файлов data/cards. Неверная запись пропускается и не мешает остальным.</summary>
    public static IReadOnlyList<CardSet> Load(GameData data, ILog log)
    {
        var sets = new List<CardSet>();
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in data.Keys.Where(key => key.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            if (!data.TryGet<JsonElement>(key, out var root)
                || root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("sets", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                log.Warn($"Файл {key} пропущен: нет массива sets");
                continue;
            }

            foreach (var element in list.EnumerateArray())
            {
                CardSet? set = null;
                try
                {
                    set = element.Deserialize<CardSet>(JsonSerializerOptions.Web);
                }
                catch (JsonException)
                {
                    // Сообщение одно на все ошибки.
                }

                if (set is null || string.IsNullOrWhiteSpace(set.Id) || string.IsNullOrWhiteSpace(set.Icon)
                    || set.Reward < 0 || set.Cards is not { Count: > 0 } || set.Id == CardAlbum.OtherSet || sets.Any(item => item.Id == set.Id))
                {
                    log.Warn($"Набор {set?.Id ?? "?"} из {key} пропущен: неверная запись или занятый код");
                    continue;
                }

                // Карточка состоит в одном наборе, иначе одно усложнение двигало бы два набора сразу.
                var cards = new List<string>();
                foreach (var card in set.Cards)
                {
                    if ((card.StartsWith(CardCodes.HardshipPrefix, StringComparison.Ordinal) || card.StartsWith(CardCodes.EventPrefix, StringComparison.Ordinal))
                        && taken.Add(card))
                    {
                        cards.Add(card);
                    }
                    else
                    {
                        log.Warn($"Карточка {card} в наборе {set.Id} пропущена: неверный код или уже есть в другом наборе");
                    }
                }

                sets.Add(set with { Cards = cards });
            }
        }

        return sets;
    }
}
