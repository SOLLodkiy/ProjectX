using ADHDWindows.Platform;

namespace ADHDWindows.Modules.Passive;

/// <summary>
/// Считает нажатия клавиш, не запоминая, какие они были: наружу выходит только количество. Код клавиши нужен лишь
/// до её отпускания, чтобы зажатая клавиша с автоповтором не считалась набором текста.
/// </summary>
public sealed class KeyCounter
{
    private readonly bool[] _held = new bool[256];
    private int _pressed;

    /// <summary>Вызывается в потоке хука. Всегда false: ввод не меняется.</summary>
    public bool OnKey(KeyStroke stroke)
    {
        var key = stroke.VirtualKey & 0xFF;
        if (stroke.Down && !_held[key])
        {
            Interlocked.Increment(ref _pressed);
        }

        _held[key] = stroke.Down;
        return false;
    }

    /// <summary>Сколько клавиш нажато с прошлого вызова.</summary>
    public int Take() => Interlocked.Exchange(ref _pressed, 0);
}
