using ADHDWindows.Core.Stats;

namespace ADHDWindows.Core.Bets;

/// <summary>Сложность пари: чем труднее условие, тем больше выигрыш.</summary>
public enum BetTier
{
    Easy,
    Medium,
    Hard,
}

/// <summary>Пределы ставки: не меньше <paramref name="Min"/>, не больше доли баланса <paramref name="Percent"/> и <paramref name="Max"/>.</summary>
public sealed record BetLimits(long Min = 10, decimal Percent = 10, long Max = 1000)
{
    /// <summary>Наибольшая ставка при таком балансе, 0 — на ставку не хватает.</summary>
    public long Most(long balance)
    {
        var most = (long)Math.Min(Max, balance * (Percent / 100));
        return most < Min ? 0 : most;
    }
}

/// <summary>О чём пари, если на выбор есть несколько сайтов: код и название.</summary>
public sealed record BetSubject(string Key, string Name);

/// <summary>
/// Пари, которое можно заключить сейчас. <paramref name="Title"/> может содержать <c>{site}</c> — место для названия из
/// <paramref name="Subjects"/>. Невыполнимые пари в список не попадают.
/// </summary>
public sealed record BetOffer(
    string Id,
    string Title,
    string Text,
    string Icon,
    BetTier Tier,
    decimal Multiplier,
    IReadOnlyList<BetSubject> Subjects)
{
    public string TitleFor(BetSubject? subject) =>
        subject is null ? Title : Title.Replace("{site}", subject.Name, StringComparison.Ordinal);

    /// <summary>Выигрыш сверх ставки, не меньше одной монетки.</summary>
    public long WinFor(long stake) => BetMath.Win(stake, Multiplier);
}

public static class BetMath
{
    public static long Win(long stake, decimal multiplier) => Math.Max(1, (long)(stake * (multiplier - 1)));
}

/// <summary>Почему отсчёт пари стоит.</summary>
public enum BetWait
{
    None,

    /// <summary>Расширение браузера не отвечает: нарушения не было бы видно.</summary>
    Extension,

    /// <summary>Усложнения выключены или включено «Не беспокоить».</summary>
    Hardships,

    /// <summary>Случайные события выключены.</summary>
    Events,
}

/// <summary>
/// Идущее пари. <paramref name="Win"/> — выигрыш сверх ставки.
/// <paramref name="Goal"/> — сколько раз нужно выполнить условие, 0 — достаточно продержаться до конца отсчёта.
/// <paramref name="Limit"/> — длительность отсчёта в секундах, 0 — без отсчёта.
/// </summary>
public sealed record BetView(
    string Id,
    string Title,
    string Icon,
    long Stake,
    long Win,
    double Progress,
    double Goal,
    double Elapsed,
    double Limit,
    BetWait Wait)
{
    public double Left => Math.Max(0, Limit - Elapsed);

    public double Share => Math.Clamp(Goal > 0 ? Progress / Goal : Limit > 0 ? Elapsed / Limit : 0, 0, 1);
}

/// <summary>Состояние пари. Приходит при изменениях, раз в секунду во время пари и по запросу <see cref="BetsRequested"/>.</summary>
public sealed record BetsChanged(BetLimits Limits, IReadOnlyList<BetOffer> Offers, BetView? Active);

public sealed record BetsRequested;

/// <summary>Игрок заключает пари. <paramref name="Subject"/> — код из <see cref="BetOffer.Subjects"/>.</summary>
public sealed record BetPlaceRequested(string Id, string? Subject, long Stake);

public enum BetDenial
{
    /// <summary>Такого пари сейчас нет: условие стало невыполнимым.</summary>
    Unavailable,

    /// <summary>Другое пари ещё идёт.</summary>
    Busy,

    /// <summary>Ставка вне пределов или её не хватает на балансе.</summary>
    Stake,
}

public sealed record BetDenied(BetDenial Reason);

/// <summary>Ставка списана, отсчёт пошёл.</summary>
public sealed record BetPlaced(BetView Bet);

/// <summary>Игрок сдаётся, ставка сгорает.</summary>
public sealed record BetSurrenderRequested;

public enum BetOutcome
{
    Won,

    /// <summary>Условие нарушено, время вышло или игрок сдался: ставка сгорела.</summary>
    Lost,

    /// <summary>Аварийная остановка или условия больше нет в данных: ставка вернулась.</summary>
    Returned,
}

/// <summary>Пари закончилось. Приходит ровно один раз. <paramref name="Earned"/> — выигрыш сверх ставки.</summary>
public sealed record BetFinished(BetView Bet, BetOutcome Outcome, long Earned);

/// <summary>Коды пари в экономике и статистике.</summary>
public static class BetCodes
{
    /// <summary>Причина списания ставки. Ставка — ещё не трата: при выигрыше она возвращается.</summary>
    public const string StakeReason = "bet";

    /// <summary>Источник дохода: выигрыш сверх ставки.</summary>
    public const string Source = "bet";

    /// <summary>Счётчики статистики, см. <see cref="StatCounted"/>.</summary>
    public const string WonCounter = "bets.won";
    public const string LostCounter = "bets.lost";
}
