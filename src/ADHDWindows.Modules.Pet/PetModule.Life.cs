using System.Globalization;
using ADHDWindows.Core.Cosmetics;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Media;
using ADHDWindows.Core.Modules;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;
using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Pet;

/// <summary>Жизнь питомца: рост со временем, характер и находки. Идёт, только пока питомец есть и включён.</summary>
public sealed partial class PetModule
{
    public const string TogetherKey = "together";
    public const string FindSource = "pet";
    public const string FindCounter = "pet.finds";

    private const double LoveSeconds = 20;
    private static readonly TimeSpan LifeStep = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CharacterEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan HereFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MediaFresh = TimeSpan.FromSeconds(30);

    private readonly Func<PresenceReading>? _presence;

    /// <summary>Один шаг жизни за раз. Берётся раньше <see cref="_lock"/> и никогда наоборот.</summary>
    private readonly Lock _life = new();
    private readonly Dictionary<string, double> _together = new(StringComparer.Ordinal);
    private Timer? _lifeTimer;
    private PetAbsence? _absence;
    private PetCharacter? _character;
    private PetFinder? _finder;
    private PetTrait? _trait;
    private StatsSnapshot? _stats;
    private TimeSpan? _lastStep;
    private TimeSpan? _lastSave;
    private TimeSpan? _lastCharacter;
    private DateTimeOffset _lastLove;
    private long _lastMedia = long.MinValue / 2;
    private volatile IReadOnlyList<string> _missingCosmetics = [];
    private volatile bool _boostersWork;
    private volatile bool _alive;
    private volatile bool _stopped;

    /// <summary>Делает шаг жизни, для проверок.</summary>
    internal void LiveForTest(PresenceReading reading)
    {
        _alive = true;
        Live(reading);
    }

    private static Func<PresenceReading> SystemPresence()
    {
        // Опрос геймпадов не потокобезопасен, поэтому у этого потока свой счётчик.
        var input = new InputActivity();
        var boot = PresenceProbe.BootId();
        return () => new PresenceReading(
            PresenceProbe.Uptime, boot, DateTimeOffset.UtcNow, input.Idle(), PresenceProbe.IsDisplayHeld(), QuietDetector.IsSecureDesktop());
    }

    private void StartLife(IModuleContext context)
    {
        foreach (var (species, seconds) in context.Saves.Get<Dictionary<string, double>>(TogetherKey) ?? [])
        {
            _together[species] = Math.Max(0, seconds);
        }

        _finder = new PetFinder(_rules.Finds, Random.Shared);
        _character = new PetCharacter(_rules.Character, context.Saves);
        _trait = _character.Current;

        var events = context.Events;
        events.Subscribe<StatsChanged>(change => Volatile.Write(ref _stats, change.Snapshot));
        events.Subscribe<CosmeticsAvailable>(available => _missingCosmetics = available.ChestCodes ?? available.Codes);
        events.Subscribe<BoostersChanged>(_ => _boostersWork = true);
        events.Subscribe<MediaTimeCounted>(OnMedia);
        events.Subscribe<PetFindTestRequested>(request =>
        {
            if (context.DeveloperMode)
            {
                lock (_life)
                {
                    BringFinds(request.Absence);
                }
            }
        });

        // Вид питомца и остальные модули известны, только когда запущены все.
        events.Subscribe<AppStarted>(_ => _alive = true);
        events.Subscribe<ProgressReset>(_ => _alive = true);
        if (_presence is { } presence)
        {
            _lifeTimer = new Timer(_ => OnLifeTimer(presence), null, LifeStep, LifeStep);
        }
    }

    private void StopLife()
    {
        _lifeTimer?.Dispose();
        lock (_life)
        {
            _stopped = true;
            if (_absence is not null)
            {
                SaveLife();
            }
        }
    }

