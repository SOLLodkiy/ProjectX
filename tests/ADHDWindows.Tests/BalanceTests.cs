using ADHDWindows.Core.Data;
using ADHDWindows.Core.Hardships;
using Xunit.Abstractions;

namespace ADHDWindows.Tests;

/// <summary>Баланс экономики: типичные игроки на настоящих ценах и наградах из data.</summary>
public sealed class BalanceTests(ITestOutputHelper output)
{
    internal static readonly PlayerProfile[] Players =
    [
        new("Вечерний зритель", 2.5, 250, 300, 40, 0, 0, 0.25, 0.5, HardshipMode.Normal,
            ["site:google.com", "site:vk.com", "site:youtube.com", "site:web.telegram.org", "site:wikipedia.org", "site:kinopoisk.ru", "site:twitch.tv", "site:tiktok.com", "program:steam"]),
        new("Работник с музыкой", 8, 450, 2500, 5, 35, 0, 0.25, 0.5, HardshipMode.Normal,
            ["site:google.com", "site:mail.google.com", "program:word", "program:excel", "program:telegram", "site:youtube.com", "site:music.yandex.ru", "site:github.com", "site:habr.com", "site:reddit.com", "program:steam", "game:stardew-valley"]),
        new("Геймер", 5, 900, 500, 10, 5, 40, 0.3, 0.5, HardshipMode.Normal,
            ["site:google.com", "program:discord", "site:youtube.com", "program:steam", "game:cs2", "site:twitch.tv", "game:dota2", "game:cyberpunk2077", "game:elden-ring", "game:baldurs-gate-3"]),
        new("Азартный игрок", 7, 1000, 1500, 15, 20, 15, 0.65, 0.85, HardshipMode.Hardcore,
            ["site:google.com", "site:youtube.com", "program:spotify", "program:steam", "game:cs2", "game:dota2", "site:twitch.tv", "game:cyberpunk2077", "game:gta5", "game:witcher3"]),
        new("Спокойный режим", 4, 350, 1000, 20, 15, 0, 0.15, 0.3, HardshipMode.Off,
            ["site:google.com", "site:youtube.com", "program:telegram", "site:music.yandex.ru", "site:vk.com", "program:steam", "game:stardew-valley"]),
    ];

    private readonly BalanceModel _model = new(Data());

    /// <summary>Отчёт по дням — в выводе теста: по нему видно, что изменит правка цен.</summary>
    [Fact]
    public void Youtube_opens_on_the_first_day_and_big_purchases_take_several_days()
    {
        foreach (var player in Players)
        {
            var result = _model.Run(player, 45);
            Report(result);

            var youtube = result.Bought("site:youtube.com");
            Assert.True(youtube is { Day: 1, Hours: >= 0.5 }, $"{player.Name}: YouTube {youtube}");

            // Всё желанное не открывается за один вечер, но и не тянется месяцами.
            var last = result.Bought(player.Wishes[^1]);
            Assert.True(last is { Day: <= 14, Hours: >= 5 }, $"{player.Name}: {player.Wishes[^1]} {last}");
            var games = player.Wishes.Where(key => key.StartsWith("game:", StringComparison.Ordinal)).Select(result.Bought).ToList();
            if (games.Count > 1)
            {
                Assert.True(games[^1]!.Day > games[0]!.Day, $"{player.Name}: все игры за день {games[0]!.Day}");
            }

            // Одна большая игра дороже первого дня почти у всех: её приходится копить.
            if (player.Mode != HardshipMode.Hardcore)
            {
                Assert.True(result.Days[0].Earned < 2 * _model.PriceOf("game:cs2"), $"{player.Name}: первый день {result.Days[0].Earned:0}");
            }
        }
    }

    [Fact]
    public void Upgrades_last_for_the_whole_cycle_and_income_grows()
    {
        foreach (var player in Players)
        {
            var result = _model.Run(player, 45);

            // Престиж доступен не раньше третьего дня даже у самых активных и не позже полутора месяцев у спокойных.
            Assert.InRange(result.PrestigeDay ?? int.MaxValue, 3, 45);
            var bought = result.Purchases.Count(item => !item.Key.Contains(':') && item.Day <= result.PrestigeDay);
            Assert.InRange(bought, 40, _model.UpgradeLevels - 10);

            // Доход растёт, но не взрывается: иначе цены теряют смысл.
            var start = result.Days[1].Earned;
            var later = result.Days[(result.PrestigeDay ?? 45) - 1].Earned;
            Assert.InRange(later / start, 1, 6);
        }
    }

    private static GameData Data()
    {
        var data = new GameData(Path.Combine(RepositoryRoot.Find(), "data"), new RecordingLog());
        data.Load();
        return data;
    }

    private void Report(BalanceResult result)
    {
        output.WriteLine($"== {result.Player.Name}: престиж в день {result.PrestigeDay}");
        foreach (var day in new[] { 1, 2, 3, 5, 7, 14, 30, 45 })
        {
            var item = result.Days[day - 1];
            var sources = item.Sources.OrderByDescending(pair => pair.Value).Take(8).Select(pair => $"{pair.Key}:{pair.Value:0}");
            output.WriteLine($"  день {day}: +{item.Earned:0} −{item.Spent:0}  {string.Join(' ', sources)}");
        }

        var opened = result.Purchases.Where(item => item.Key.Contains(':')).Select(item => $"{item.Key} {item.Price} (день {item.Day}, {item.Hours:0.0} ч)");
        output.WriteLine("  " + string.Join("; ", opened));
    }
}
