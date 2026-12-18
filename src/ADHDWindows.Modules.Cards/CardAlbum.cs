using ADHDWindows.Core.Cards;
using ADHDWindows.Core.Cosmetics;
using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.RandomEvents;
using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Storage;

namespace ADHDWindows.Modules.Cards;

/// <summary>
/// Коллекция карточек. Список карточек — это список усложнений и событий, которые прислали планировщики, поэтому
/// новый модуль получает карточку сам. Наборы из данных только раскладывают карточки по темам, а карточка без темы
/// попадает в «Разное». Методы можно вызывать из любого потока.
/// </summary>
public sealed class CardAlbum
{
    public const string OpenedKey = "opened";
    public const string CompletedKey = "sets";
    public const string SeededKey = "seeded";

    /// <summary>Набор для карточек, у которых нет темы. Награды за него нет: он может вырасти в любой момент.</summary>
    public const string OtherSet = "other";

    private const string EventCounterPrefix = "events.";

    private readonly IReadOnlyList<CardSet> _sets;
    private readonly IEconomy _economy;
    private readonly IEventBus _events;
    private readonly IKeyValueStore _saves;
    private readonly TextCatalog _texts;
    private readonly TimeProvider _clock;
    private readonly ILog _log;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _opened;
    private readonly Dictionary<string, DateTimeOffset> _completed;
    private bool _seeded;
    private bool _ready;
    private HardshipStatus? _hardships;
    private RandomEventStatus? _randomEvents;
    private string? _published;

    public CardAlbum(IReadOnlyList<CardSet> sets, IEconomy economy, IEventBus events, IKeyValueStore saves, TextCatalog texts, TimeProvider clock, ILog log)
    {
        _sets = sets;
        _economy = economy;
        _events = events;
        _saves = saves;
        _texts = texts;
        _clock = clock;
        _log = log;
        _opened = new Dictionary<string, DateTimeOffset>(saves.Get<Dictionary<string, DateTimeOffset>>(OpenedKey) ?? [], StringComparer.Ordinal);
        _completed = new Dictionary<string, DateTimeOffset>(saves.Get<Dictionary<string, DateTimeOffset>>(CompletedKey) ?? [], StringComparer.Ordinal);
        _seeded = saves.Get<bool>(SeededKey);
    }

    public IReadOnlyList<CardSetView> Sets
    {
        get
        {
            lock (_lock)
            {
                return SetsLocked();
            }
        }
    }

    /// <summary>
    /// События, пройденные до появления карточек: статистика помнит их поимённо. Срабатывает один раз и без уведомлений.
    /// Об усложнениях статистика хранит только общее число, поэтому они начинаются с нуля.
    /// </summary>
    public void Seed(IReadOnlyDictionary<string, long> counters)
    {
        lock (_lock)
        {
            if (_seeded)
            {
                return;
            }

            _seeded = true;
            _saves.Set(SeededKey, true);
            foreach (var (key, count) in counters)
            {
                if (count > 0 && key.StartsWith(EventCounterPrefix, StringComparison.Ordinal) && key.IndexOf('.', EventCounterPrefix.Length) < 0)
                {
                    _opened.TryAdd(CardCodes.EventPrefix + key[EventCounterPrefix.Length..], _clock.GetUtcNow());
                }
            }

            _saves.Set(OpenedKey, _opened);
        }

        Publish();
    }

    /// <summary>Все модули запущены и назвали свои усложнения и события: можно проверять наборы.</summary>
    public void Ready()
    {
        lock (_lock)
        {
            _ready = true;
        }

        var sets = Sets;
        _log.Info($"Карточек: {sets.Sum(set => set.Cards.Count)}, открыто {sets.Sum(set => set.OpenCount)}, без набора {sets.Where(set => set.Id == OtherSet).Sum(set => set.Cards.Count)}");
        CompleteSets();
        Publish();
    }

    public void OnHardshipStatus(HardshipStatus status)
    {
        lock (_lock)
        {
            _hardships = status;
        }

        PublishIfChanged();
    }

    public void OnRandomEventStatus(RandomEventStatus status)
    {
        lock (_lock)
        {
            _randomEvents = status;
        }

        PublishIfChanged();
    }

    /// <summary>Комбо открывает карточки обоих усложнений и свою. Пропущенное и снятое не открывает ничего.</summary>
    public void OnHardshipEnded(HardshipEnded ended)
    {
        if (ended.Reason != HardshipEndReason.Survived)
        {
            return;
        }

        var ids = ended.Hardship.Ids.ToList();
        if (ended.Hardship.IsCombo)
        {
            ids.Add(HardshipInfo.ComboId);
        }

        Open([.. ids.Select(id => CardCodes.HardshipPrefix + id)]);
    }

    public void OnRandomEventEnded(RandomEventEnded ended)
    {
        if (ended.Reason == RandomEventEndReason.Completed)
        {
            Open([CardCodes.EventPrefix + ended.Event.Id]);
        }
    }

    public void Publish()
    {
        lock (_lock)
        {
            _published = null;
        }

        PublishIfChanged();
    }

