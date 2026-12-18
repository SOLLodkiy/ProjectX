# Как добавить новое в ADHDWindows

Новая механика подключается без правки ядра и приложения. Простое содержимое добавляется записью в `data/`, а поведение — отдельным модулем.

| Что добавить | Где | Нужен ли код |
| --- | --- | --- |
| [Задание](#задание) | `data/quests/*.json` | Нет |
| Улучшение | `data/upgrades/*.json` | Нет, если эффект уже есть |
| Достижение | `data/progress/achievements*.json` | Нет |
| Цена сайта, программы или игры | `data/locks/*.json` | Нет |
| [Модуль](#модуль) | `src/ADHDWindows.Modules.*` | Да |
| [Усложнение](#усложнение) | `src/ADHDWindows.Modules.*` | Да |
| Случайное событие | `src/ADHDWindows.Modules.*`, основа `RandomEventModule` | Да |

Формат каждого файла данных описан в комментариях в его начале. Команды ниже запускаются в PowerShell из корня репозитория.

## Как проверять

Запускайте программу в режиме разработчика с отдельной папкой данных. Так проверка не тронет ваше сохранение и не заблокирует программы:

```powershell
dotnet build src/ADHDWindows.App
src/ADHDWindows.App/bin/Debug/net10.0-windows/ADHDWindows.exe --dev --user-dir=$env:TEMP\adhd-dev
```

Журнал лежит в папке `logs` внутри папки данных. Ошибка в модуле или файле данных попадает туда и не останавливает программу. Перед сборкой закройте запущенную программу через трей.

## Задание

Добавьте файл в `data/quests` или запись в существующий. Например, `data/quests/my.json`:

```json
{
  "templates": [
    { "id": "my.clicks.250", "tier": "easy", "type": "clicks", "goal": 250, "reward": [20, 40], "title": "Моё задание: {goal} кликов", "icon": "cursor" }
  ]
}
```

- `id` не должен повторяться во всех файлах.
- Все поля и типы заданий описаны в `data/quests/base.json`, задания на страницах сайтов — в `data/quests/pages.json`.
- `icon` — имя спрайта из `assets/src/sprites`.

Проверка: пункт «Сменить задания» в трее в режиме разработчика выдаёт новый набор. Данные проверяют тесты:

```powershell
dotnet test tests/ADHDWindows.Tests --filter "ContentTests|QuestTests"
```

## Модуль

Модуль — это класс с интерфейсом `IModule` в проекте, имя которого начинается с `ADHDWindows.Modules.`. Этого достаточно: ссылка на ядро и копирование в папку `modules` настроены в `Directory.Build.props` и `Directory.Build.targets`.

1. Создайте `src/ADHDWindows.Modules.Lucky/ADHDWindows.Modules.Lucky.csproj`:

   ```xml
   <Project Sdk="Microsoft.NET.Sdk">

     <PropertyGroup>
       <TargetFramework>net10.0</TargetFramework>
     </PropertyGroup>

   </Project>
   ```

2. Создайте `src/ADHDWindows.Modules.Lucky/LuckyModule.cs`:

   ```csharp
   using ADHDWindows.Core.Input;
   using ADHDWindows.Core.Modules;

   namespace ADHDWindows.Modules.Lucky;

   /// <summary>Каждый сотый клик приносит ещё 10 монеток.</summary>
   public sealed class LuckyModule : IModule
   {
       private const int Every = 100;
       private const int Reward = 10;

       public string Id => "lucky";

       public string Name => "Счастливый клик";

       public void Start(IModuleContext context)
       {
           context.Events.Subscribe<ClickCounted>(_ =>
           {
               var clicks = context.Saves.Get("clicks", 0) + 1;
               context.Saves.Set("clicks", clicks);
               if (clicks % Every == 0)
               {
                   context.Economy.Earn("lucky", Reward);
               }
           });
       }

       public void Stop()
       {
       }
   }
   ```

3. Добавьте проект в решение и соберите программу:

   ```powershell
   dotnet sln ADHDWindows.slnx add src/ADHDWindows.Modules.Lucky --solution-folder src
   dotnet build src/ADHDWindows.App
   ```

В журнале появится строка «Модуль запущен: lucky».

### Что даёт контекст модуля

| Свойство | Для чего |
| --- | --- |
| `Events` | Шина событий. Подписки снимаются сами при остановке. Обработчик вызывается в потоке отправителя, поэтому долгую работу уносите в свой поток |
| `Economy` | Начислить, списать монетки и изменить формулу дохода |
| `Saves`, `Settings` | Свои сохранения и настройки модуля |
| `Data`, `Texts` | Файлы `data/` и тексты `data/texts/ru.json` |
| `Changes` | Реестр изменений Windows |
| `Log`, `DeveloperMode` | Журнал и режим разработчика |

### Правила

- **Не ссылайтесь на другие модули.** Общайтесь с ними событиями. Событие, нужное двум модулям, кладётся в `ADHDWindows.Core`.
- **Изменения Windows записывайте до применения.** Если модуль меняет то, что останется после сбоя (курсор, чужие окна, настройки), вызовите `Changes.Record(вид, данные)` и добавьте в сборку класс `ISystemRestorer` с тем же видом. Тогда изменение вернёт сторож. Пример — `SampleProbe` в модуле `Sample`.
- **`Stop` снимает всё, что сделал `Start`.**
- **Доступ к Windows** (окна, курсор, хуки) есть в `ADHDWindows.Platform`. Подключите его ссылкой и укажите цель `net10.0-windows`, как в `ADHDWindows.Modules.Hardships.Screen`.

### Выключить модуль

Любой модуль выключается в файле `%AppData%\ADHDWindows\settings.json`. Сначала закройте программу, затем добавьте строку в `values`:

```text
"modules/lucky/enabled": false
```

### Добавить модуль в установленную программу

Скопируйте собранную папку из `bin` в `modules` рядом с `ADHDWindows.exe`. Имя папки и сборки должно совпадать: `modules\ADHDWindows.Modules.Lucky\ADHDWindows.Modules.Lucky.dll`. Обновление и удаление программы такой модуль не тронут.

Модуль работает с правами программы, поэтому ставьте только те, которым доверяете.

## Усложнение

Усложнение — тоже модуль, но с готовой основой `HardshipModule`. Расписание, предупреждение, пропуск, бонус, карточка и аварийная остановка подключаются сами.

1. Создайте `src/ADHDWindows.Modules.Hardships.Greed/ADHDWindows.Modules.Hardships.Greed.csproj` с тем же содержимым, что у модуля выше.

2. Создайте `src/ADHDWindows.Modules.Hardships.Greed/GreedHardship.cs`:

   ```csharp
   using ADHDWindows.Core.Economy;
   using ADHDWindows.Core.Hardships;

   namespace ADHDWindows.Modules.Hardships.Greed;

   /// <summary>Жадность: весь доход уменьшается вдвое.</summary>
   public sealed class GreedHardship : HardshipModule
   {
       private IDisposable? _modifier;

       public override HardshipInfo Info { get; } = new("greed", HardshipLevel.Easy, HardshipResources.None);

       protected override void Begin() =>
           _modifier = Context.Economy.AddModifier(new IncomeModifier(IncomeStep.Hardship, 0.5m));

       protected override void End()
       {
           _modifier?.Dispose();
           _modifier = null;
       }
   }
   ```

3. Добавьте название и описание в `data/texts/ru.json`:

   ```json
   "hardships.greed.title": "Жадность",
   "hardships.greed.text": "Весь доход уменьшен вдвое",
   ```

4. Добавьте проект в решение, соберите программу и включите усложнение сразу после запуска:

   ```powershell
   dotnet sln ADHDWindows.slnx add src/ADHDWindows.Modules.Hardships.Greed --solution-folder src
   dotnet build src/ADHDWindows.App
   src/ADHDWindows.App/bin/Debug/net10.0-windows/ADHDWindows.exe --dev --user-dir=$env:TEMP\adhd-dev --hardship=greed
   ```

В журнале появятся строки «Усложнение включено: greed» и «Усложнение снято: greed». Включить его ещё раз можно в трее, в меню «Усложнения».

### Что важно

- **Честно укажите ресурсы** в `HardshipInfo`: экран, курсор, кнопки мыши, клавиатура, окна, звук. По ним решается, с чем усложнение можно совместить.
- **`End` полностью снимает эффект.** Он вызывается и при пропуске, и при аварийной остановке.
- **Уровень задаёт длительность и бонус.** Числа лежат в `data/hardships/rules.json`.
- **Карточка** попадёт в набор «Разное». Чтобы у неё была своя картинка, нарисуйте спрайт `card_greed` в `assets/src/sprites/cards.txt`. Чтобы перенести её в другой набор, добавьте код `hardship:greed` в `data/cards/sets.json`.

## Перед отправкой изменений

```powershell
dotnet build ADHDWindows.slnx
dotnet test ADHDWindows.slnx --no-build
```

После правки спрайтов сначала соберите атлас, как описано в [assets/README.md](../assets/README.md).
