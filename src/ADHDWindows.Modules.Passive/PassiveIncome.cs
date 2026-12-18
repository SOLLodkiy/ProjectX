using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Storage;
using ADHDWindows.Core.Upgrades;

namespace ADHDWindows.Modules.Passive;

/// <summary>
/// Доход за набор текста, за включённую программу и проценты с накоплений. Без купленных улучшений ничего не приносит.
/// Не потокобезопасен: вызывается из одного рабочего потока.
/// </summary>
public sealed class PassiveIncome(IEconomy economy, IKeyValueStore saves)
{
    public const string TypingSource = "typing";
    public const string PassiveSource = "passive";
    public const string InterestSource = "interest";

    /// <summary>Эффект: монетка за каждые <c>per</c> нажатий клавиш.</summary>
    public const string TypingEffect = "keyboard.typing";

    /// <summary>Эффект: если печатать дольше <c>minutes</c> минут без пауз, набор приносит на <c>percent</c> процентов за уровень больше.</summary>
    public const string SessionEffect = "keyboard.session";

    /// <summary>Эффект: <c>amount</c> монеток в минуту за уровень, пока программа включена.</summary>
    public const string GeneratorEffect = "passive.generator";

    /// <summary>Эффект: раз в час <c>percent</c> процентов баланса за уровень, но не больше <c>cap</c> монеток за уровень.</summary>
    public const string InterestEffect = "passive.interest";

    public const string InterestSave = "interestSeconds";

    /// <summary>Быстрее не печатает никто: лишнее — макрос клавиатуры.</summary>
    public const int MaxKeysPerSecond = 15;

    /// <summary>Пауза, после которой сеанс набора начинается заново.</summary>
    public static readonly TimeSpan SessionPause = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan InterestPeriod = TimeSpan.FromHours(1);

    /// <summary>Промежуток длиннее — компьютер спал, это время не оплачивается.</summary>
    private static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan GeneratorPeriod = TimeSpan.FromMinutes(1);

    private IReadOnlyList<UpgradeLevel> _owned = [];
    private double _keys;
    private TimeSpan _session;
    private TimeSpan _silence = SessionPause;
    private TimeSpan _generator;
    private TimeSpan _interest = TimeSpan.FromSeconds(Math.Clamp(saves.Get<double>(InterestSave), 0, InterestPeriod.TotalSeconds));

    /// <summary>Куплен ли доход за набор текста: без него клавиатура не слушается вовсе.</summary>
    public static bool NeedsKeyboard(IReadOnlyList<UpgradeLevel> owned) => UpgradeEffects.Of(owned, TypingEffect).Any();

    public void Apply(IReadOnlyList<UpgradeLevel> owned) => _owned = owned;

    /// <summary>Шаг примерно раз в секунду. <paramref name="keys"/> — нажатий за этот шаг.</summary>
    public void Tick(TimeSpan elapsed, int keys)
    {
        if (elapsed <= TimeSpan.Zero)
        {
            return;
        }

        var step = elapsed > MaxStep ? MaxStep : elapsed;
        Type(elapsed, step, keys);
        Generate(step);
        Accrue(step);
    }

    private void Type(TimeSpan elapsed, TimeSpan step, int keys)
    {
        _silence = keys > 0 ? TimeSpan.Zero : _silence + elapsed;
        _session = _silence < SessionPause ? _session + step : TimeSpan.Zero;

        var per = UpgradeEffects.Of(_owned, TypingEffect).Select(item => (double)item.Upgrade.Number("per", 25)).DefaultIfEmpty(0).Min();
        if (per <= 0 || keys <= 0)
        {
            return;
        }

        _keys += Math.Min(keys, Math.Max(1, MaxKeysPerSecond * step.TotalSeconds));
        var coins = Math.Floor(_keys / per);
        if (coins < 1)
        {
            return;
        }

        _keys -= coins * per;
        var bonus = UpgradeEffects.Of(_owned, SessionEffect)
            .Where(item => _session.TotalMinutes >= (double)item.Upgrade.Number("minutes", 10))
            .Sum(item => item.Level * item.Upgrade.Number("percent") / 100);
        economy.Earn(TypingSource, (decimal)coins * (1 + Math.Max(0, bonus)));
    }

    private void Generate(TimeSpan step)
    {
        var rate = UpgradeEffects.Total(_owned, GeneratorEffect, "amount");
        if (rate <= 0)
        {
            _generator = TimeSpan.Zero;
            return;
        }

        _generator += step;
        if (_generator >= GeneratorPeriod)
        {
            _generator -= GeneratorPeriod;
            economy.Earn(PassiveSource, rate);
        }
    }

    private void Accrue(TimeSpan step)
    {
        var percent = UpgradeEffects.Total(_owned, InterestEffect, "percent");
        if (percent <= 0)
        {
            return;
        }

        var before = (int)_interest.TotalMinutes;
        _interest += step;
        if (_interest >= InterestPeriod)
        {
            _interest -= InterestPeriod;
            var amount = Math.Min(economy.Balance * percent / 100, UpgradeEffects.Total(_owned, InterestEffect, "cap"));
            if (amount > 0)
            {
                economy.Earn(InterestSource, amount);
            }
        }

        // Час складывается из нескольких запусков программы, поэтому раз в минуту запоминается.
        if ((int)_interest.TotalMinutes != before)
        {
            saves.Set(InterestSave, _interest.TotalSeconds);
        }
    }
}
