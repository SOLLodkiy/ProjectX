using ADHDWindows.Core.Storage;

namespace ADHDWindows.Modules.Pet;

/// <summary>
/// Что известно о присутствии человека. <paramref name="Uptime"/> — время с загрузки Windows вместе со сном: на него
/// не действует перевод часов. <paramref name="BootId"/> — номер загрузки, null — неизвестен. <paramref name="Watching"/> —
/// человек смотрит видео или играет, хотя ничего не нажимает. <paramref name="Locked"/> — экран входа или блокировки.
/// </summary>
public sealed record PresenceReading(TimeSpan Uptime, long? BootId, DateTimeOffset Now, TimeSpan Idle, bool Watching, bool Locked);

/// <summary>
/// Измеряет отсутствие игрока: программа закрыта, компьютер выключен или спит, человек ничего не делает.
/// Пока Windows не перезагружалась, время считается по её счётчику, а не по часам. После перезагрузки остаются только
/// часы, и тогда время, за которое находки уже выданы, второй раз не засчитывается: перевод вперёд берёт находки в долг.
/// Не потокобезопасен.
/// </summary>
public sealed class PetAbsence
{
    public const string SaveKey = "seen";

    /// <summary>Игрок вернулся, если действовал не раньше этого: находки ждут человека, а не пустое кресло.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    private readonly IKeyValueStore _saves;
    private readonly TimeSpan _minimum;
    private readonly long? _boot;
    private TimeSpan _active;
    private DateTimeOffset _mark;
    private DateTimeOffset _paidUntil;
    private bool _byClock;

    public PetAbsence(IKeyValueStore saves, TimeSpan minimum, PresenceReading now)
    {
        _saves = saves;
        _minimum = minimum;
        _boot = now.BootId;
        _active = now.Uptime;
        _mark = now.Now;
        if (saves.Get<Seen>(SaveKey) is not { } seen)
        {
            return;
        }

        _paidUntil = seen.PaidUntil;
        _mark = seen.Wall;
        if (seen.BootId is not null && seen.BootId == now.BootId && seen.UptimeMs <= now.Uptime.TotalMilliseconds)
        {
            _active = TimeSpan.FromMilliseconds(seen.UptimeMs);
            _byClock = seen.ByClock;
            return;
        }

        var away = now.Now - seen.Wall;
        _active = now.Uptime - (away > TimeSpan.Zero ? away : TimeSpan.Zero);
        _byClock = true;
    }

    /// <summary>Вызывается раз в секунду. Возвращает длину отсутствия, когда игрок вернулся, иначе null.</summary>
    public TimeSpan? Step(PresenceReading now)
    {
        if (now.Locked)
        {
            return null;
        }

        var active = now.Watching ? now.Uptime : now.Uptime - now.Idle;
        var away = active - _active;
        if (away <= TimeSpan.Zero || (away >= _minimum && now.Uptime - active > Fresh))
        {
            return null;
        }

        _active = active;
        var wall = now.Now - (now.Uptime - active);
        _mark = wall > _mark ? wall : _mark;
        var byClock = _byClock;
        _byClock = false;
        if (away < _minimum || now.Now < _paidUntil)
        {
            return null;
        }

        if (byClock)
        {
            _paidUntil = now.Now;
        }

        return away;
    }

    /// <summary>Игрок только что был здесь: его время с питомцем идёт в рост.</summary>
    public bool IsHere(PresenceReading now, TimeSpan within) => !now.Locked && now.Uptime - _active <= within;

    public void Save() => _saves.Set(SaveKey, new Seen((long)_active.TotalMilliseconds, _boot, _mark, _paidUntil, _byClock));

    /// <summary>Последний раз, когда игрок был здесь: по счётчику Windows и по часам.</summary>
    public sealed record Seen(long UptimeMs, long? BootId, DateTimeOffset Wall, DateTimeOffset PaidUntil, bool ByClock = false);
}
