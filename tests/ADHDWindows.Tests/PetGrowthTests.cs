using System.Text.Json;
using ADHDWindows.Core.Cosmetics;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Display;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hud;
using ADHDWindows.Core.Media;
using ADHDWindows.Core.Quests;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;
using ADHDWindows.Modules.Cosmetics;
using ADHDWindows.Modules.Events.Basic;
using ADHDWindows.Modules.Pet;
using ADHDWindows.Platform;

namespace ADHDWindows.Tests;

public sealed class PetRulesTests
{
    private static readonly string[] Animations = ["idle", "happy", "eat", "sleep"];

    [Fact]
    public void Every_pet_has_pictures_for_every_age_and_every_code_has_texts()
    {
        var log = new RecordingLog();
        var data = CosmeticsRepo.Data(log);
        var rules = PetRules.Load(data, log);
        Assert.NotSame(PetRules.Default, rules);
        var texts = new TextCatalog(data, "ru", log);
        texts.Use("ru");
        foreach (var pet in CosmeticsRepo.Items(log).Where(item => item.Slot == CosmeticSlot.Pet))
        {
            foreach (var age in new[] { "baby", "adult" })
            {
                // Кадры одного возраста одинаковой ширины и высоты: иначе питомец дёргался бы у HUD.
                var frames = Animations.SelectMany(animation => pet.Animations[$"{age}.{animation}"]).ToList();
                Assert.Equal(8, frames.Count);
                Assert.Single(frames.Select(frame => (frame.Max(row => row.Length), frame.Count)).Distinct());
            }
        }

        Assert.Equal(["baby", "teen", "adult"], rules.Ages.Select(age => age.Id));
        Assert.Equal(["music", "game", "quests"], rules.Character.Traits.Select(trait => trait.Id));
        var keys = rules.Ages.Select(age => $"pet.age.{age.Id}")
            .Concat(rules.Character.Traits.Select(trait => trait.Id).Append(PetCharacter.None).SelectMany(id => new[] { $"pet.character.{id}", $"pet.character.{id}.text" }))
            .Append("stats.source.pet").Append("stats.counter.pet.finds").Append("events.booster.pet");
        Assert.All(keys, key => Assert.NotEqual(key, texts.Get(key)));
        Assert.Empty(log.Warnings);
    }

    [Fact]
    public void Growth_continues_the_old_levels_and_finds_stay_below_a_chest()
    {
        var log = new RecordingLog();
        var data = CosmeticsRepo.Data(log);
        var rules = PetRules.Load(data, log);

        // Пороги первых пяти уровней прежние: питомец из старого сохранения остаётся на своём уровне.
        Assert.Equal([1, 2, 3, 4, 5], new long[] { 0, 3, 8, 15, 25 }.Select(rules.LevelFor));
        Assert.Equal("teen", rules.AgeFor(25).Id);
        Assert.NotNull(rules.NextFor(25));
        Assert.Equal("adult", rules.AgeFor(1000).Id);
        Assert.Null(rules.NextFor(1000));

        var chest = data.TryGet<ChestSettings>("events/chests", out var chests) ? chests!.Tiers["common"].Loot.Single(item => item.Kind == "coins") : null;
        var most = rules.Ages.Max(age => age.Finds);
        foreach (var loot in rules.Character.Traits.Select(trait => trait.Loot!).Append(rules.Finds.Loot))
        {
            var coins = loot.Single(item => item.Kind == PetLootKinds.Coins);
            Assert.True(most * (coins.Min + coins.Max) / 2.0 < (chest!.Min + chest.Max) / 2.0);
        }
    }
}

