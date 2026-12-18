using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Cosmetics;
using ADHDWindows.Modules.Hardships;
using ADHDWindows.Modules.Locks;
using ADHDWindows.Modules.Locks.Games;
using ADHDWindows.Modules.Locks.Sites;
using ADHDWindows.Modules.Pet;

namespace ADHDWindows.Tests;

/// <summary>Разброс цен из идеи 013 на всех товарах из data.</summary>
public sealed class PriceSpreadTests
{
    private readonly RecordingLog _log = new();
    private readonly GameData _data;
    private readonly PriceSpread _spread;

    public PriceSpreadTests()
    {
        _data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), _log);
        _data.Load();
        _spread = PriceSpread.Load(_data, _log);
    }

    [Fact]
    public void Every_price_is_uneven_and_stays_within_fifteen_percent()
    {
        var programs = ProgramCatalog.Load(_data, _spread);
        var sites = SiteCatalog.Load(_data, _spread);
        var games = GameCatalog.Load(_data, _spread);
        var prices = new List<(string Key, long Base, long Price)>();
        prices.AddRange(programs.Programs.Select(item => (item.Id, item.Price, programs.Offer(item).Price)));
        prices.AddRange(sites.Sites.Select(item => (item.Domain, item.Price, sites.Offer(item).Price)));
        prices.AddRange(games.Games.Select(item => (item.Id, item.Price, games.PriceOf(new InstalledGame(item.Match[0].Launcher, item.Match[0].Id, item.Name, ""), null))));
        prices.Add(("program:unknown", programs.DefaultPrice, programs.DefaultOffer("program:unknown", "x").Price));
        prices.Add(("site:unknown.example", sites.DefaultPrice, sites.DefaultOffer("unknown.example").Price));
        foreach (var upgrade in UpgradeCatalog.Load(_data, _log).SelectMany(branch => branch.Upgrades).Where(item => item.Currency == UpgradeCurrency.Coins))
        {
            var plain = upgrade with { Spread = PriceSpread.None };
            prices.AddRange(Enumerable.Range(0, upgrade.MaxLevel).Select(level => ($"{upgrade.Id} {level}", plain.PriceAt(level), upgrade.PriceAt(level))));
            Assert.All(Enumerable.Range(1, upgrade.MaxLevel - 1), level => Assert.True(upgrade.PriceAt(level) > upgrade.PriceAt(level - 1), upgrade.Id));
        }

        Assert.True(prices.Count > 500);
        Assert.All(prices, item =>
        {
            Assert.True(item.Price % PriceSpread.RoundStep != 0, $"{item}");
            Assert.True(Math.Abs(item.Price - item.Base) <= item.Base * 0.15m, $"{item}");
        });

        // Сдвиги идут в обе стороны и в среднем ничего не меняют.
        Assert.InRange(prices.Average(item => (double)item.Price / item.Base), 0.98, 1.02);
        Assert.True(prices.Max(item => (double)item.Price / item.Base) > 1.12);
        Assert.True(prices.Min(item => (double)item.Price / item.Base) < 0.88);
        Assert.Empty(_log.Errors);
    }

    /// <summary>Числа записаны заранее: если формула сдвига изменится, у игроков поменяются все цены.</summary>
    [Theory]
    [InlineData("site:youtube.com", 800, 873)]
    [InlineData("program:steam", 3000, 3129)]
    [InlineData("site:google.com", 25, 27)]
    public void Price_is_the_same_between_launches(string key, long price, long expected) =>
        Assert.Equal(expected, _spread.Apply(key, price));

    [Fact]
    public void Tiny_and_huge_prices_survive()
    {
        Assert.Equal(1, _spread.Apply("x", 1));
        Assert.Equal(5, _spread.Apply("x", 5));
        Assert.Equal(0, _spread.Apply("x", 0));
        Assert.Equal(long.MaxValue, _spread.Apply("x", long.MaxValue));
        Assert.All(Enumerable.Range(1, 3000), price => Assert.InRange(_spread.Apply($"k{price}", price), Math.Max(1, price * 0.85m), price * 1.15m));
    }

    [Fact]
    public void Other_goods_are_spread_too_and_stars_are_not()
    {
        Assert.All(CosmeticCatalog.Load(_data, _log).Where(item => item.Price > 0), item => Assert.NotEqual(0, item.Price % PriceSpread.RoundStep));
        Assert.InRange(PetRules.Load(_data, _log).FeedPrice, 22, 28);
        var rules = HardshipRules.Load(_data, _log);
        Assert.All(rules.Levels.Values, level => Assert.NotEqual(0, level.Skip % PriceSpread.RoundStep));
        Assert.NotEqual(0, rules.Combo.Skip % PriceSpread.RoundStep);
        var star = UpgradeCatalog.Load(_data, _log).SelectMany(branch => branch.Upgrades).First(item => item.Currency == UpgradeCurrency.Stars);
        Assert.Equal(star.Price, star.PriceAt(0));
    }

    [Fact]
    public void One_game_costs_the_same_in_every_launcher()
    {
        var games = GameCatalog.Load(_data, _spread);
        Assert.Equal(
            games.PriceOf(new InstalledGame("steam", "1091500", "x", ""), null),
            games.PriceOf(new InstalledGame("gog", "1423049311", "x", ""), null));
    }

    [Theory]
    [InlineData("""{ "spreadPercent": 80 }""")]
    [InlineData("""{ "spreadPercent": -1 }""")]
    public void Wrong_spread_leaves_base_prices(string json)
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Path, "economy"));
        File.WriteAllText(Path.Combine(temp.Path, "economy", "prices.json"), json);
        var data = new GameData(temp.Path, _log);
        data.Load();
        Assert.Equal(800, PriceSpread.Load(data, _log).Apply("site:youtube.com", 800));
        Assert.Single(_log.Errors);
    }
}
