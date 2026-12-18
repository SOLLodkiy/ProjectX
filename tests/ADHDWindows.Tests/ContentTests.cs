using System.Text.Json;
using System.Text.RegularExpressions;
using ADHDWindows.Core.Bets;
using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Bets;
using ADHDWindows.Modules.Cards;
using ADHDWindows.Modules.Clicks;
using ADHDWindows.Modules.Events;
using ADHDWindows.Modules.Events.Basic;
using ADHDWindows.Modules.Hardships;
using ADHDWindows.Modules.Locks;
using ADHDWindows.Modules.Locks.Games;
using ADHDWindows.Modules.Locks.Sites;
using ADHDWindows.Modules.Passive;
using ADHDWindows.Modules.Prestige;
using ADHDWindows.Modules.Progress;
using ADHDWindows.Modules.Quests;
using ADHDWindows.Modules.Time;

namespace ADHDWindows.Tests;

/// <summary>
/// Автоматическая проверка всего контента из data: объёмы, ссылки между записями и на файлы, дубликаты,
/// пропущенные спрайты и тексты. Новая запись с ошибкой роняет эти тесты, а не молча пропадает в программе.
/// </summary>
public sealed partial class ContentTests
{
    /// <summary>Источники дохода, которые существуют в программе: на них ссылаются улучшения и счётчики.</summary>
    private static readonly string[] Sources =
    [
        ClicksModule.IncomeSource, ClicksModule.RightSource, ClicksModule.MiddleSource, ClicksModule.WheelSource,
        PassiveIncome.TypingSource, PassiveIncome.PassiveSource, PassiveIncome.InterestSource,
        "video", "music", "game", QuestBoard.RewardSource, HardshipScheduler.BonusSource,
        EventSources.Event, EventSources.Chest, BetCodes.Source, CardCodes.Source,
    ];

    /// <summary>Эффекты улучшений и обязательные числовые параметры каждого.</summary>
    private static readonly Dictionary<string, string[]> Effects = new()
    {
        [UpgradeEffects.IncomeBonus] = ["amount"],
        [UpgradeEffects.IncomeMultiplier] = ["percent"],
        [ClicksModule.ButtonEffect] = [],
        [ClicksModule.WheelEffect] = ["per"],
        [ClickPerks.CriticalEffect] = ["percent", "multiplier"],
        [ClickPerks.CriticalPowerEffect] = ["amount"],
        [ClickPerks.ComboEffect] = ["percent", "after"],
        [TimeModule.CompletionBonusEffect] = ["percent"],
        [PassiveIncome.TypingEffect] = ["per"],
        [PassiveIncome.SessionEffect] = ["percent", "minutes"],
        [PassiveIncome.GeneratorEffect] = ["amount"],
        [PassiveIncome.InterestEffect] = ["percent", "cap"],
        [QuestBoard.SlotsEffect] = [],
        [QuestBoard.SpeedEffect] = ["percent"],
        [QuestBoard.RerollEffect] = ["count"],
        [HardshipScheduler.WarningEffect] = ["seconds"],
        [HardshipScheduler.DurationEffect] = ["percent"],
        [HardshipScheduler.ShieldEffect] = ["hours"],
        [SaleBook.DiscountEffect] = ["percent"],
        [SaleBook.CouponEffect] = ["percent"],
        [SaleBook.LuckyEffect] = ["percent"],
        [EventScheduler.WeightEffect] = ["percent"],
        [EventScheduler.SpeedEffect] = ["percent"],
        [CoinRainEvent.MagnetEffect] = ["percent"],
        [ChestOpener.LuckEffect] = ["percent"],
        [PrestigeTracker.StartEffect] = ["amount"],
        [PrestigeTracker.BonusEffect] = ["percent"],
    };

    private static readonly string Root = RepositoryRoot.Find();

    private readonly RecordingLog _log = new();
    private readonly GameData _data;
    private readonly TextCatalog _texts;

    public ContentTests()
    {
        _data = new GameData(Path.Combine(Root, "data"), _log);
        _data.Load();
        _texts = new TextCatalog(_data, "ru", _log);
        _texts.Use("ru");
    }

    [Fact]
    public void Content_reaches_the_promised_volume()
    {
        Assert.True(Upgrades().Count >= 40);
        Assert.True(QuestCatalog.Load(_data, _log).Count >= 100);
        Assert.True(ProgressCatalog.Load(_data, _log).Achievements.Count >= 100);
        Assert.True(SiteCatalog.Load(_data).Sites.Count >= 200);
        Assert.True(ProgramCatalog.Load(_data).Programs.Count >= 100);
        Assert.True(GameCatalog.Load(_data).Games.Count >= 90);
        AssertClean();
    }