public sealed class PetAbsenceTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly MemoryStore _saves = new();

    private static PresenceReading At(double hours, double idle = 0, long boot = 1, double? wall = null, bool watching = false, bool locked = false) =>
        new(TimeSpan.FromHours(hours), boot, Start.AddHours(wall ?? hours), TimeSpan.FromHours(idle), watching, locked);

    private PetAbsence Open(PresenceReading now) => new(_saves, Hour, now);

    private void Close(PresenceReading now)
    {
        var absence = Open(now);
        absence.Step(now);
        absence.Save();
    }

    [Fact]
    public void Idle_time_counts_once_and_only_when_the_player_is_back()
    {
        var absence = Open(At(1));
        Assert.Null(absence.Step(At(1.5, idle: 0.5)));
        Assert.Null(absence.Step(At(4, idle: 3)));
        Assert.Null(absence.Step(At(4, locked: true)));
        Assert.Equal(TimeSpan.FromHours(3), absence.Step(At(4)));
        Assert.Null(absence.Step(At(4)));
        Assert.Null(absence.Step(At(4.5)));
    }

    [Fact]
    public void Watching_a_film_is_not_an_absence()
    {
        var absence = Open(At(1));
        for (var time = 1.0; time < 4; time += 0.01)
        {
            Assert.Null(absence.Step(At(time, idle: time - 1, watching: true)));
        }

        Assert.Null(absence.Step(At(4)));
    }

    [Fact]
    public void Closed_program_counts_once_and_the_clock_does_not_matter_until_a_reboot()
    {
        Close(At(1));
        Assert.Null(Open(At(1.5, wall: 100)).Step(At(1.5, wall: 100)));

        var now = At(6, wall: 2);
        var absence = Open(now);
        Assert.Equal(5, absence.Step(now)!.Value.TotalHours, 3);
        absence.Save();
        Assert.Null(Open(now).Step(now));
    }

    [Fact]
    public void Moving_the_clock_forward_only_borrows_finds()
    {
        Close(At(1));

        // Перезагрузка с часами на 10 часов вперёд.
        var fake = At(0.01, boot: 2, wall: 11);
        var absence = Open(fake);
        Assert.NotNull(absence.Step(fake));
        absence.Save();

        // Часы вернули: ни перезагрузка, ни простой не дают того же времени второй раз.
        var back = At(0.01, boot: 3, wall: 1.1);
        absence = Open(back);
        Assert.Null(absence.Step(back));
        Assert.Null(absence.Step(At(3, boot: 3, wall: 4)));
        absence.Save();
        var later = At(0.01, boot: 4, wall: 10);
        absence = Open(later);
        Assert.Null(absence.Step(later));
        absence.Save();

        // Настоящее время обогнало взятое в долг.
        var real = At(0.01, boot: 5, wall: 14);
        Assert.Equal(3, Open(real).Step(real)!.Value.TotalHours, 1);
    }

    [Fact]
    public void Nobody_at_the_computer_after_a_reboot_means_the_finds_wait()
    {
        Close(At(1));
        var boot = At(0.001, boot: 2, wall: 9);
        var absence = Open(boot);
        Assert.Null(absence.Step(At(0.5, idle: 0.5, boot: 2, wall: 9.5)));
        Assert.Equal(9, absence.Step(At(1, boot: 2, wall: 10))!.Value.TotalHours, 1);
    }
}

public sealed class PetCharacterTests
{
    private static readonly DateOnly Day = new(2026, 12, 1);
    private readonly MemoryStore _saves = new();

    private PetCharacter Create()
    {
        var log = new RecordingLog();
        return new PetCharacter(PetRules.Load(CosmeticsRepo.Data(log), log).Character, _saves);
    }

    private static Dictionary<string, double> Totals(double music = 0, double game = 0, double quests = 0) =>
        new() { ["music"] = music, ["game"] = game, ["quests"] = quests };

    [Theory]
    [InlineData(10, 2, 2, "music")]
    [InlineData(2, 10, 2, "game")]
    [InlineData(2, 2, 40, "quests")]
    [InlineData(1, 1, 1, null)]
    public void Character_follows_the_strongest_habit(double music, double game, double quests, string? expected)
    {
        var character = Create();
        Assert.Equal(expected is not null, character.Update(Totals(music, game, quests), Day));
        Assert.Equal(expected, character.Current?.Id);
        Assert.Equal(expected, Create().Current?.Id);
    }