    private void Open(IReadOnlyList<string> ids)
    {
        List<string> fresh;
        lock (_lock)
        {
            var now = _clock.GetUtcNow();
            fresh = [.. ids.Where(id => _opened.TryAdd(id, now))];
            if (fresh.Count == 0)
            {
                return;
            }

            _saves.Set(OpenedKey, _opened);
        }

        _events.Publish(new SaveRequested());
        Publish();
        var cards = Sets.SelectMany(set => set.Cards).ToList();
        foreach (var card in fresh.Select(id => cards.FirstOrDefault(card => card.Id == id)).OfType<CardView>())
        {
            _log.Info($"Открыта карточка {card.Id}");
            _events.Publish(new CardOpened(card));
            _events.Publish(new FeedPosted(card.Icon, _texts.Get("feed.card.opened", card.Title)));
        }

        CompleteSets();
    }

    private void CompleteSets()
    {
        foreach (var set in Sets.Where(IsFull).ToList())
        {
            long earned = 0;
            var paid = false;
            Atomically(() =>
            {
                lock (_lock)
                {
                    // Отметка ставится раньше выплаты: второй поток уже не заплатит ещё раз.
                    if (!_completed.TryAdd(set.Id, _clock.GetUtcNow()))
                    {
                        return;
                    }

                    _saves.Set(CompletedKey, _completed);
                }

                paid = true;
                earned = _economy.Earn(CardCodes.Source, set.Reward);
                if (set.Cosmetic is { } cosmetic)
                {
                    _events.Publish(new CosmeticGrantRequested(cosmetic, CardCodes.Source));
                }
            });

            if (paid)
            {
                _log.Info($"Собран набор {set.Id}: +{earned}, косметика {set.Cosmetic ?? "нет"}");
                Publish();
                _events.Publish(new CardSetCompleted(Sets.First(item => item.Id == set.Id), earned));
                _events.Publish(new FeedPosted(set.Icon, _texts.Get("feed.card.set", set.Title)));
                _events.Publish(new SoundCueRequested("achievement"));
            }
        }
    }

    private bool IsFull(CardSetView set)
    {
        lock (_lock)
        {
            // Пока не ответили оба планировщика, в наборе видны не все карточки.
            return _ready && _hardships is not null && _randomEvents is not null
                && set.Completed is null
                && set.Id != OtherSet
                && set.Cards.Count >= _sets.First(item => item.Id == set.Id).Cards.Count
                && set.Cards.All(card => card.IsOpen);
        }
    }

    private void PublishIfChanged()
    {
        CardsChanged change;
        lock (_lock)
        {
            if (!_ready)
            {
                return;
            }

            change = new CardsChanged(SetsLocked());
            var signature = string.Join(';', change.Sets.Select(set => $"{set.Id}:{set.Completed}:{string.Join(',', set.Cards)}"));
            if (signature == _published)
            {
                return;
            }

            _published = signature;
        }

        _events.Publish(change);
    }

    private List<CardSetView> SetsLocked()
    {
        var cards = CardsLocked().ToDictionary(card => card.Id, StringComparer.Ordinal);
        var result = new List<CardSetView>();
        foreach (var set in _sets)
        {
            var own = new List<CardView>();
            foreach (var id in set.Cards)
            {
                if (cards.Remove(id, out var card))
                {
                    own.Add(card);
                }
            }

            if (own.Count > 0)
            {
                result.Add(View(set.Id, set.Icon, own, set.Reward, set.Cosmetic));
            }
        }

        if (cards.Count > 0)
        {
            result.Add(View(OtherSet, "quest", [.. cards.Values], 0, null));
        }

        return result;
    }

    private CardSetView View(string id, string icon, IReadOnlyList<CardView> cards, long reward, string? cosmetic) =>
        new(id, _texts.Get($"cards.set.{id}"), icon, cards, reward, cosmetic, _completed.TryGetValue(id, out var when) ? when : null);

    private IEnumerable<CardView> CardsLocked()
    {
        foreach (var entry in _hardships?.Hardships ?? [])
        {
            var info = entry.Hardship;
            var allowed = entry.Enabled && _hardships!.Mode switch
            {
                HardshipMode.Off => false,
                HardshipMode.Soft => info.Level == HardshipLevel.Easy && info.Id != HardshipInfo.ComboId,
                _ => true,
            };
            yield return Card(CardCodes.HardshipPrefix, "hardships", info.Id, "warning", allowed);
        }

        foreach (var entry in _randomEvents?.Events ?? [])
        {
            yield return Card(
                CardCodes.EventPrefix,
                "events",
                entry.Event.Id,
                "star",
                entry.Event.Manual || (entry.Enabled && _randomEvents!.Frequency != RandomEventFrequency.Off));
        }
    }

    private CardView Card(string prefix, string texts, string id, string fallbackIcon, bool allowed)
    {
        DateTimeOffset? opened = _opened.TryGetValue(prefix + id, out var when) ? when : null;
        return new CardView(
            prefix + id,
            _texts.Get($"{texts}.{id}.title"),
            _texts.Get($"{texts}.{id}.text"),
            $"card_{id}",
            fallbackIcon,
            opened,
            allowed);
    }

    /// <summary>Награда и отметка о ней попадают на диск одной записью.</summary>
    private void Atomically(Action apply)
    {
        var done = false;
        _events.Publish(new AtomicSaveRequested(() =>
        {
            done = true;
            apply();
        }));
        if (!done)
        {
            apply();
        }
    }
}
