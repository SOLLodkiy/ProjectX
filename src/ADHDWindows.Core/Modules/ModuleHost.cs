using ADHDWindows.Core.Data;
using ADHDWindows.Core.Economy;
using ADHDWindows.Core.Events;
using ADHDWindows.Core.Logging;
using ADHDWindows.Core.Safety;
using ADHDWindows.Core.Storage;

namespace ADHDWindows.Core.Modules;

/// <summary>Запускает и останавливает модули. Ошибка одного модуля не затрагивает остальные.</summary>
public sealed class ModuleHost(
    IEventBus events,
    GameData data,
    TextCatalog texts,
    IEconomy economy,
    IKeyValueStore saves,
    IKeyValueStore settings,
    RecoveryService recovery,
    ILog log,
    bool developerMode)
{
    /// <summary>
    /// Настройка модуля: <c>modules/{код}/enabled</c>. Значение false выключает любую механику целиком.
    /// Откат изменений системы от настройки не зависит.
    /// </summary>
    public const string EnabledSetting = "enabled";

    private readonly List<(IModule Module, ModuleContext Context)> _running = [];

    public IReadOnlyList<IModule> Running => _running.ConvertAll(entry => entry.Module);

    public void Start(IEnumerable<IModule> modules)
    {
        foreach (var module in modules)
        {
            if (_running.Exists(entry => entry.Module.Id == module.Id))
            {
                log.Error($"Модуль пропущен, код {module.Id} уже занят: {module.GetType().FullName}");
                continue;
            }

            if (!settings.Get($"modules/{module.Id}/{EnabledSetting}", true))
            {
                log.Info($"Модуль выключен настройкой: {module.Id}");
                continue;
            }

            var context = new ModuleContext(
                module.Id,
                events,
                data,
                texts,
                economy,
                saves,
                settings,
                recovery.For(module.Id),
                log,
                developerMode);
            try
            {
                module.Start(context);
                _running.Add((module, context));
                log.Info($"Модуль запущен: {module.Id}");
            }
            catch (Exception ex)
            {
                context.Release();
                log.Error($"Модуль не запустился: {module.Id}", ex);
            }
        }
    }

    /// <summary>Останавливает модули в порядке, обратном запуску.</summary>
    public void StopAll()
    {
        for (var i = _running.Count - 1; i >= 0; i--)
        {
            var (module, context) = _running[i];
            try
            {
                module.Stop();
            }
            catch (Exception ex)
            {
                log.Error($"Модуль завершился с ошибкой: {module.Id}", ex);
            }

            context.Release();
        }

        _running.Clear();
    }
}