    [Fact]
    public void Loaders_do_not_drop_a_single_record()
    {
        Assert.Equal(Count("upgrades/", "upgrades"), Upgrades().Count);
        Assert.Equal(Count("quests/", "templates"), QuestCatalog.Load(_data, _log).Count);
        var progress = ProgressCatalog.Load(_data, _log);
        Assert.Equal(Count("progress/achievements", "achievements"), progress.Achievements.Count);
        Assert.Equal(Count("progress/weekly", "goals"), progress.WeeklyGoals.Count);
        AssertClean();
    }

    [Fact]
    public void Upgrades_use_existing_effects_parameters_and_targets()
    {
        var events = EventRules.Load(_data, _log).Events.Keys.ToHashSet();
        foreach (var upgrade in Upgrades())
        {
            Assert.True(Effects.TryGetValue(upgrade.Effect, out var numbers), $"{upgrade.Id}: {upgrade.Effect}");
            Assert.All(numbers, name => Assert.True(upgrade.Number(name) > 0, $"{upgrade.Id}: {name}"));
            Assert.True(upgrade.Description.Length > 0, upgrade.Id);
            if (upgrade.Effect is UpgradeEffects.IncomeBonus or UpgradeEffects.IncomeMultiplier)
            {
                Assert.NotEmpty(upgrade.Strings("source"));
                Assert.All(upgrade.Strings("source"), source => Assert.Contains(source, Sources));
            }

            if (upgrade.Effect == EventScheduler.WeightEffect)
            {
                Assert.NotEmpty(upgrade.Strings("event"));
                Assert.All(upgrade.Strings("event"), id => Assert.Contains(id, events));
            }

            Assert.All(upgrade.Strings("kind"), kind => Assert.Contains(kind, new[] { "program", "game", "site" }));
            Assert.All(upgrade.Strings("button"), button => Assert.Contains(button, new[] { "right", "middle" }));
            Assert.All(upgrade.Strings("tier"), tier => Assert.Contains(tier, new[] { "easy", "medium", "hard" }));
            Assert.Equal(upgrade.Effect == QuestBoard.SlotsEffect, upgrade.Strings("tier").Count > 0);
        }

        // Все эффекты, которые умеет программа, действительно продаются.
        Assert.Empty(Effects.Keys.Except(Upgrades().Select(upgrade => upgrade.Effect)));
        AssertClean();
    }

    /// <summary>Требование к другому улучшению должно быть выполнимо: оно есть, уровень достижим, круга нет.</summary>
    [Fact]
    public void Every_upgrade_can_be_reached()
    {
        var all = Upgrades().ToDictionary(upgrade => upgrade.Id);
        var open = new HashSet<string>();
        while (all.Values.FirstOrDefault(upgrade => !open.Contains(upgrade.Id)
            && upgrade.Requires.All(need => open.Contains(need.Key) && all[need.Key].MaxLevel >= need.Value)) is { } next)
        {
            open.Add(next.Id);
        }

        Assert.Empty(all.Keys.Except(open));
    }

    [Fact]
    public void Names_shown_to_the_player_do_not_repeat()
    {
        AssertUnique("улучшения", Upgrades().Select(upgrade => upgrade.Name));
        AssertUnique("задания", QuestCatalog.Load(_data, _log).Select(template => $"{template.Title}|{template.Goal}|{template.Word}"));
        AssertUnique("страницы заданий", QuestCatalog.Load(_data, _log).Where(template => template.Page is not null).Select(template => template.Page!));
        var progress = ProgressCatalog.Load(_data, _log);
        AssertUnique("достижения", progress.Achievements.Select(item => item.Title));
        AssertUnique("условия достижений", progress.Achievements.Select(item => $"{item.Metric}|{item.Goal}|{item.FromHour}|{item.ToHour}"));
        AssertUnique("цели недели", progress.WeeklyGoals.Select(goal => goal.Title));
        AssertUnique("программы", ProgramCatalog.Load(_data).Programs.Select(program => program.Name));
        AssertUnique("игры", GameCatalog.Load(_data).Games.Select(game => game.Name));
    }

