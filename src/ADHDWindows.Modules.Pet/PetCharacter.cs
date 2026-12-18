using ADHDWindows.Core.Stats;
using ADHDWindows.Core.Storage;

namespace ADHDWindows.Modules.Pet;

/// <summary>
/// Характер питомца по привычкам игрока. Привычки берутся из уже собранной статистики: раз в день запоминаются её итоги,
/// и характер считается по разнице с итогами двухнедельной давности. Он один на всех питомцев. Не потокобезопасен.
/// </summary>
public sealed class PetCharacter
{
    public const string SaveKey = "character";

    /// <summary>Характер ещё не сложился.</summary>
    public const string None = "none";

    private const string QuestPrefix = "quests.completed.";

    private readonly PetCharacterRules _rules;
    private readonly IKeyValueStore _saves;
    private readonly State _state;

    public PetCharacter(PetCharacterRules rules, IKeyValueStore saves)
    {
        _rules = rules;
        _saves = saves;
        _state = saves.Get<State>(SaveKey) ?? new State();
    }

    /// <summary>Нынешний характер, null — ещё не сложился.</summary>
    public PetTrait? Current => _rules.Traits.FirstOrDefault(trait => trait.Id == _state.Trait);

    /// <summary>Привычки за всё время: часы музыки, видео и игр и число выполненных заданий.</summary>
    public static Dictionary<string, double> Habits(StatsSnapshot stats) => new(StringComparer.Ordinal)
    {
        ["music"] = stats.MediaSeconds.GetValueOrDefault("music") / 3600,
        ["video"] = stats.MediaSeconds.GetValueOrDefault("video") / 3600,
        ["game"] = stats.MediaSeconds.GetValueOrDefault("game") / 3600,
        ["quests"] = stats.Counters.Where(pair => pair.Key.StartsWith(QuestPrefix, StringComparison.Ordinal)).Sum(pair => (double)pair.Value),
    };

    /// <summary>Учитывает свежие итоги статистики. True — характер сменился.</summary>
    public bool Update(IReadOnlyDictionary<string, double> totals, DateOnly today)
    {
        // Записи из будущего остались от перевода часов.
        var changed = _state.Samples.RemoveAll(sample => sample.Date > today) > 0;
        if (_state.Samples.Count == 0)
        {
            // Первое время считается вся история игрока: иначе характер появился бы только через две недели.
            _state.Samples.Add(new Sample(today.AddDays(-1), []));
            changed = true;
        }

        if (_state.Samples[^1].Date < today)
        {
            _state.Samples.Add(new Sample(today, new Dictionary<string, double>(totals)));
            changed = true;
        }

        var start = today.AddDays(-_rules.WindowDays);
        while (_state.Samples.Count > 1 && _state.Samples[1].Date <= start)
        {
            _state.Samples.RemoveAt(0);
            changed = true;
        }

        var past = _state.Samples[0].Totals;
        double Score(PetTrait trait) =>
            trait.Points.Sum(pair => Math.Max(0, totals.GetValueOrDefault(pair.Key) - past.GetValueOrDefault(pair.Key)) * pair.Value);

        var current = Current;
        var best = _rules.Traits.Where(trait => Score(trait) >= _rules.MinScore).MaxBy(Score);
        var settled = current is not null && _state.Since <= today && today.DayNumber - _state.Since.DayNumber < _rules.MinDays;
        var switched = best?.Id != current?.Id && !settled
            && (best is null || current is null || Score(best) >= Score(current) * _rules.Lead);
        if (switched)
        {
            _state.Trait = best?.Id ?? None;
            _state.Since = today;
            changed = true;
        }

        if (changed)
        {
            _saves.Set(SaveKey, _state);
        }

        return switched;
    }

    public sealed class State
    {
        public string Trait { get; set; } = None;

        public DateOnly Since { get; set; }

        public List<Sample> Samples { get; set; } = [];
    }

    /// <summary>Итоги статистики на первый взгляд в этот день.</summary>
    public sealed record Sample(DateOnly Date, Dictionary<string, double> Totals);
}
