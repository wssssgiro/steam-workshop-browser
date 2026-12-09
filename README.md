# Steam Workshop Browser

**Русский** | [English](README.en.md)

Обозреватель и загрузчик модов Steam Workshop для Windows: встроенный браузер мастерской,
корзина, очередь загрузок, менеджер установленных модов и проверка обновлений.

![Steam Workshop Browser](screenshot.png)

## Возможности

- **Встроенный браузер мастерской** (WebView2) с кнопкой «Добавить» прямо на карточках модов.
- **Корзина и пакетный импорт**: ссылки, списки модов и целые коллекции Workshop.
- **Несколько каналов загрузки**: SteamKit → SteamCMD → прямая ссылка → внешние зеркала,
  с автоматическим переходом на следующий канал при отказе.
- **Зеркала с авторотацией**: если одно зеркало недоступно, приложение перебирает остальные
  и запоминает рабочее; ошибки различаются по причине (DNS, 429, 5xx).
- **Докачка** больших модов по чанкам (`.swbpart` / `.swbstate`), пауза, отмена, повтор.
- **Проверка целостности** после скачивания — сверка размера с данными Workshop.
- **Папки по играм**: отдельный путь сохранения и правило имени папки для каждого AppID.
- **Менеджер установленных модов**: сканирование папок, удаление, переход на страницу мода.
- **История загрузок** и **проверка обновлений модов** (сравнение manifest с актуальным).
- **Прогресс со скоростью и ETA**, уведомление о завершении очереди, иконка в трее.
- **Тёмная и светлая темы**, русский и английский интерфейс, масштаб интерфейса.
- **Проверка обновлений приложения** по последнему релизу на GitHub.

## Требования

- Windows 10/11 (x64)
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) — если используете
  сборку без self-contained публикации
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) — обычно уже
  установлен вместе с Windows
- Игра, для которой скачиваются моды, должна быть в библиотеке Steam — Valve отдаёт файлы
  Workshop только владельцам игры. Без покупки работают только те игры, где разрешён
  анонимный доступ.

## Сборка из исходников

```powershell
git clone https://github.com/wssssgiro/steam-workshop-browser.git
cd steam-workshop-browser
dotnet build SteamWorkshopBrowser/SteamWorkshopBrowser.csproj -c Release
```

Запуск собранного приложения:

```powershell
.\SteamWorkshopBrowser\bin\Release\net8.0-windows\win-x64\SteamWorkshopBrowser.exe
```

Публикация готового каталога:

```powershell
# компактная сборка (~5 МБ): нужен установленный .NET 8 Desktop Runtime
dotnet publish SteamWorkshopBrowser/SteamWorkshopBrowser.csproj -c Release -r win-x64 --self-contained false -o dist

# самодостаточная сборка (~65 МБ): .NET внутри, ничего доустанавливать не нужно
dotnet publish SteamWorkshopBrowser/SteamWorkshopBrowser.csproj -c Release -r win-x64 --self-contained true -o dist-full
```

## Где хранятся данные

`%LOCALAPPDATA%\SteamWorkshopBrowser`

- `settings.json` — настройки, профили игр
- `history.json` — история загрузок
- `logs\` — журналы по дням
- `staging\` — временные файлы загрузки

Моды по умолчанию складываются в `Documents\SteamWorkshopMods\<AppID>\`.

## Структура проекта

```text
SteamWorkshopBrowser/
├── Models/        модели настроек, модов, загрузок
├── Services/      Steam API, SteamKit, SteamCMD, зеркала, оркестратор загрузок
├── ViewModels/    MVVM-модели экранов
├── Views/         XAML-окна (главное, вход, пакетный импорт)
├── Helpers/       конвертеры, файловые утилиты, тёмный заголовок
└── Resources/     стили, строки ru/en, JS-инъекция в мастерскую
```

## Ограничения и правовая заметка

- Проект не связан с Valve и не распространяет контент модов. Он лишь скачивает файлы,
  к которым у вашего аккаунта есть доступ.
- Обход возрастных ограничений Steam и загрузка контента без прав может нарушать
  пользовательское соглашение Steam. Используйте на свой риск.
- Зеркала — сторонние сервисы, их доступность и поведение не контролируются проектом.

## Лицензия

[MIT](LICENSE)
