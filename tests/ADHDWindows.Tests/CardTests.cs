using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Cosmetics;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Modules.Cards;
using Xunit;

namespace ADHDWindows.Tests;

public sealed class CardTests
{
    private readonly RecordingLog _log = new();
    private readonly EventBus _bus;
    private readonly MemoryStore _store = new();
    private readonly CoinEconomy _economy;
    private readonly TextCatalog _texts;
    private readonly List<string> _opened = [];
    private readonly List<CardSetCompleted> _completed = [];
    private readonly List<CosmeticGrantRequested> _grants = [];

    private readonly CardSet[] _sets =
    [
        new("wind", "moon", 100, ["hardship:wind", "hardship:combo"], "theme.storm"),
        new("hunt", "chest", 50, ["event:goblin", "event:chest"]),
    ];

    public CardTests()
    {
        _bus = new EventBus(_log);
        _economy = new CoinEconomy(_store, _bus, TimeProvider.System);
        _texts = new TextCatalog(new GameData("нет", _log), "ru", _log);
        _bus.Subscribe<CardOpened>(opened => _opened.Add(opened.Card.Id));
        _bus.Subscribe<CardSetCompleted>(_completed.Add);
        _bus.Subscribe<CosmeticGrantRequested>(_grants.Add);
    }

    private CardAlbum Album() => new(_sets, _economy, _bus, _store, _texts, TimeProvider.System, _log);

    /// <summary>Отвечает за планировщиков: такие усложнения и события есть в программе.</summary>
    internal static void Offer(CardAlbum album, IEnumerable<string> cards, string? disabled = null, HardshipMode mode = HardshipMode.Normal)
    {
        var ids = cards.Select(card => card.Split(':', 2)).ToList();
        album.OnHardshipStatus(new HardshipStatus(
            mode,
            1,
            [.. ids.Where(id => id[0] == "hardship").Select(id => new HardshipEntry(new HardshipInfo(id[1], HardshipLevel.Medium, HardshipResources.None), id[1] != disabled))],
            null,
            null,
            null,
            null,
            null));
        album.OnRandomEventStatus(new RandomEventStatus(
            RandomEventFrequency.Normal,
            [.. ids.Where(id => id[0] == "event").Select(id => new RandomEventEntry(new RandomEventInfo(id[1], HardshipResources.Screen), id[1] != disabled))],
            null,
            null,
            null));
    }

    internal static void Finish(CardAlbum album, string card)
    {
        var id = card.Split(':', 2);
        if (id[0] == "hardship")
        {
            album.OnHardshipEnded(new HardshipEnded(new HardshipInfo(id[1], HardshipLevel.Medium, HardshipResources.None), HardshipEndReason.Survived, 0));
        }
        else
        {
            album.OnRandomEventEnded(new RandomEventEnded(new RandomEventInfo(id[1], HardshipResources.Screen), RandomEventEndReason.Completed, 0));
        }
    }

    [Fact]
    public void New_mechanic_gets_a_card_without_changes_in_the_core()
    {
        var album = Album();
        Offer(album, ["hardship:wind", "hardship:combo", "event:goblin", "event:chest", "hardship:brandNew"]);
        album.Ready();

        Assert.Equal(["wind", "hunt", CardAlbum.OtherSet], album.Sets.Select(set => set.Id));
        Assert.Equal("hardship:brandNew", Assert.Single(album.Sets[^1].Cards).Id);

        // За «Разное» награды нет: набор может вырасти в любой момент.
        Finish(album, "hardship:brandNew");
        Assert.Equal(["hardship:brandNew"], _opened);
        Assert.Empty(_completed);
    }

    [Fact]
    public void Only_survived_hardships_and_completed_events_open_cards()
    {
        var album = Album();
        Offer(album, _sets.SelectMany(set => set.Cards));
        album.Ready();
        var wind = new HardshipInfo("wind", HardshipLevel.Easy, HardshipResources.None);
        foreach (var reason in new[] { HardshipEndReason.Cancelled, HardshipEndReason.Interrupted, HardshipEndReason.Failed })
        {
            album.OnHardshipEnded(new HardshipEnded(wind, reason, 0));
        }

        foreach (var reason in new[] { RandomEventEndReason.Missed, RandomEventEndReason.Interrupted, RandomEventEndReason.Cancelled, RandomEventEndReason.Failed })
        {
            album.OnRandomEventEnded(new RandomEventEnded(new RandomEventInfo("goblin", HardshipResources.Screen), reason, 0));
        }

        Assert.Empty(_opened);
        Finish(album, "hardship:wind");
        Finish(album, "hardship:wind");
        Assert.Equal(["hardship:wind"], _opened);
    }

    [Fact]
    public void Combo_opens_its_parts_and_the_set_pays_once()
    {
        var album = Album();
        Offer(album, _sets.SelectMany(set => set.Cards).Append("hardship:snow"));
        album.Ready();
        var combo = HardshipInfo.Combo(
            new HardshipInfo("wind", HardshipLevel.Easy, HardshipResources.CursorMotion),
            new HardshipInfo("snow", HardshipLevel.Easy, HardshipResources.Screen));

        album.OnHardshipEnded(new HardshipEnded(combo, HardshipEndReason.Survived, 0));
        album.OnHardshipEnded(new HardshipEnded(combo, HardshipEndReason.Survived, 0));

        Assert.Equal(["hardship:combo", "hardship:snow", "hardship:wind"], _opened.Order());
        Assert.Equal("wind", Assert.Single(_completed).Set.Id);
        Assert.Equal(new CosmeticGrantRequested("theme.storm", CardCodes.Source), Assert.Single(_grants));
        Assert.Equal(100, _economy.Balance);

        // Перезапуск: набор собран, награда второй раз не приходит.
        var restarted = Album();
        Offer(restarted, _sets.SelectMany(set => set.Cards));
        restarted.Ready();
        Assert.NotNull(restarted.Sets[0].Completed);
        Assert.Equal(100, _economy.Balance);
    }

    [Fact]
    public void Past_events_count_once_and_disabled_cards_are_marked()
    {
        var album = Album();
        Offer(album, _sets.SelectMany(set => set.Cards), disabled: "wind", mode: HardshipMode.Normal);
        album.Seed(new Dictionary<string, long> { ["events.goblin"] = 3, ["events.completed"] = 3, ["events.season.winter"] = 1, ["hardships.skipped"] = 2 });
        album.Ready();
        album.Seed(new Dictionary<string, long> { ["events.chest"] = 1 });

        var cards = album.Sets.SelectMany(set => set.Cards).ToDictionary(card => card.Id);
        Assert.True(cards["event:goblin"].IsOpen);
        Assert.False(cards["event:chest"].IsOpen);
        Assert.False(cards["hardship:wind"].Obtainable);
        Assert.True(cards["hardship:combo"].Obtainable);
        Assert.Empty(_opened);

        Offer(album, _sets.SelectMany(set => set.Cards), mode: HardshipMode.Soft);
        Assert.All(album.Sets[0].Cards, card => Assert.False(card.Obtainable));
    }
}
