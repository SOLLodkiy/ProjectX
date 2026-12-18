using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Locks;
using ADHDWindows.Core.Storage;
using ADHDWindows.Core.Upgrades;
using ADHDWindows.Modules.Locks.Sites;

namespace ADHDWindows.Modules.Locks;

/// <summary>Скидка на одну покупку до <paramref name="Until"/>.</summary>
public sealed record SaleRecord(string Key, int Percent, DateTimeOffset Until);

/// <summary>
/// Все скидки на разблокировки. Распродажи (идея 011): временная скидка на сайт или программу из каталога, хранится
/// в сохранении и переживает перезапуск. Улучшения (идея 007): постоянная скидка, купон на первую покупку дня и
/// шанс получить покупку бесплатно. Цена со скидкой действует везде, где показывается и списывается цена. Потокобезопасен.
/// </summary>
public sealed class SaleBook(IKeyValueStore saves, TimeProvider clock)
{
    public const string SaveKey = "sales";

    /// <summary>Ключ сохранения: местный день, в который купон уже потрачен.</summary>
    public const string CouponSave = "couponDay";

    /// <summary>Эффект улучшения: разблокировки дешевле на <c>percent</c> процентов за уровень. <c>kind</c> — program, game или site, без него все.</summary>
    public const string DiscountEffect = "locks.discount";

    /// <summary>Эффект улучшения: первая разблокировка дня дешевле на <c>percent</c> процентов за уровень.</summary>
    public const string CouponEffect = "locks.coupon";

    /// <summary>Эффект улучшения: с шансом <c>percent</c> процентов за уровень разблокировка ничего не стоит.</summary>
    public const string LuckyEffect = "locks.lucky";

    /// <summary>Больше этого не дают все скидки вместе.</summary>
    private const decimal MaxPercent = 90;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, SaleRecord> _sales = Load(saves);
    private IReadOnlyList<UpgradeLevel> _owned = [];
    private DateOnly? _couponSpent = saves.Get<DateOnly?>(CouponSave);

    /// <summary>Удача бесплатной покупки, для проверок подменяется.</summary>
    internal Random Random { get; set; } = Random.Shared;

    /// <summary>Разблокировка досталась бесплатно. Цена в событии — та, что была бы без удачи.</summary>
    public event Action<LockOffer>? Lucky;

    /// <summary>Скидки изменились: экрану покупки нужны новые цены.</summary>
    public event Action? Changed;

    /// <summary>Цена со скидкой: не меньше 1 и неровная только от процента.</summary>
    public static long Discounted(long price, decimal percent) =>
        Math.Max(1, (long)Math.Ceiling(price * (100 - Math.Clamp(percent, 0, MaxPercent)) / 100));

    /// <summary>Та же покупка с ценой со всеми скидками, которые сейчас действуют.</summary>
    public LockOffer Apply(LockOffer offer)
    {
        lock (_lock)
        {
            return Priced(offer);
        }
    }