    private void OnLifeTimer(Func<PresenceReading> presence)
    {
        // Долгий шаг не копит очередь из следующих.
        if (!_life.TryEnter())
        {
            return;
        }

        try
        {
            Live(presence());
        }
        catch (Exception exception)
        {
            OnError(exception);
        }
        finally
        {
            _life.Exit();
        }
    }

    private void Live(PresenceReading reading)
    {
        lock (_life)
        {
            if (!_alive || _stopped)
            {
                return;
            }

            var context = _context!;
            string? species;
            lock (_lock)
            {
                species = _enabled ? _species?.Code : null;
            }

            if (species is null)
            {
                // Без питомца никто ничего не ищет, и после включения отсчёт начинается заново.
                _absence = null;
                _lastStep = null;
                context.Saves.Remove(PetAbsence.SaveKey);
                return;
            }

            var mediaAge = reading.Uptime.Ticks - Interlocked.Read(ref _lastMedia);
            if (mediaAge >= 0 && mediaAge < MediaFresh.Ticks)
            {
                reading = reading with { Watching = true };
            }

            _absence ??= new PetAbsence(context.Saves, TimeSpan.FromMinutes(_rules.Finds.AbsenceMinutes[0]), reading);
            if (_absence.Step(reading) is { } away)
            {
                BringFinds(away);
            }

            var step = reading.Uptime - (_lastStep ?? reading.Uptime);
            _lastStep = reading.Uptime;
            if (step > TimeSpan.Zero && _absence.IsHere(reading, HereFor))
            {
                SpendTime(species, (step < MaxStep ? step : MaxStep).TotalSeconds);
            }

            if (_lastCharacter is null || reading.Uptime - _lastCharacter >= CharacterEvery)
            {
                _lastCharacter = reading.Uptime;
                UpdateCharacter(species);
            }

            if (_lastSave is null || reading.Uptime - _lastSave >= SaveEvery)
            {
                _lastSave = reading.Uptime;
                SaveLife();
            }
        }
    }

    private void SaveLife()
    {
        _absence!.Save();
        _context!.Saves.Set(TogetherKey, _together);
    }

    /// <summary>Время вместе идёт в те же очки роста, что и еда: второго счётчика нет.</summary>
    private void SpendTime(string species, double seconds)
    {
        var total = _together.GetValueOrDefault(species) + seconds;
        var needed = _rules.GrowthHours * 3600;
        if (total < needed)
        {
            _together[species] = total;
            return;
        }

        _together[species] = total - needed;
        PetGrew? grew;
        lock (_lock)
        {
            grew = GrowLocked(species);
        }

        SaveLife();
        _context!.Events.Publish(new SaveRequested());
        Announce(grew);
        Publish();
    }

    /// <summary>Прибавляет очко роста. Возвращает событие, если питомец перешёл на новый уровень.</summary>
    private PetGrew? GrowLocked(string species)
    {
        var before = _food.GetValueOrDefault(species);
        var after = before + 1;
        _food[species] = after;
        _context!.Saves.Set(FoodKey, new Dictionary<string, long>(_food));
        var level = _rules.LevelFor(after);
        if (level == _rules.LevelFor(before))
        {
            return null;
        }

        var age = _rules.AgeFor(after).Id;
        return new PetGrew(species, level, age == _rules.AgeFor(before).Id ? null : age);
    }

    private void Announce(PetGrew? grew)
    {
        if (grew is not null)
        {
            _context!.Log.Info($"Питомец вырос: {grew.Species}, уровень {grew.Level}{(grew.Age is null ? string.Empty : $", возраст {grew.Age}")}");
            _context.Events.Publish(grew);
        }
    }