    [Fact]
    public void Catalog_records_do_not_repeat_and_prices_fit_their_levels()
    {
        var sites = SiteCatalog.Load(_data);
        AssertUnique("домены", sites.Sites.Select(site => site.Domain).Concat(sites.Free));
        Assert.All(sites.Sites, site => Assert.Matches(DomainPattern(), site.Domain));

        // Уровни цен идеи 004: от мелочей за 25 до платформ за 3500. Игры дороже.
        Assert.All(sites.Sites, site => Assert.InRange(site.Price, 25, 3500));
        var programs = ProgramCatalog.Load(_data);
        AssertUnique("программы", programs.Programs.Select(program => program.Id));
        AssertUnique("условия программ", programs.Programs.SelectMany(program => program.Match).Select(match => match.ToString()));
        Assert.All(programs.Programs, program => Assert.InRange(program.Price, 25, 3500));
        Assert.All(GameCatalog.Load(_data).Games, game => Assert.InRange(game.Price, 3000, 12000));

        // Claude бесплатен всегда, и ни одна цена не касается его адресов.
        Assert.Contains("claude.ai", sites.Free);
        Assert.DoesNotContain(sites.Sites, site => sites.Free.Any(free => site.Domain == free || site.Domain.EndsWith("." + free, StringComparison.Ordinal)));

        // Сайт, за который начисляются монетки, имеет свою цену, а не цену случайного сайта.
        Assert.True(_data.TryGet<JsonElement>("time/rewards", out var rewards));
        foreach (var domain in rewards.GetProperty("sites").EnumerateArray().Select(site => site.GetProperty("domain").GetString()!))
        {
            Assert.True(sites.Sites.Any(site => domain == site.Domain || domain.EndsWith("." + site.Domain, StringComparison.Ordinal)), domain);
        }
    }