    [Fact]
    public void Character_changes_smoothly_when_habits_change()
    {
        var character = Create();
        Assert.True(character.Update(Totals(music: 20), Day));

        // Игр стало больше, но характер держится минимум три дня и не меняется от небольшого перевеса.
        Assert.False(character.Update(Totals(20, 60), Day.AddDays(1)));
        Assert.False(character.Update(Totals(20, 22), Day.AddDays(4)));
        Assert.True(character.Update(Totals(20, 30), Day.AddDays(5)));
        Assert.Equal("game", character.Current?.Id);

        // Старая музыка ушла за две недели: решают только последние привычки.
        Assert.True(character.Update(Totals(26, 30), Day.AddDays(25)));
        Assert.Equal("music", character.Current?.Id);
        Assert.True(character.Update(Totals(26, 30), Day.AddDays(60)));
        Assert.Null(character.Current);
    }

    [Fact]
    public void Habits_come_from_the_collected_statistics()
    {
        var stats = JsonSerializer.Deserialize<StatsSnapshot>("{}")! with
        {
            MediaSeconds = new Dictionary<string, double> { ["music"] = 7200, ["game"] = 3600 },
            Counters = new Dictionary<string, long> { ["quests.completed.easy"] = 3, ["quests.completed.hard"] = 2, ["quests.coins"] = 900 },
        };
        var habits = PetCharacter.Habits(stats);
        Assert.Equal(2, habits["music"]);
        Assert.Equal(1, habits["game"]);
        Assert.Equal(5, habits["quests"]);
    }
}

