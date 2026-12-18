using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.Storage;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Clicks;
using ADHDWindows.Modules.Hardships;
using ADHDWindows.Modules.Locks;
using ADHDWindows.Modules.Locks.Games;
using ADHDWindows.Modules.Locks.Sites;
using ADHDWindows.Modules.Passive;
using ADHDWindows.Modules.Prestige;
using ADHDWindows.Modules.Progress;
using ADHDWindows.Modules.Quests;
using ADHDWindows.Modules.Time;
using ADHDWindows.Modules.Upgrades;

namespace ADHDWindows.Tests;

/// <summary>
/// Привычки игрока. Всё, кроме <paramref name="HoursPerDay"/>, — на час у компьютера: клики, нажатия клавиш, минуты
/// видео, музыки и игр. <paramref name="QuestShare"/> и <paramref name="EventShare"/> — доля заданий и событий, которые
/// он доводит до награды. <paramref name="Wishes"/> — что он хочет открыть, по порядку: коды блокировок.
/// </summary>
internal sealed record PlayerProfile(
    string Name,
    double HoursPerDay,
    double Clicks,
    double Keys,
    double Video,
    double Music,
    double Games,
    double QuestShare,
    double EventShare,
    HardshipMode Mode,
    IReadOnlyList<string> Wishes);

internal sealed record BalancePurchase(string Key, long Price, int Day, double Hours);

internal sealed record BalanceDay(double Earned, double Spent, IReadOnlyDictionary<string, double> Sources);

internal sealed record BalanceResult(PlayerProfile Player, IReadOnlyList<BalanceDay> Days, IReadOnlyList<BalancePurchase> Purchases, int? PrestigeDay)
{
    public BalancePurchase? Bought(string key) => Purchases.FirstOrDefault(item => item.Key == key);
}

/// <summary>
/// Модель экономики для балансировки: средний доход и покупки по дням на настоящих данных и настоящей формуле дохода.
/// Случайности заменены средними, поэтому результат всегда один и тот же. Не учтены бустеры, пари, карточки и скидки
/// распродаж: они зависят от удачи и решений игрока.
/// </summary>
internal sealed class BalanceModel
{
    private const double StepHours = 1 / 12.0;

    /// <summary>Улучшение покупается раньше желаний, если окупится за столько часов игры.</summary>
    private const double PaybackHours = 6;

    private readonly RecordingLog _log = new();
    private readonly IReadOnlyList<UpgradeDefinition> _upgrades;
    private readonly ProgressCatalog _progress;
    private readonly HardshipRules _hardships;
    private readonly TimeRules _time;
    private readonly PrestigeRules _prestige;
    private readonly Dictionary<QuestTier, double> _questReward;
    private readonly Dictionary<string, long> _locks;
    private readonly double _eventCoins;
    private readonly double _eventsPerHour;

    public BalanceModel(GameData data)
    {
        _upgrades = [.. UpgradeCatalog.Load(data, _log).SelectMany(branch => branch.Upgrades).Where(item => item.Currency == UpgradeCurrency.Coins)];
        _progress = ProgressCatalog.Load(data, _log);
        _hardships = HardshipRules.Load(data, _log);
        _time = TimeRules.Load(data);
        _prestige = PrestigeRules.Load(data, _log);
        _questReward = QuestCatalog.Load(data, _log).GroupBy(quest => quest.Tier)
            .ToDictionary(group => group.Key, group => group.Average(quest => (quest.RewardMin + quest.RewardMax) / 2.0));

        var spread = PriceSpread.Load(data, _log);
        var programs = ProgramCatalog.Load(data, spread);
        var sites = SiteCatalog.Load(data, spread);
        var games = GameCatalog.Load(data, spread);
        _locks = programs.Programs.Select(programs.Offer).Concat(sites.Sites.Select(sites.Offer)).ToDictionary(offer => offer.Key, offer => offer.Price);
        foreach (var game in games.Games)
        {
            var link = game.Match[0];
            _locks[$"game:{game.Id}"] = games.PriceOf(new InstalledGame(link.Launcher, link.Id, game.Name, ""), null);
        }

        (_eventsPerHour, _eventCoins) = Events(data);
    }

