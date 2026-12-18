using ADHDWindows.Core.Display;

namespace ADHDWindows.Platform;

/// <summary>
/// Замечает, что система перестала вызывать хук мыши: курсор движется, а вызовов нет. Одной проверки мало, курсор
/// мог сдвинуться на защищённом экране, куда хук не допускается. Все методы вызываются в потоке хука.
/// </summary>
public sealed class HookHealth
{
    private const int MissedLimit = 2;

    private bool _called;
    private int _missed;
    private ScreenPoint? _last;

    /// <summary>Хук вызван.</summary>
    public void Beat() => _called = true;

    /// <summary>Проверка по таймеру. True — хук пора ставить заново.</summary>
    public bool IsDead(ScreenPoint cursor)
    {
        var moved = _last is { } last && last != cursor;
        _last = cursor;
        if (_called)
        {
            _missed = 0;
        }
        else if (moved)
        {
            _missed++;
        }

        _called = false;
        if (_missed < MissedLimit)
        {
            return false;
        }

        _missed = 0;
        return true;
    }
}
