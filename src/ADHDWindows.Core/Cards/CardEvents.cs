namespace ADHDWindows.Core.Cards;

/// <summary>
/// Карточка усложнения или события. <paramref name="Id"/> — <c>hardship:код</c> или <c>event:код</c>.
/// <paramref name="Icon"/> — спрайт картинки; если он не нарисован, окно берёт <paramref name="FallbackIcon"/>.
/// <paramref name="Obtainable"/> — с текущими настройками карточку можно открыть.
/// </summary>
public sealed record CardView(
    string Id,
    string Title,
    string Text,
    string Icon,
    string FallbackIcon,
    DateTimeOffset? Opened,
    bool Obtainable)
{
    public bool IsOpen => Opened is not null;
}

/// <summary>
/// Набор карточек. <paramref name="Cosmetic"/> — код косметики за набор или null. <paramref name="Completed"/> — когда собран;
/// собранный набор остаётся собранным, даже если позже в нём появилась новая карточка.
/// </summary>
public sealed record CardSetView(
    string Id,
    string Title,
    string Icon,
    IReadOnlyList<CardView> Cards,
    long Reward,
    string? Cosmetic,
    DateTimeOffset? Completed)
{
    public int OpenCount => Cards.Count(card => card.IsOpen);
}

/// <summary>Вся коллекция. Приходит при изменениях и по запросу <see cref="CardsRequested"/>.</summary>
public sealed record CardsChanged(IReadOnlyList<CardSetView> Sets);

public sealed record CardsRequested;

/// <summary>Открылась новая карточка. Приходит один раз на карточку.</summary>
public sealed record CardOpened(CardView Card);

/// <summary>Набор собран, награда <paramref name="Earned"/> зачислена. Приходит один раз на набор.</summary>
public sealed record CardSetCompleted(CardSetView Set, long Earned);

public static class CardCodes
{
    public const string HardshipPrefix = "hardship:";
    public const string EventPrefix = "event:";

    /// <summary>Источник дохода и выдачи косметики за наборы.</summary>
    public const string Source = "cards";
}
