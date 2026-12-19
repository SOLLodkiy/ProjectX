using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Hardships;
using ADHDWindows.Core.Logging;

namespace ADHDWindows.Modules.Hardships;

/// <summary>
/// Длительность одного уровня сложности: случайная между <paramref name="Min"/> и <paramref name="Max"/> секундами.
/// <paramref name="Skip"/> — цена пропуска в монетках.
/// </summary>
public sealed record LevelRules(double Min, double Max, decimal Bonus, long Skip = 0);

/// <summary>Режим: множитель дохода, во сколько раз чаще усложнения и веса уровней «лёгкое, среднее, сложное».</summary>
public sealed record ModeRules(decimal Multiplier, double Frequency, double[] Weights);

/// <summary>
/// Комбо из двух лёгких усложнений: длительность в секундах, бонус, цена пропуска и доля запусков по режимам
/// (0,1 — каждый десятый). В режиме, которого нет в <paramref name="Chance"/>, комбо не бывает.
/// </summary>
public sealed record ComboRules(double Min, double Max, decimal Bonus, long Skip, IReadOnlyDictionary<HardshipMode, double> Chance)
{
    public static ComboRules Default { get; } = new(
        180,
        180,
        60,
        200,
        new Dictionary<HardshipMode, double> { [HardshipMode.Normal] = 0.1, [HardshipMode.Hardcore] = 0.1 });

    public double ChanceIn(HardshipMode mode) => Chance.GetValueOrDefault(mode);

    internal bool IsValid =>
        Min > 0 && Max >= Min && Bonus >= 0 && Skip > 0 && Chance is not null && Chance.Values.All(chance => chance is >= 0 and <= 1);
}

/// <summary>
/// Правила планировщика из data/hardships/rules.json. Если файла нет или он неверный, действуют значения из идеи 009.
/// </summary>
public sealed record HardshipRules(
    double IntervalMinutes,
    double SpreadMinutes,
    double WarningSeconds,
    double PostponeMinutes,
    double FirstDelayMinutes,
    IReadOnlyDictionary<HardshipLevel, LevelRules> Levels,
    IReadOnlyDictionary<HardshipMode, ModeRules> Modes,
    ComboRules Combo)
{
    public const string DataKey = "hardships/rules";

    public static HardshipRules Default { get; } = new(
        IntervalMinutes: 12,
        SpreadMinutes: 4,
        WarningSeconds: 10,
        PostponeMinutes: 3,
        FirstDelayMinutes: 2,
        new Dictionary<HardshipLevel, LevelRules>
        {
            [HardshipLevel.Easy] = new(300, 300, 15, 60),
            [HardshipLevel.Medium] = new(120, 180, 25, 120),
            [HardshipLevel.Hard] = new(45, 60, 40, 200),
        },
        new Dictionary<HardshipMode, ModeRules>
        {
            [HardshipMode.Off] = new(0.5m, 0, [0, 0, 0]),
            [HardshipMode.Soft] = new(0.75m, 1, [1, 0, 0]),
            [HardshipMode.Normal] = new(1m, 1, [3, 2, 1]),
            [HardshipMode.Hardcore] = new(1.5m, 1.6, [1, 2, 3]),
        },
        ComboRules.Default);

    public ModeRules For(HardshipMode mode) => Modes.TryGetValue(mode, out var rules) ? rules : Default.Modes[mode];

    /// <summary>Правила усложнения: у комбо они свои, у остальных — по уровню.</summary>
    public LevelRules For(HardshipInfo hardship) =>
        hardship.IsCombo ? new LevelRules(Combo.Min, Combo.Max, Combo.Bonus, Combo.Skip) : For(hardship.Level);

    public LevelRules For(HardshipLevel level) => Levels.TryGetValue(level, out var rules) ? rules : Default.Levels[level];

    /// <summary>Правила из данных. Пропущенные значения берутся по умолчанию, неверные — тоже, с записью в журнал.</summary>
    public static HardshipRules Load(GameData data, ILog log)
    {
        if (!data.TryGet<HardshipRules>(DataKey, out var loaded) || loaded is null)
        {
            log.Warn($"Нет правил усложнений {DataKey}, действуют значения по умолчанию");
            return Default;
        }

        var levels = new Dictionary<HardshipLevel, LevelRules>(Default.Levels);
        foreach (var (level, rules) in loaded.Levels ?? new Dictionary<HardshipLevel, LevelRules>())
        {
            if (rules is { Min: > 0 } && rules.Max >= rules.Min && rules.Bonus >= 0)
            {
                // Пропуск не бывает бесплатным: без цены действует обычная.
                levels[level] = rules.Skip > 0 ? rules : rules with { Skip = Default.Levels[level].Skip };
            }
            else
            {
                log.Error($"Неверная длительность усложнений уровня {level}, действует значение по умолчанию");
            }
        }

        var modes = new Dictionary<HardshipMode, ModeRules>(Default.Modes);
        foreach (var (mode, rules) in loaded.Modes ?? new Dictionary<HardshipMode, ModeRules>())
        {
            if (rules is { Multiplier: > 0, Frequency: >= 0, Weights.Length: 3 } && rules.Weights.All(weight => weight >= 0))
            {
                modes[mode] = rules;
            }
            else
            {
                log.Error($"Неверные правила режима усложнений {mode}, действует значение по умолчанию");
            }
        }

        var combo = loaded.Combo ?? ComboRules.Default;
        if (!combo.IsValid)
        {
            log.Error("Неверные правила комбо, действуют значения по умолчанию");
            combo = ComboRules.Default;
        }

        var spread = PriceSpread.Load(data, log);
        foreach (var (level, rules) in levels.ToList())
        {
            levels[level] = rules with { Skip = spread.Apply($"hardship:skip:{level}", rules.Skip) };
        }

        combo = combo with { Skip = spread.Apply("hardship:skip:combo", combo.Skip) };
        return new HardshipRules(
            Positive(loaded.IntervalMinutes, Default.IntervalMinutes),
            loaded.SpreadMinutes >= 0 ? loaded.SpreadMinutes : Default.SpreadMinutes,
            loaded.WarningSeconds >= 0 ? loaded.WarningSeconds : Default.WarningSeconds,
            Positive(loaded.PostponeMinutes, Default.PostponeMinutes),
            loaded.FirstDelayMinutes >= 0 ? loaded.FirstDelayMinutes : Default.FirstDelayMinutes,
            levels,
            modes,
            combo);
    }

    private static double Positive(double value, double fallback) => value > 0 ? value : fallback;
}