    public long PriceOf(string key) => _locks[key];

    /// <summary>Сколько всего уровней улучшений продаётся за монетки.</summary>
    public int UpgradeLevels => _upgrades.Sum(upgrade => upgrade.MaxLevel);

    public BalanceResult Run(PlayerProfile player, int days)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        var counters = new Dictionary<string, double>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var wishes = new Queue<string>(player.Wishes);
        var bought = new HashSet<string>(StringComparer.Ordinal);
        var purchases = new List<BalancePurchase>();
        var result = new List<BalanceDay>();
        double balance = 0, total = 0, hours = 0;
        var rewarded = 1;
        int? prestige = null;
        var income = Income(player, levels, bought);

        for (var day = 1; day <= days; day++)
        {
            double earned = 0, spent = 0;
            var sources = new Dictionary<string, double>(StringComparer.Ordinal);
            void Earn(string source, double coins)
            {
                balance += coins;
                earned += coins;
                total += coins;
                sources[source] = sources.GetValueOrDefault(source) + coins;
                Count("earned", coins);
                Count($"earned.{source}", coins);
            }

            void Count(string metric, double amount) => counters[metric] = counters.GetValueOrDefault(metric) + amount;

            Count("days.active", 1);
            counters["streak.best"] = day;
            Earn("streak", _progress.Streak.Reward(day));
            if (day % 7 == 0)
            {
                // Две цели недели из трёх.
                Earn("weekly", _progress.WeeklyGoals.Average(goal => goal.Reward) * 2);
                Count("weekly.completed", 2);
            }

            for (var time = 0.0; time < player.HoursPerDay - 1e-9; time += StepHours)
            {
                hours += StepHours;
                foreach (var (source, rate) in income)
                {
                    Earn(source, (source == PassiveIncome.InterestSource ? Math.Min(rate, balance * InterestShare(levels)) : rate) * StepHours);
                }

                Track(player, bought, Count);
                Reward(counters, done, ref rewarded, Earn);

                while (Next(player, levels, bought, wishes, balance, income) is { } next)
                {
                    balance -= next.Price;
                    spent += next.Price;
                    Count("spent", next.Price);
                    if (next.Upgrade is { } upgrade)
                    {
                        levels[upgrade.Id] = levels.GetValueOrDefault(upgrade.Id) + 1;
                        Count("upgrades", 1);
                    }
                    else
                    {
                        bought.Add(wishes.Dequeue());
                        Count("unlocks", 1);
                        Count($"unlocks.{next.Key.Split(':')[0]}", 1);
                    }

                    purchases.Add(new BalancePurchase(next.Key, next.Price, day, hours));
                    income = Income(player, levels, bought);
                }

                prestige ??= total >= _prestige.Threshold ? day : null;
            }

            result.Add(new BalanceDay(earned, spent, sources));
        }