public sealed class PetLifeTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly TempDirectory _temp = new();
    private readonly RecordingLog _log = new();
    private readonly MemoryStore _saves = new();
    private readonly MemoryStore _settings = new();

    public void Dispose() => _temp.Dispose();

    private (CosmeticsRepo.Host Host, PetModule Pet, List<PetFound> Found) Open()
    {
        var pet = new PetModule(TimeProvider.System, () => TimeSpan.Zero);
        var host = new CosmeticsRepo.Host(_log, _saves, _settings, _temp.Combine("recovery.json"), true, new CosmeticsModule(), pet);
        var found = new List<PetFound>();
        host.Bus.Subscribe<PetFound>(found.Add);
        return (host, pet, found);
    }

    private static PresenceReading At(double hours, double idle = 0) =>
        new(TimeSpan.FromHours(hours), 1, Start.AddHours(hours), TimeSpan.FromHours(idle), false, false);

    [Fact]
    public void Finds_are_given_once_per_absence_and_saved_with_their_mark()
    {
        _saves.Set($"modules/pet/{PetModule.FoodKey}", new Dictionary<string, long> { ["pet.blob"] = 40 });
        var (host, pet, found) = Open();
        pet.LiveForTest(At(1));
        Assert.Empty(found);
        host.Dispose();

        (host, pet, found) = Open();
        var together = 0;
        var sources = new List<string>();
        host.Bus.Subscribe<CoinsEarned>(earned => sources.Add(earned.Source));
        host.Bus.Subscribe<AtomicSaveRequested>(request =>
        {
            together++;
            request.Apply();

            // Награда и отметка о возвращении меняются внутри одной записи.
            Assert.Equal(11 * 3600 * 1000, _saves.Get<PetAbsence.Seen>($"modules/pet/{PetAbsence.SaveKey}")!.UptimeMs);
        });
        pet.LiveForTest(At(11));
        pet.LiveForTest(At(11));
        var find = Assert.Single(found);
        Assert.Equal(3, find.Items.Count);
        Assert.Equal(1, together);
        Assert.All(sources, source => Assert.Equal(PetModule.FindSource, source));
        Assert.Equal(PetMood.Happy, pet.Mood);
        host.Dispose();

        (host, pet, found) = Open();
        pet.LiveForTest(At(11.5));
        Assert.Empty(found);
        host.Dispose();
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public void Grown_pet_fits_on_the_screen_when_the_hud_is_at_the_top()
    {
        _settings.Set($"modules/pet/{PetModule.IgnoreSafetySetting}", true);
        _saves.Set($"modules/pet/{PetModule.FoodKey}", new Dictionary<string, long> { ["pet.blob"] = 1000 });
        var (host, pet, _) = Open();
        var area = TestScreen.Find()?.WorkArea ?? new ScreenRect(0, 0, 1280, 720);
        host.Bus.Publish(new HudMoved(new ScreenRect(area.Left + 400, area.Top, 200, 30), true));
        CosmeticsRepo.WaitUntil(() => pet.Bounds is { } bounds && bounds.Top == area.Top && bounds.Left < area.Left + 400, "питомец у верхнего края");
        host.Dispose();
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public void Without_the_pet_nothing_is_found_and_nothing_grows()
    {
        var (host, pet, found) = Open();
        pet.LiveForTest(At(1));
        host.Bus.Publish(new PetSettingsRequested(false, PetPlace.Hud));
        pet.LiveForTest(At(2));
        pet.LiveForTest(At(12));
        Assert.Null(_saves.Get<PetAbsence.Seen>($"modules/pet/{PetAbsence.SaveKey}"));

        host.Bus.Publish(new PetSettingsRequested(true, PetPlace.Hud));
        pet.LiveForTest(At(12));
        host.Bus.Publish(new CosmeticEquipRequested(CosmeticSlot.Pet, null));
        pet.LiveForTest(At(13));
        pet.LiveForTest(At(30));
        Assert.Empty(found);
        Assert.Equal(0, pet.State().Food);
        host.Dispose();
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public void Time_together_gives_the_same_growth_as_food_and_the_pet_gets_older()
    {
        _saves.Set($"modules/pet/{PetModule.FoodKey}", new Dictionary<string, long> { ["pet.blob"] = 7 });
        _saves.Set($"modules/pet/{PetModule.TogetherKey}", new Dictionary<string, double> { ["pet.blob"] = (4 * 3600) - 8 });
        var (host, pet, _) = Open();
        var grew = new List<PetGrew>();
        host.Bus.Subscribe<PetGrew>(grew.Add);
        Assert.Equal("baby", pet.State().Age);

        // Время без человека рост не даёт, а с ним — даёт.
        var second = 1 / 3600.0;
        pet.LiveForTest(At(1));
        pet.LiveForTest(At(1.5, idle: 0.5));
        Assert.Equal(7, pet.State().Food);
        for (var step = 1; step <= 10; step++)
        {
            pet.LiveForTest(At(1.5 + (step * second)));
        }

        Assert.Equal(8, pet.State().Food);
        Assert.Equal(new PetGrew("pet.blob", 3, "teen"), Assert.Single(grew));
        Assert.Equal("teen", pet.State().Age);
        host.Dispose();
        Assert.Empty(_log.Errors);
    }

    [Fact]
    public void Character_changes_what_the_pet_does()
    {
        var (host, pet, _) = Open();
        var stats = JsonSerializer.Deserialize<StatsSnapshot>("{}")! with
        {
            MediaSeconds = new Dictionary<string, double> { ["music"] = 36000 },
            Counters = new Dictionary<string, long>(),
        };
        host.Bus.Subscribe<StatsRequested>(_ => host.Bus.Publish(new StatsChanged(stats)));
        var reactions = new List<string>();
        host.Bus.Subscribe<PetReacted>(reaction => reactions.Add(reaction.Reason));
        var changed = new List<PetCharacterChanged>();
        host.Bus.Subscribe<PetCharacterChanged>(changed.Add);

        host.Bus.Publish(new MediaTimeCounted("music", "test", 5));
        Assert.DoesNotContain("love", reactions);
        pet.LiveForTest(At(1));
        Assert.Equal("music", Assert.Single(changed).Character);
        Assert.Equal("music", pet.State().Character);
        host.Bus.Publish(new MediaTimeCounted("game", "test", 5));
        Assert.DoesNotContain("love", reactions);
        host.Bus.Publish(new MediaTimeCounted("music", "test", 5));
        Assert.Contains("love", reactions);
        host.Dispose();
        Assert.Empty(_log.Errors);
    }
}
