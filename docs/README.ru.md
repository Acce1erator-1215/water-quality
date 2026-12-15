# Water Quality для World of Warships

[English](../README.md) · [繁體中文](README.zh-TW.md) · [简体中文](README.zh-CN.md) · [日本語](README.ja.md) · **Русский** · [Français](README.fr.md) · [Deutsch](README.de.md) · [한국어](README.ko.md) · [Português (Brasil)](README.pt-BR.md) · [Español](README.es.md)

Сравните составы команд, разберите бой по реплею или посмотрите, как игрок выступал в последнее время. Сторонние программы для разбора реплеев не нужны.

⬇　**[Скачать для Windows](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)**　·　Windows 10 2004+　·　x64

<a name="guide"></a>

## От списка команд до реплея

**Начало работы** | **Бои и реплеи** | **Статистика игроков**
:--- | :--- | :---
[Установка и названия кораблей](#install) | [Команды](#teams) | [Карма](#karma) · [★ Клановые бои](#clan-battles)
[Настройки → Общие](#settings) | [Сравнить команды](#compare) | [Статистика](#stats)
[Внешний вид](#appearance) | [История боёв](#history) | [За всё время](#overall)
[Скрыть боковую панель](#wide) | [Чат боя](#chat) | [Встречи](#tracker)
[Обновления](#updates) | [Отчёт о бое](#report) | [Хранение данных](#data)

> Разберём один бой от списка команд до итоговой таблицы. Имена и результаты на снимках вымышлены.

<a name="teams"></a>

## 01　Как оценить соперников в начале боя

При загрузке боя откройте раздел «Команды». Слева союзники, справа противники. Найдите корабли того же класса и уровня. Цвет строки показывает общий PR игрока. Затем посмотрите его опыт на конкретном корабле. Нажмите на снимок, чтобы увеличить его.

[![Команды](screenshots/ru-ru/teams.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/teams.png)

> У Captain_P 59,5 % побед на аккаунте, а на Yamato — 52,2 % за 207 боёв. Учитывайте число боёв. Прочерк означает отсутствие данных.

<a name="karma"></a>

### Команды · Карма

Число рядом с ником — карма. На неё влияют благодарности и жалобы. Прочерк означает отсутствие данных. В истории бирюзовым показана текущая карма.

<a name="clan-battles"></a>

### ★ Клановые бои

Золотая звезда ★ рядом с ником означает, что игрок провёл хотя бы один клановый бой в последнем сезоне по данным сервера или в предыдущем сезоне. Если статистика скрыта или недоступна, звезда тоже не появится.

По умолчанию функция включена. Чтобы скрыть звёзды и прекратить запросы, отключите этот параметр.

**Настройки → Внешний вид → Таблица команд → Отмечать участников клановых боёв звёздочкой ★**

Размер золотой звезды меняется вместе с размером шрифта ников. Сравните место слева от ника NorthBay в первой строке списка союзников на двух снимках одного и того же состава.

**Звёзды включены**

[![Звёзды включены](screenshots/ru-ru/clan-stars-on.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/clan-stars-on.png)

**Звёзды выключены**

[![Звёзды выключены](screenshots/ru-ru/clan-stars-off.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/clan-stars-off.png)

[↑ Содержание](#guide)

<a name="wide"></a>

### Скрыть боковую панель

Скройте боковую панель, чтобы расширить таблицы команд. Нажмите ☰ слева вверху, чтобы вернуть панель.

[![Скрыть боковую панель](screenshots/ru-ru/wide.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/wide.png)

<a name="compare"></a>

### Сравнить команды

Выберите «Сравнить команды». Вверху игроки расположены по проценту побед, внизу показано распределение этого показателя. Справа проверьте, у скольких игроков открыта статистика, а затем сравните средние значения, медианы и показатели по классам.

[![Сравнить команды](screenshots/ru-ru/compare.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/compare.png)

[↑ Содержание](#guide)

<a name="install"></a>

## 02　Установка и названия кораблей

**Windows 10 2004+ · x64**　[water-quality-windows-x64.zip](https://github.com/Acce1erator-1215/water-quality/releases/latest/download/water-quality-windows-x64.zip)

1. Этот файл уже содержит .NET. Щёлкните правой кнопкой и выберите «Извлечь всё».
2. Запустите `水質檢測器.exe`. В разделе «Настройки → Общие» выберите папку с `WorldOfWarships.exe` и проверьте сервер.
3. Чтобы оставить русский интерфейс, но видеть английские названия кораблей, выберите English во втором списке. Сокращение для Vittorio Veneto выглядит как V. Veneto. Проверьте пример и нажмите «Сохранить».

[![Установка и названия кораблей](screenshots/ru-ru/settings.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/settings.png)

[↑ Содержание](#guide)

<a name="settings"></a>

## 03　Настройки → Общие

**Запускать Water Quality вместе с World of Warships**

Обнаруживает игру в фоновом режиме после входа в Windows, даже если это окно закрыто.

[![Запускать Water Quality вместе с World of Warships](screenshots/ru-ru/start.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/start.png)

<a name="appearance"></a>

**Внешний вид**　Настройте размер шрифта для имён и показателей отдельно.

[![Внешний вид](screenshots/ru-ru/appearance.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/appearance.png)

**Фон**　Выберите фон и настройте прозрачность.

**Обновления и помощь**　Загружать и устанавливать обновления автоматически

[↑ Содержание](#guide)

<a name="history"></a>

## 04　Как найти бой

Откройте «История боёв», выберите аккаунт и найдите бой по дате, карте или кораблю. Раскройте дату и выберите North. Кнопка «Показать на главном экране» откроет составы команд, а «Итоги боя» — результаты. В CSV можно выгрузить один бой или всю отфильтрованную выборку.

[![Как найти бой](screenshots/ru-ru/history.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/history.png)

Введите `North`. Из 12 боёв останутся два на этой карте. Нажмите × рядом со строкой поиска, чтобы сбросить фильтр.

[![История боёв · North](screenshots/ru-ru/filter.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/filter.png)

Если сохранился только список участников, программа запросит статистику в фоне. Ход работы виден внизу окна. После перезапуска обработка продолжится.

> Если бой не виден, сбросьте фильтры и проверьте аккаунт, путь к игре и файлы реплеев.

[↑ Содержание](#guide)

<a name="chat"></a>

## 05　Чат в записи боя

Откройте «Чат боя» и выберите реплей. На 00:22 Captain_B пишет команде, а на 00:26 Captain_A отвечает только отряду. Время отсчитывается от начала записи. Видны лишь сообщения, полученные автором реплея.

[![Чат боя](screenshots/ru-ru/chat.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/chat.png)

[↑ Содержание](#guide)

<a name="report"></a>

## 06　Как читать итоги

На Yamato игрок Captain_A нанёс 123 456 урона, потопил два корабля, сбил четыре самолёта и получил 1 840 чистого опыта (BXP). PR за бой равен 2 090 и учитывает ориентиры для этого корабля. MC оценивает вклад по итоговым данным.

[![Итоги боя · Подробные столбцы](screenshots/ru-ru/score.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/score.png)

> Прочерк означает нехватку данных. Нулевой результат отображается цифрой. Для просмотра боя в игре нужен исходный файл .wowsreplay и совместимая версия клиента.

[↑ Содержание](#guide)

<a name="stats"></a>

## 07　Поиск игрока

Раздел «Статистика» открывается на вкладке «За период». Выберите свой аккаунт или укажите точный ник и сервер другого игрока и нажмите «Найти». Проверьте имя над таблицей. Измените период или перейдите на вкладку «За всё время».

[![Поиск игрока](screenshots/ru-ru/recent.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/recent.png)

> За семь дней игрок выиграл два боя из трёх, средний урон составил 103 456. Пометка 35/43 рядом с PR означает, что учтены 35 боёв из 43. Закрытый профиль, неполная история и отсутствие результатов в реплее ограничивают расчёт.

### Как читать показатели

BXP — чистый опыт. Прочерк означает, что данных для проверки нет. При повторном запросе показывается открытая статистика на момент запроса.

<a name="overall"></a>

### За всё время

Сравните число боёв и процент побед в одиночку и в отряде. Кольцевая диаграмма показывает долю боёв по классам кораблей, а столбцы — число боёв по уровням.

[![За всё время](screenshots/ru-ru/overall.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/overall.png)

[↑ Содержание](#guide)

<a name="tracker"></a>

## 08　Встречи с игроками

Во «Встречах» учитываются обе команды без вашего аккаунта. Каждый игрок засчитывается один раз за бой. Выберите период, найдите ник, выделите строку и нажмите «Отслеживать». Можно оставить только отмеченных звёздочкой. В примере Captain_B встречался семь раз.

[![Встречи с игроками](screenshots/ru-ru/tracker.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/tracker.png)

[↑ Содержание](#guide)

<a name="data"></a>

## 09　Хранение данных

Автозапись включена по умолчанию. При обновлении с версии 2.4.27 или более ранней она один раз включится даже после отключения. Её можно отключить в разделе **Настройки → Общие**. Поиск вручную останется доступен.

Для ежедневного сбора открытой статистики через Vortex сервис получает только сервер и ID каждого участника обеих команд. Имена, составы команд, номера боёв, чат и реплеи не передаются. Данные хранятся около 31 дня с последнего запроса или регистрации и удаляются после подтверждения закрытия профиля. При первом запросе доступны только накопленные данные. Кэш, история и сокращённые журналы хранятся в локальных данных приложений Windows. База PotatoAlert открывается только для чтения.

[↑ Содержание](#guide)

<a name="updates"></a>

## Обновления

**Настройки → Обновления и помощь → Проверить обновления**

[![Обновления](screenshots/ru-ru/updates.png)](https://raw.githubusercontent.com/Acce1erator-1215/water-quality/refs/heads/dev/docs/screenshots/ru-ru/updates.png)

Проверка выполняется при запуске и раз в час. Уведомление о каждой версии появляется один раз за сеанс. Если в разделе **Обновления и помощь** включена автоустановка, отсчёт 60 секунд приостанавливается при переходе в игру. Загрузку можно продолжить с места обрыва. Перед установкой и перезапуском проверяются размер файла и SHA-256.

[↑ Содержание](#guide) · [Сборка и проверка](#build)

<a name="build"></a>

## Сборка и проверка

Windows x64 · .NET 10 SDK · PowerShell 7 · Rust stable (`x86_64-pc-windows-msvc`) · MSVC C++ Build Tools

Rust выполняет потоковый разбор реплеев. За расчёт показателей, историю, интерфейс и резервный разбор отвечает C#. В релиз уже входит нативная библиотека. Для WG Public API задайте `WATER_QUALITY_WG_APP_ID`. По умолчанию используется Vortex.

```powershell
cargo build --manifest-path .\ReplayCore\Cargo.toml --release --locked
dotnet run --project .\Regression\WaterQuality.Regression.csproj -c Release
.\Publish.ps1 -OutputDirectory .\publish
```

Укажите путь к игре и ожидаемое число сохранённых отчётов вместо 649. Команды измеряют скорость после прогрева, сравнивают результаты C# и Rust без кэша и сверяют отчёты без изменения данных.

```powershell
dotnet run --project Regression -c Release -- --bench-replays C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --replay-parity C:\Games\World_of_Warships
dotnet run --project Regression -c Release -- --verify-saved C:\Games\World_of_Warships 649
```

[↑ Содержание](#guide)