        return new BalanceResult(player, result, purchases, prestige);
    }

    private (string Key, long Price, UpgradeDefinition? Upgrade)? Next(
        PlayerProfile player,
        Dictionary<string, int> levels,
        HashSet<string> bought,
        Queue<string> wishes,
        double balance,
        IReadOnlyDictionary<string, double> income)
    {
        var now = income.Values.Sum();
        var offers = _upgrades
            .Where(upgrade => levels.GetValueOrDefault(upgrade.Id) < upgrade.MaxLevel
                && upgrade.Requires.All(need => levels.GetValueOrDefault(need.Key) >= need.Value))
            .Select(upgrade => (Upgrade: upgrade, Price: upgrade.PriceAt(levels.GetValueOrDefault(upgrade.Id))))
            .Where(offer => offer.Price <= balance)
            .Select(offer =>
            {
                var after = new Dictionary<string, int>(levels) { [offer.Upgrade.Id] = levels.GetValueOrDefault(offer.Upgrade.Id) + 1 };
                return (offer.Upgrade, offer.Price, Gain: Income(player, after, bought).Values.Sum() - now);
            })
            .ToList();

        var best = offers.Where(offer => offer.Gain > 0 && offer.Price / offer.Gain <= PaybackHours).OrderBy(offer => offer.Price / offer.Gain).FirstOrDefault();
        if (best.Upgrade is not null)
        {
            return (best.Upgrade.Id, best.Price, best.Upgrade);
        }

        if (wishes.TryPeek(out var wish))
        {
            return _locks[wish] <= balance ? (wish, _locks[wish], null) : null;
        }

        // Всё желанное открыто: покупается самое дешёвое улучшение.
        var cheap = offers.OrderBy(offer => offer.Price).FirstOrDefault();
        return cheap.Upgrade is null ? null : (cheap.Upgrade.Id, cheap.Price, cheap.Upgrade);
    }

    /// <summary>Доход за час по источникам через настоящие кошелёк и эффекты улучшений.</summary>
    private Dictionary<string, double> Income(PlayerProfile player, Dictionary<string, int> levels, HashSet<string> bought)
    {
        IReadOnlyList<UpgradeLevel> owned = [.. _upgrades.Where(item => levels.GetValueOrDefault(item.Id) > 0).Select(item => new UpgradeLevel(item, levels[item.Id]))];
        var economy = new CoinEconomy(new JsonFileStore(Path.Combine(Path.GetTempPath(), "balance-unused.json"), _log), new EventBus(_log), TimeProvider.System);
        using var effects = new IncomeEffects(economy);
        effects.Apply(owned);
        var mode = _hardships.For(player.Mode);
        using var penalty = economy.AddModifier(new IncomeModifier(IncomeStep.Hardship, mode.Multiplier));
        var income = new Dictionary<string, double>(StringComparer.Ordinal);

        // Прибавка улучшения идёт к каждому начислению, поэтому источник задан числом начислений и базой одного.
        void Add(string source, double times, double amount = 1)
        {
            if (times > 0)
            {
                income[source] = income.GetValueOrDefault(source) + (times * (double)economy.Preview(source, (decimal)amount));
            }
        }

        // Комбо держится примерно в каждом пятом клике.
        var perks = ClickPerks.From(owned);
        var power = (1 + ((double)perks.CriticalChance * ((double)perks.CriticalMultiplier - 1))) * (1 + (0.2 * (double)perks.ComboBonus));
        Add(ClicksModule.IncomeSource, player.Clicks * power);
        Add(ClicksModule.RightSource, Has("right") ? player.Clicks * 0.08 * power : 0);
        Add(ClicksModule.MiddleSource, Has("middle") ? player.Clicks * 0.02 * power : 0);
        Add(ClicksModule.WheelSource, perks.WheelNotchesPerCoin > 0 ? 1200 / perks.WheelNotchesPerCoin : 0);

        var per = UpgradeEffects.Of(owned, PassiveIncome.TypingEffect).Select(item => (double)item.Upgrade.Number("per")).DefaultIfEmpty(0).Min();
        Add(PassiveIncome.TypingSource, per > 0 ? player.Keys / per : 0, 1 + (0.4 * Percent(owned, PassiveIncome.SessionEffect)));

        // Хронометраж начисляется раз в 10 секунд, прибавок к базе у него нет. Досматривается половина.
        var completion = 1 + (0.5 * ((double)_time.CompletionBonus + Percent(owned, TimeModule.CompletionBonusEffect)));
        Add("video", CanWatch(bought) ? player.Video : 0, (double)_time.Rates.Video * completion);
        Add("music", CanListen(bought) ? player.Music : 0, (double)_time.Rates.Music * completion);
        Add("game", bought.Any(key => key.StartsWith("game:", StringComparison.Ordinal)) ? player.Games : 0, (double)_time.Rates.Game);

        Add(PassiveIncome.PassiveSource, UpgradeEffects.Total(owned, PassiveIncome.GeneratorEffect, "amount") > 0 ? 60 : 0, (double)UpgradeEffects.Total(owned, PassiveIncome.GeneratorEffect, "amount"));
        Add(PassiveIncome.InterestSource, 1, (double)UpgradeEffects.Total(owned, PassiveIncome.InterestEffect, "cap"));

        var speed = 1 - Percent(owned, QuestBoard.SpeedEffect);
        foreach (var (tier, interval) in QuestOptions.DefaultIntervals)
        {
            var slots = 1 + UpgradeEffects.Of(owned, QuestBoard.SlotsEffect).Where(item => item.Upgrade.Strings("tier").Contains(tier.ToString(), StringComparer.OrdinalIgnoreCase)).Sum(item => item.Level);
            Add(QuestBoard.RewardSource, slots * player.QuestShare * Ease(tier) / (interval.TotalHours * speed), _questReward[tier]);
        }

        var weights = mode.Weights.Sum();
        if (mode.Frequency > 0 && weights > 0)
        {
            var bonus = Enum.GetValues<HardshipLevel>().Select((level, index) => (double)_hardships.For(level).Bonus * mode.Weights[index] / weights).Sum();
            Add(HardshipScheduler.BonusSource, 60 / _hardships.IntervalMinutes * mode.Frequency * 0.8, bonus);
        }

        Add("event", _eventsPerHour * player.EventShare / (1 - Percent(owned, "events.speed")), _eventCoins);
        return income;

        bool Has(string button) => UpgradeEffects.Has(owned, ClicksModule.ButtonEffect, "button", button);
    }

    /// <summary>Сложные задания доводят до конца реже лёгких.</summary>
    private static double Ease(QuestTier tier) => tier switch { QuestTier.Easy => 1, QuestTier.Medium => 0.8, _ => 0.5 };

    private static bool CanWatch(HashSet<string> bought) => bought.Contains("site:youtube.com") || bought.Contains("site:twitch.tv");

    private static bool CanListen(HashSet<string> bought) => bought.Overlaps(["site:music.yandex.ru", "site:soundcloud.com", "program:spotify", "site:open.spotify.com"]);

    private static double Percent(IReadOnlyList<UpgradeLevel> owned, string effect) => (double)UpgradeEffects.Total(owned, effect, "percent") / 100;

    private double InterestShare(Dictionary<string, int> levels) =>
        (double)_upgrades.Where(item => item.Effect == PassiveIncome.InterestEffect).Sum(item => levels.GetValueOrDefault(item.Id) * item.Number("percent")) / 100;

    private void Track(PlayerProfile player, HashSet<string> bought, Action<string, double> count)
    {
        count("clicks", player.Clicks * StepHours);
        void Media(string source, double minutes, bool open)
        {
            count($"media.{source}.seconds", open ? minutes * 60 * StepHours : 0);
            count("media.seconds", open ? minutes * 60 * StepHours : 0);
        }

        Media("video", player.Video, CanWatch(bought));
        Media("music", player.Music, CanListen(bought));
        Media("game", player.Games, bought.Any(key => key.StartsWith("game:", StringComparison.Ordinal)));
        foreach (var (tier, interval) in QuestOptions.DefaultIntervals)
        {
            var quests = player.QuestShare * Ease(tier) / interval.TotalHours * StepHours;
            count("quests.completed", quests);
            count($"quests.completed.{tier.ToString().ToLowerInvariant()}", quests);
        }

        var mode = _hardships.For(player.Mode);
        var survived = 60 / _hardships.IntervalMinutes * mode.Frequency * 0.8 * StepHours;
        foreach (var level in Enum.GetValues<HardshipLevel>())
        {
            var share = mode.Weights.Sum() > 0 ? survived * mode.Weights[(int)level] / mode.Weights.Sum() : 0;
            count("hardships.survived", share);
            count($"hardships.survived.{level.ToString().ToLowerInvariant()}", share);
        }

        count("events.completed", _eventsPerHour * player.EventShare * StepHours);
    }

    private void Reward(Dictionary<string, double> counters, HashSet<string> done, ref int rewarded, Action<string, double> earn)
    {
        foreach (var item in _progress.Achievements)
        {
            // Скрытые и ночные достижения находят случайно: в среднем доходе их нет.
            if (!item.Hidden && !item.HasHours && counters.GetValueOrDefault(item.Metric) >= item.Goal && done.Add(item.Id))
            {
                earn("achievement", item.Reward);
                counters["xp"] = counters.GetValueOrDefault("xp") + item.Xp;
                counters["achievements"] = done.Count;
            }
        }

        var xp = counters.GetValueOrDefault("xp") + _progress.XpRules.Sum(rule => Math.Floor(counters.GetValueOrDefault(rule.Metric) / rule.Per) * rule.Xp);
        var level = _progress.Levels.Level((long)xp).Level;
        while (rewarded < level)
        {
            var reached = ++rewarded;
            earn("level", _progress.Levels.Coins(reached) + _progress.Ranks.Where(rank => rank.Level == reached).Sum(rank => rank.Coins));
        }

        counters["level"] = level;
    }

    /// <summary>Событий в час и средняя награда пойманного события: по весам, с учётом дневных пределов.</summary>
    private (double PerHour, double Coins) Events(GameData data)
    {
        data.TryGet<System.Text.Json.JsonElement>("events/rules", out var rules);
        data.TryGet<System.Text.Json.JsonElement>("events/rewards", out var rewards);
        double Number(string name, string field) => rewards.GetProperty(name).GetProperty(field).GetDouble();
        var chest = ChestCoins(data);
        var coins = new Dictionary<string, double>
        {
            ["goldenCoin"] = Number("goldenCoin", "reward"),
            ["coinRain"] = Number("coinRain", "reward") * Number("coinRain", "perSecond") * Number("coinRain", "seconds") * 0.4,
            ["goblin"] = (Number("goblin", "minReward") + Number("goblin", "maxReward")) / 2,
            ["boss"] = Number("boss", "reward"),
            ["chest"] = chest,
            ["riddle"] = 80,
            ["seasonal"] = 0,
        };
        double weights = 0, sum = 0;
        foreach (var item in rules.GetProperty("events").EnumerateObject())
        {
            // Сезонные события идут пару недель в году, а предел «раз в день» вчетверо уменьшает долю события.
            var weight = item.Name == "seasonal" ? 0 : item.Value.GetProperty("weight").GetDouble() / (item.Value.GetProperty("perDay").GetInt32() is > 0 and < 3 ? 4 : 1);
            weights += weight;
            sum += weight * coins.GetValueOrDefault(item.Name);
        }

        return (60 / rules.GetProperty("intervalMinutes").GetDouble(), sum / weights);
    }

    private static double ChestCoins(GameData data)
    {
        data.TryGet<System.Text.Json.JsonElement>("events/chests", out var chests);
        double total = 0, weights = 0;
        foreach (var tier in chests.GetProperty("tiers").EnumerateObject())
        {
            var loot = tier.Value.GetProperty("loot").EnumerateArray().ToList();
            var all = loot.Sum(item => item.GetProperty("weight").GetDouble());
            var coins = loot.Where(item => item.GetProperty("kind").GetString() == "coins")
                .Sum(item => item.GetProperty("weight").GetDouble() / all * (item.GetProperty("min").GetDouble() + item.GetProperty("max").GetDouble()) / 2);
            var weight = tier.Value.GetProperty("weight").GetDouble();
            total += weight * coins * tier.Value.GetProperty("rolls").GetInt32();
            weights += weight;
        }

        return total / weights;
    }
}