    [Fact]
    public void Every_icon_in_the_data_is_a_drawn_sprite()
    {
        using var atlas = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "assets", "sprites", "atlas.json")));
        var drawn = File.ReadAllLines(Path.Combine(Root, "assets", "src", "sprites", "icons.txt"))
            .Where(line => line.StartsWith("sprite ", StringComparison.Ordinal))
            .Select(line => line.Split(' ')[1])
            .ToHashSet();
        var atlasText = atlas.RootElement.GetRawText();
        var icons = _data.Keys.SelectMany(key => Values(key, "icon")).ToList();
        Assert.NotEmpty(icons);
        Assert.All(icons, icon =>
        {
            Assert.True(drawn.Contains(icon.Value), $"{icon.Key}: {icon.Value}");
            Assert.True(atlasText.Contains($"\"{icon.Value}\"", StringComparison.Ordinal), $"нет в атласе: {icon.Value}");
        });
    }

    [Fact]
    public void Links_between_files_point_to_something()
    {
        var cosmetics = _data.Keys.Where(key => key.StartsWith("cosmetics/", StringComparison.Ordinal))
            .SelectMany(key => Values(key, "code").Concat(Values(key, "id")))
            .Select(item => item.Value)
            .ToHashSet();
        var wanted = _data.Keys.Where(key => !key.StartsWith("cosmetics/", StringComparison.Ordinal)).SelectMany(key => Values(key, "cosmetic")).ToList();
        Assert.NotEmpty(wanted);
        Assert.All(wanted, item => Assert.True(
            cosmetics.Contains(item.Value) || cosmetics.Contains(item.Value[(item.Value.IndexOf('.', StringComparison.Ordinal) + 1)..]), $"{item.Key}: {item.Value}"));

        var sounds = Values("sound/cues", "file").ToList();
        Assert.NotEmpty(sounds);
        Assert.All(sounds, item => Assert.True(File.Exists(Path.Combine(Root, "assets", "sounds", item.Value)), item.Value));

        Assert.All(QuestCatalog.Load(_data, _log).Where(template => template.Url is not null), template =>
            Assert.StartsWith("https://", template.Url, StringComparison.Ordinal));
        Assert.All(ProgressCatalog.Load(_data, _log).Achievements, item => Assert.True(
            !item.Metric.StartsWith("earned.", StringComparison.Ordinal) || Sources.Contains(item.Metric["earned.".Length..]), item.Metric));
    }

    /// <summary>Тексты, код которых собирается из данных: без них игрок увидел бы код вместо названия.</summary>
    [Fact]
    public void Codes_from_the_data_have_texts()
    {
        var keys = Sources.Select(source => $"stats.source.{source}")
            .Concat(EventRules.Load(_data, _log).Events.Keys.SelectMany(id => new[] { $"events.{id}.title", $"stats.counter.events.{id}" }))
            .Concat(new[] { "events.completed", "chests.opened", "chests.common", "chests.rare", "chests.legendary", "clicks.critical", "locks.lucky", "hardships.shielded", "hardships.skipped", PrestigeTracker.CompletedCounter, BetCodes.WonCounter, BetCodes.LostCounter }
                .Select(counter => $"stats.counter.{counter}"))
            .Concat(BetCatalog.Load(_data, _log).Bets.SelectMany(bet => new[] { $"bets.{bet.Id}.title", $"bets.{bet.Id}.text" }))
            .Concat(CardSet.Load(_data, _log).SelectMany(set => set.Cards.Select(CardTitle).Append($"cards.set.{set.Id}")))
            .Concat(Enum.GetNames<BetDenial>().Select(reason => $"bets.denied.{reason}"))
            .Concat(Enum.GetNames<BetTier>().Select(tier => $"bets.tier.{tier}"));
        Assert.All(keys, key => Assert.NotEqual(key, _texts.Get(key)));
    }

    /// <summary>Пари выполнимы по форме, а у каждой карточки есть нарисованная картинка.</summary>
    [Fact]
    public void Bets_and_cards_are_complete()
    {
        var bets = BetCatalog.Load(_data, _log);
        var sets = CardSet.Load(_data, _log);
        AssertClean();
        Assert.Equal(new BetLimits(10, 10, 1000), bets.Limits);
        Assert.Equal(Enum.GetValues<BetKind>().Length, bets.Bets.Select(bet => bet.Kind).Distinct().Count());
        Assert.All(bets.Bets, bet => Assert.Equal(bet.Kind == BetKind.Site, _texts.Get($"bets.{bet.Id}.title").Contains("{site}", StringComparison.Ordinal)));
        Assert.All(bets.Bets, bet => Assert.Equal(bet.Kind == BetKind.Earn, _texts.Get($"bets.{bet.Id}.title").Contains("{goal}", StringComparison.Ordinal)));

        var atlas = File.ReadAllText(Path.Combine(Root, "assets", "sprites", "atlas.json"));
        var cards = sets.SelectMany(set => set.Cards).ToList();
        Assert.Equal(EventRules.Load(_data, _log).Events.Keys.Order(), cards.Where(card => card.StartsWith(CardCodes.EventPrefix, StringComparison.Ordinal)).Select(card => card[CardCodes.EventPrefix.Length..]).Order());
        Assert.All(cards, card => Assert.Contains($"\"card_{card[(card.IndexOf(':') + 1)..]}\"", atlas, StringComparison.Ordinal));
        Assert.Equal(3, sets.Count(set => set.Cosmetic is not null));
    }

    private static string CardTitle(string card) =>
        card.StartsWith(CardCodes.EventPrefix, StringComparison.Ordinal)
            ? $"events.{card[CardCodes.EventPrefix.Length..]}.title"
            : $"hardships.{card[CardCodes.HardshipPrefix.Length..]}.title";

    /// <summary>Опечатки, которые легко не заметить: двойные пробелы, пробел перед знаком, латиница внутри русского слова.</summary>
    [Fact]
    public void Texts_have_no_mechanical_mistakes()
    {
        var mistakes = _data.Keys
            .SelectMany(key => _data.TryGet<JsonElement>(key, out var file) ? Strings(file) : [])
            .Where(text => Regex.IsMatch(text, @"\p{IsCyrillic}") && (MistakePattern().IsMatch(text) || text != text.Trim()))
            .Distinct();
        Assert.Empty(mistakes);
    }

    private List<UpgradeDefinition> Upgrades() => [.. UpgradeCatalog.Load(_data, _log).SelectMany(branch => branch.Upgrades)];

    private void AssertClean() => Assert.True(_log.Errors.Count == 0 && _log.Warnings.Count == 0, string.Join(Environment.NewLine, _log.Errors.Concat(_log.Warnings)));

    private static void AssertUnique(string what, IEnumerable<string> values)
    {
        var repeated = values.GroupBy(value => value, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        Assert.True(repeated.Count == 0, $"{what}: {string.Join(", ", repeated)}");
    }

    /// <summary>Сколько записей написано в файлах, до всякой проверки загрузчиком.</summary>
    private int Count(string prefix, string array) => _data.Keys
        .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
        .Sum(key => _data.TryGet<JsonElement>(key, out var file) && file.TryGetProperty(array, out var items) ? items.GetArrayLength() : 0);

    /// <summary>Все строковые значения свойства <paramref name="name"/> на любой глубине файла.</summary>
    private IEnumerable<KeyValuePair<string, string>> Values(string key, string name) =>
        _data.TryGet<JsonElement>(key, out var file) ? Find(file, name).Select(value => KeyValuePair.Create(key, value)) : [];

    private static IEnumerable<string> Find(JsonElement element, string name) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property =>
            property.Name == name && property.Value.ValueKind == JsonValueKind.String ? [property.Value.GetString()!] : Find(property.Value, name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(item => Find(item, name)),
        _ => [],
    };

    private static IEnumerable<string> Strings(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => [element.GetString()!],
        JsonValueKind.Object => element.EnumerateObject().SelectMany(property => Strings(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Strings),
        _ => [],
    };

    [GeneratedRegex(@"^[a-z0-9-]+(\.[a-z0-9-]+)+$")]
    private static partial Regex DomainPattern();

    [GeneratedRegex(@"  | [,;:!?](\s|$)| \.(\s|$)|\p{IsCyrillic}[A-Za-z]|[A-Za-z]\p{IsCyrillic}|,,|\( | \)")]
    private static partial Regex MistakePattern();
}