    private void UpdateCharacter(string species)
    {
        var context = _context!;
        context.Events.Publish(new StatsRequested());
        if (Volatile.Read(ref _stats) is not { } stats
            || !_character!.Update(PetCharacter.Habits(stats), DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))
        {
            return;
        }

        var trait = _character.Current;
        lock (_lock)
        {
            _trait = trait;
        }

        var id = trait?.Id ?? PetCharacter.None;
        context.Log.Info($"Характер питомца: {id}");
        context.Events.Publish(new SaveRequested());
        context.Events.Publish(new PetCharacterChanged(species, id));
        Publish();
    }

    /// <summary>Выдаёт находки. Награды и отметка о возвращении пишутся на диск вместе, поэтому сбой не выдаст их дважды.</summary>
    private void BringFinds(TimeSpan away)
    {
        var context = _context!;
        string? species;
        PetAge age;
        PetTrait? trait;
        lock (_lock)
        {
            species = _enabled ? _species?.Code : null;
            age = _rules.AgeFor(species is null ? 0 : _food.GetValueOrDefault(species));
            trait = _trait;
        }

        var count = species is null ? 0 : _finder!.Count(away, age);
        if (count == 0)
        {
            return;
        }

        context.Events.Publish(new CosmeticsAvailableRequested());
        context.Events.Publish(new BoostersRequested());
        var cosmetics = _missingCosmetics;
        var items = new List<string>();
        SaveTogether(() =>
        {
            foreach (var loot in _finder!.Roll(count, trait, _boostersWork, cosmetics.Count > 0))
            {
                items.Add(Give(context, loot, cosmetics));
            }

            _absence?.Save();
        });
        if (items.Count == 0)
        {
            return;
        }

        var text = string.Join(", ", items);
        context.Log.Info($"Находки питомца за {away.TotalMinutes:0} мин отсутствия: {text}");
        context.Events.Publish(new StatCounted(FindCounter, items.Count));
        context.Events.Publish(new FeedPosted("heart", context.Texts.Get("feed.pet.found", text)));
        context.Events.Publish(new PetFound(species!, away, items));
        React(PetMood.Happy, "find");
    }

    private static string Give(IModuleContext context, PetLoot loot, IReadOnlyList<string> cosmetics)
    {
        switch (loot.Kind)
        {
            case PetLootKinds.Booster:
                context.Events.Publish(new BoosterGrantRequested(FindSource, loot.Multiplier, TimeSpan.FromMinutes(loot.Minutes)));
                return context.Texts.Get(
                    "pet.found.booster",
                    loot.Multiplier.ToString("0.##", CultureInfo.CurrentCulture),
                    loot.Minutes.ToString("0.#", CultureInfo.CurrentCulture));
            case PetLootKinds.Cosmetic:
                var code = cosmetics[Random.Shared.Next(cosmetics.Count)];
                context.Events.Publish(new CosmeticGrantRequested(code, FindSource));
                return context.Texts.Get("pet.found.cosmetic", context.Texts.Get($"cosmetics.{code}.title"));
            default:
                // Находка — мелочь на удачу, а не доход: множители на неё не действуют.
                var coins = context.Economy.EarnExact(FindSource, Random.Shared.NextInt64(loot.Min, loot.Max + 1));
                return context.Texts.Get("pet.found.coins", CoinFormat.Short(coins));
        }
    }

    private void SaveTogether(Action apply)
    {
        var done = false;
        _context!.Events.Publish(new AtomicSaveRequested(() =>
        {
            done = true;
            apply();
        }));
        if (!done)
        {
            apply();
        }
    }

    private void OnMedia(MediaTimeCounted counted)
    {
        // Музыка играет и в пустой комнате, а видео и игры хронометраж засчитывает только вместе с человеком.
        if (counted.Source != "music")
        {
            Interlocked.Exchange(ref _lastMedia, PresenceProbe.Uptime.Ticks);
        }

        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            if (_trait?.Loves != counted.Source || _mood != PetMood.Idle || (now - _lastLove).Duration().TotalSeconds < LoveSeconds)
            {
                return;
            }

            _lastLove = now;
        }

        React(PetMood.Happy, "love");
    }
}