    /// <summary>Купленные улучшения. После смены цен рассылается <see cref="Changed"/>.</summary>
    public void SetUpgrades(IReadOnlyList<UpgradeLevel> owned)
    {
        lock (_lock)
        {
            _owned = owned;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Списывает цену со скидками и возвращает покупку с уплаченной ценой, 0 при удаче. Null — монеток не хватает.
    /// Удача проверяется, только когда монеток хватает: иначе её можно было бы ждать бесконечными попытками.
    /// </summary>
    public LockOffer? TryBuy(LockOffer offer, IEconomy economy)
    {
        LockOffer priced;
        decimal chance;
        lock (_lock)
        {
            priced = Priced(offer);
            chance = UpgradeEffects.Total(_owned, LuckyEffect, "percent") / 100;
        }

        if (chance > 0 && economy.Balance >= priced.Price && (decimal)Random.NextDouble() < chance)
        {
            // Купон не тратится: бесплатной покупке он не нужен.
            Lucky?.Invoke(priced);
            return priced with { Price = 0 };
        }

        if (!economy.TrySpend(priced.Price, $"unlock:{offer.Key}"))
        {
            return null;
        }

        bool couponUsed;
        lock (_lock)
        {
            couponUsed = CouponPercent() > 0;
            if (couponUsed)
            {
                _couponSpent = Today();
                saves.Set(CouponSave, _couponSpent.Value);
            }
        }

        if (couponUsed)
        {
            Changed?.Invoke();
        }

        return priced;
    }

    private LockOffer Priced(LockOffer offer)
    {
        var kind = offer.Kind.ToString();
        var constant = UpgradeEffects.Of(_owned, DiscountEffect)
            .Where(item => item.Upgrade.Strings("kind") is var kinds && (kinds.Count == 0 || kinds.Contains(kind, StringComparer.OrdinalIgnoreCase)))
            .Sum(item => item.Level * item.Upgrade.Number("percent"));
        var sale = _sales.TryGetValue(offer.Key, out var record) && record.Until > clock.GetUtcNow() ? record.Percent : 0;
        var share = (1 - (sale / 100m)) * (1 - Math.Clamp(constant / 100, 0, 1)) * (1 - (CouponPercent() / 100));
        return share >= 1 ? offer : offer with { Price = Discounted(offer.Price, (1 - share) * 100) };
    }

    private decimal CouponPercent() =>
        _couponSpent == Today() ? 0 : Math.Clamp(UpgradeEffects.Total(_owned, CouponEffect, "percent"), 0, 100);

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().ToLocalTime().DateTime);

    public IReadOnlyList<SaleRecord> Active
    {
        get
        {
            lock (_lock)
            {
                var now = clock.GetUtcNow();
                return [.. _sales.Values.Where(sale => sale.Until > now)];
            }
        }
    }

    /// <summary>
    /// Выбирает случайную некупленную запись каталога без скидки и уценивает её. Null — уценить нечего.
    /// </summary>
    public LockSaleStarted? Start(
        LockSaleRequested request,
        ProgramCatalog programs,
        SiteCatalog sites,
        Func<string, bool> unlocked,
        Random random)
    {
        LockSaleStarted? started;
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            Expire(now);
            var candidates = programs.Programs
                .Select(program => new LockOffer($"program:{program.Id}", program.Name, program.Price, LockKind.Program))
                .Concat(sites.Sites.Select(site => new LockOffer(SiteClassifier.KeyPrefix + site.Domain, site.Name, site.Price, LockKind.Site)))
                .Where(offer => !unlocked(offer.Key) && !_sales.ContainsKey(offer.Key))
                .ToList();
            if (candidates.Count == 0)
            {
                return null;
            }

            var offer = candidates[random.Next(candidates.Count)];
            var percent = Math.Clamp(request.Percent, 1, 90);
            var sale = new SaleRecord(offer.Key, percent, now + request.Duration);
            _sales[offer.Key] = sale;
            saves.Set(SaveKey, _sales.Values.ToList());
            started = new LockSaleStarted(request.Requester, offer, Priced(offer).Price, percent, sale.Until);
        }

        Changed?.Invoke();
        return started;
    }

    /// <summary>Убирает закончившиеся скидки и возвращает купон в новый день. True — цены изменились.</summary>
    public bool Tick()
    {
        bool expired;
        lock (_lock)
        {
            expired = Expire(clock.GetUtcNow());

            // Наступил новый день: купон снова действует, цены меняются.
            if (_couponSpent is { } day && day != Today())
            {
                _couponSpent = null;
                expired |= CouponPercent() > 0;
            }
        }

        if (expired)
        {
            Changed?.Invoke();
        }

        return expired;
    }

    private bool Expire(DateTimeOffset now)
    {
        var gone = _sales.Values.Where(sale => sale.Until <= now).Select(sale => sale.Key).ToList();
        gone.ForEach(key => _sales.Remove(key));
        if (gone.Count > 0)
        {
            saves.Set(SaveKey, _sales.Values.ToList());
        }

        return gone.Count > 0;
    }

    private static Dictionary<string, SaleRecord> Load(IKeyValueStore saves) =>
        (saves.Get<List<SaleRecord>>(SaveKey) ?? [])
            .Where(sale => !string.IsNullOrEmpty(sale.Key))
            .GroupBy(sale => sale.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
}
