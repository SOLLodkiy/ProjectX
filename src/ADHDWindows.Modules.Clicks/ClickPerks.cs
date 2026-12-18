using ADHDWindows.Core.Input;
using ADHDWindows.Core.Upgrades;

namespace ADHDWindows.Modules.Clicks;

/// <summary>Купленные свойства кликов. Неизменяемы: покупка заменяет их целиком.</summary>
public sealed record ClickPerks(
    decimal CriticalChance,
    decimal CriticalMultiplier,
    decimal ComboBonus,
    int ComboAfter,
    double WheelNotchesPerCoin)
{
    /// <summary>Эффект: каждый клик с шансом <c>percent</c> процентов за уровень приносит в <c>multiplier</c> раз больше.</summary>
    public const string CriticalEffect = "clicks.critical";

    /// <summary>Эффект: множитель критического клика больше на <c>amount</c> за уровень.</summary>
    public const string CriticalPowerEffect = "clicks.criticalPower";

    /// <summary>Эффект: после <c>after</c> кликов подряд без пауз каждый следующий приносит на <c>percent</c> процентов за уровень больше.</summary>
    public const string ComboEffect = "clicks.combo";

    private const decimal DefaultMultiplier = 10;
    private const int DefaultComboAfter = 10;
    private const int DefaultNotches = 20;

    public static ClickPerks None { get; } = new(0, DefaultMultiplier, 0, DefaultComboAfter, 0);

    public static ClickPerks From(IReadOnlyList<UpgradeLevel> owned)
    {
        var multiplier = UpgradeEffects.Of(owned, CriticalEffect)
            .Select(item => item.Upgrade.Number("multiplier", DefaultMultiplier))
            .DefaultIfEmpty(DefaultMultiplier)
            .Max();
        return new ClickPerks(
            Math.Clamp(UpgradeEffects.Total(owned, CriticalEffect, "percent") / 100, 0, 1),
            Math.Max(1, multiplier + UpgradeEffects.Total(owned, CriticalPowerEffect, "amount")),
            Math.Max(0, UpgradeEffects.Total(owned, ComboEffect, "percent") / 100),
            (int)UpgradeEffects.Of(owned, ComboEffect)
                .Select(item => item.Upgrade.Number("after", DefaultComboAfter))
                .DefaultIfEmpty(DefaultComboAfter)
                .Min(),
            (double)UpgradeEffects.Of(owned, ClicksModule.WheelEffect)
                .Select(item => Math.Max(1, item.Upgrade.Number("per", DefaultNotches)))
                .DefaultIfEmpty(0)
                .Min());
    }
}

/// <summary>Серия кликов без пауз длиннее секунды. Не потокобезопасна.</summary>
public sealed class ClickCombo
{
    public static readonly TimeSpan MaxPause = TimeSpan.FromSeconds(1);

    private TimeSpan? _last;
    private int _count;

    /// <summary>Засчитывает клик и возвращает множитель комбо для него.</summary>
    public decimal Factor(TimeSpan time, ClickPerks perks)
    {
        _count = _last is { } last && time - last <= MaxPause ? _count + 1 : 1;
        _last = time;
        return _count > perks.ComboAfter ? 1 + perks.ComboBonus : 1;
    }
}

/// <summary>
/// Прокрутка, за которую положены монетки. Свободно крутящееся колесо и программы не дают бесконечного дохода:
/// за секунду засчитывается не больше <see cref="MaxNotchesPerSecond"/> делений. Не потокобезопасен.
/// </summary>
public sealed class WheelMeter
{
    public const double MaxNotchesPerSecond = 15;

    private TimeSpan? _second;
    private double _inSecond;
    private double _notches;

    public int Turn(MouseWheelTurned turn, double notchesPerCoin)
    {
        if (turn.Injected || !(turn.Notches > 0))
        {
            return 0;
        }

        if (_second is not { } second || turn.Time - second >= TimeSpan.FromSeconds(1))
        {
            _second = turn.Time;
            _inSecond = 0;
        }

        var counted = Math.Min(turn.Notches, MaxNotchesPerSecond - _inSecond);
        _inSecond += counted;
        _notches += counted;
        var coins = (int)(_notches / notchesPerCoin);
        _notches -= coins * notchesPerCoin;
        return coins;
    }
}
