namespace ADHDWindows.Core.Input;

public enum MouseButton
{
    Left,
    Right,
    Middle,
}

/// <summary>
/// Нажатие или отпускание кнопки мыши в любом месте системы. Приходит не в потоке интерфейса.
/// <paramref name="Injected"/> равен true, если событие создано программой, а не устройством.
/// <paramref name="Time"/> — монотонное время события: его можно сравнивать только с другими такими же значениями.
/// </summary>
public sealed record MouseButtonChanged(MouseButton Button, bool Pressed, bool Injected, TimeSpan Time);

/// <summary>
/// Нажатие засчитано защитой от автокликеров, даже если эта кнопка ещё не приносит монеток.
/// Приходит не в потоке интерфейса. <paramref name="Time"/> — монотонное время нажатия.
/// </summary>
public sealed record ClickCounted(MouseButton Button, TimeSpan Time);

/// <summary>
/// Колесо мыши повернулось на <paramref name="Notches"/> делений, без знака направления. Тачпад и плавное колесо
/// присылают доли деления. Приходит не в потоке интерфейса. <paramref name="Injected"/> — поворот создан программой.
/// </summary>
public sealed record MouseWheelTurned(double Notches, bool Injected, TimeSpan Time);

/// <summary>
/// Механика поменяла левую и правую кнопки мыши местами (<paramref name="Swapped"/> = true) или вернула их.
/// Хук мыши после этого видит кнопки поменянными, поэтому переводит их обратно: клик считается по физической кнопке.
/// </summary>
public sealed record MouseButtonsSwapped(bool Swapped);
