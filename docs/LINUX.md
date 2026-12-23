# MailChecker для Linux (GTK 3 + WebKitGTK)

Linux-хост (`src/MailChecker.Linux`) использует общую бизнес-логику `MailChecker.Core` (.NET 10, MailKit IMAP TLS/IDLE), общий интерфейс настроек `MailChecker.Web` (React + shadcn/ui, темы, EN/RU) и общий IPC-мост `WebViewBridge`. Платформенный слой изолирован в `MailChecker.Linux` без изменения Windows-сборки и Windows-релизного сценария.

## Зависимости

### Для сборки (`linux-x64`)

- **.NET 10 SDK** (`dotnet`)
- **Node.js 22+** и `npm` (для сборки фронтенда `src/MailChecker.Web/dist`, который встраивается в сборку как `EmbeddedResource`)

### Для запуска на Linux

Приложение использует минимальный нативный стек через динамическую загрузку системных библиотек (без дополнительных NuGet-зависимостей в `MailChecker.Linux`):

- **GTK 3** (`libgtk-3.so.0`, `libgdk-3.so.0`, `libgdk_pixbuf-2.0.so.0`, `libglib-2.0.so.0`, `libgobject-2.0.so.0`, `libgio-2.0.so.0`)
- **WebKit2GTK** (`libwebkit2gtk-4.1.so.0`, с автоматическим откатом на `libwebkit2gtk-4.0.so.37` и соответствующий `libjavascriptcoregtk`)
- **libsecret** (`libsecret-1.so.0`) и запущенная служба **Freedesktop Secret Service** (например, `gnome-keyring-daemon` или KWallet с включённым Secret Service API)
- **URL-открыватель браузера**: `xdg-open` (из `xdg-utils`) или `gio`
- **Опционально для звука уведомлений**: `canberra-gtk-play`, `pw-play`, `paplay` или `aplay` (при их отсутствии уведомления продолжают работать без сбоев)
- **Опционально для .NET framework-dependent запуска**: **.NET 10 Runtime** (или соберите с `--self-contained`, чтобы включить рантайм в поставку)

Примеры команд установки системных пакетов (скрипт сборки сам пакеты не устанавливает):

- **Debian / Ubuntu**:
  ```bash
  sudo apt install libgtk-3-0 libwebkit2gtk-4.1-0 libsecret-1-0 xdg-utils gnome-keyring
  ```
- **Fedora**:
  ```bash
  sudo dnf install gtk3 webkit2gtk4.1 libsecret xdg-utils
  ```
- **Arch Linux**:
  ```bash
  sudo pacman -S gtk3 webkit2gtk-4.1 libsecret xdg-utils
  ```

Проверить наличие зависимостей без сборки и без установки пакетов:

```bash
./scripts/linux-build.sh --check-deps
```

## Сборка и запуск (`linux-x64`)

### Быстрая воспроизводимая сборка

```bash
./scripts/linux-build.sh
```

Скрипт соберёт `src/MailChecker.Web`, выполнит `npm run typecheck` и `npm run build`, затем опубликует `MailChecker.Linux` в `publish/linux-x64/mailchecker`.

Полезные опции скрипта:

- `./scripts/linux-build.sh --self-contained` — автономная сборка `linux-x64` без необходимости устанавливать .NET 10 Runtime.
- `./scripts/linux-build.sh --single-file` — публикация с `-p:PublishSingleFile=true`.
- `./scripts/linux-build.sh --skip-web` — пропустить пересборку фронтенда, если `src/MailChecker.Web/dist/index.html` уже актуален.
- `./scripts/linux-build.sh --run` — запустить собранный бинарник после сборки (дополнительные флаги передаются после `--`, например `./scripts/linux-build.sh --skip-web --run -- --minimized`).
- `./scripts/linux-build.sh --install-user` — установить сборку в `~/.local/share/mailchecker/app`, создать симлинк `~/.local/bin/mailchecker` и пункт меню приложений `~/.local/share/applications/mailchecker.desktop` (с предварительной штатной остановкой запущенного экземпляра через `--exit`).

### Аргументы командной строки

- `--minimized` (или `/minimized`) — запуск в фоне без показа окна настроек (используется в записи автозапуска).
- `--exit` (или `/exit`) — штатное завершение уже работающего экземпляра по локальному Unix-сокету с ожиданием освобождения блокировки.
  - Код возврата `0`: экземпляр штатно завершён (или не был запущен).
  - Код возврата `1`: сигнал отправлен, но процесс не завершился в отведённое время.
  - Код возврата `2`: блокировка занята, но управляющий сокет недоступен.
- Повторный запуск `mailchecker` без `--exit` активирует и выводит на передний план окно настроек уже работающего экземпляра.
- Поддерживаются штатные POSIX-сигналы `SIGTERM` и `SIGINT`.

## Пути XDG, автозапуск и безопасность

- **Конфигурация (без паролей)**: `${XDG_CONFIG_HOME:-~/.config}/mailchecker/settings.json`
- **Журналы (с очисткой секретов `SecretRedactor`)**: `${XDG_STATE_HOME:-~/.local/state}/mailchecker/logs/mailchecker.log`
- **Пользовательский автозапуск**: `${XDG_CONFIG_HOME:-~/.config}/autostart/mailchecker.desktop`
  - При переезде бинарника уже включённая запись автозапуска обновляется только основным экземпляром; выключенный автозапуск никогда не включается сам; второй экземпляр не изменяет запись.
- **Локальный IPC одного экземпляра**: `${XDG_RUNTIME_DIR}/mailchecker/instance.lock` и `control.sock` (каталог `0700`, сокет `0600`; при отсутствии `XDG_RUNTIME_DIR` используется `~/.local/state/mailchecker/run`, а при превышении лимита длины пути Unix-сокета — короткий каталог в `/tmp/mailchecker-<user>`). Сокет принимает только фиксированные команды `ACTIVATE` и `EXIT` (до 64 байт) и никогда не отдаёт секреты.
- **Пароли приложений**: хранятся **только** в Freedesktop Secret Service (`libsecret-1`, схема `org.mailchecker.MailboxPassword`, атрибуты `service=mailchecker` и `target=MailChecker:mailbox:<id>`). Plaintext fallback отсутствует: если связка ключей заблокирована или недоступна, сохранение/чтение возвращает понятную ошибку и ничего не записывает на диск.
- **Изоляция WebKitGTK**:
  - Используется эфемерный `WebKitWebContext` (без сохранения cookies/кэша/автозаполнения на диск).
  - Фронтенд отдаётся только из встроенных ресурсов по собственной схеме `mailchecker://app.mailchecker.local/index.html` без локального HTTP-сервера.
  - Заблокированы внешние навигации, всплывающие окна, загрузки, запросы разрешений, DevTools и контекстное меню вне полей ввода; в `index.html` встроен строгий CSP (`default-src 'none'; connect-src 'none'; ...`).
  - Входящие IPC-сообщения `window.webkit.messageHandlers.mailchecker` принимаются только с доверенного origin `mailchecker://app.mailchecker.local/`.
  - Ссылки веб-почты проходят проверку `WebUrlValidator` (`http://` и `https://`) и открываются в системном браузере через `xdg-open` / `gio open` без вызова оболочки.

## Поведение системного трея по окружениям рабочего стола

1. **KDE Plasma (X11 и Wayland), XFCE (StatusNotifier), LXQt, Waybar / Sway / Hyprland**:
   - Используется `org.kde.StatusNotifierItem` (`/StatusNotifierItem`) + `com.canonical.dbusmenu` (`/MenuBar`) с динамическим рендерингом прозрачной иконки птицы-оригами (белая в обычном состоянии, красная при ошибке) и точкой непрочитанных внизу справа (оранжевая при 1–9, красная при 10+, отсутствует при 0).
   - **ЛКМ (`Activate`)**: открывает список ящиков (на X11 нативное `GtkMenu`, на Wayland компактное всплывающее окно GTK, закрывающееся по клику, Escape или потере фокуса).
   - **СКМ (`SecondaryActivate`)**: открывает первый по порядку активный ящик с непрочитанными письмами и ссылкой веб-почты; если такого нет, открывает список ящиков.
   - **ПКМ (`Menu` / `ContextMenu`)**: открывает служебное меню (`Check now`, `Manage mailboxes…`, `Sound & notifications`, `Launch on login`, `Menu size`, `Language`, `Theme` (`Black`, `White`, `Dark`), `Exit`) плюс подменю `Mailboxes` в качестве страховки.
2. **GNOME / Ubuntu (с расширением AppIndicator / KStatusNotifierItem)**:
   - Расширение GNOME обычно открывает `com.canonical.dbusmenu` на любой клик вместо вызова `Activate`, поэтому при обнаружении GNOME/Ubuntu/Unity/Pantheon/Budgie список ящиков автоматически размещается прямо в верхней части `DBusMenu` над служебными командами. СКМ (`SecondaryActivate`) работает там, где расширение его пробрасывает.
3. **Минимальные X11-окружения без `StatusNotifierWatcher` (i3, Openbox, Awesome и др.)**:
   - Автоматически включается резервный `GtkStatusIcon` (и сразу скрывается при появлении `StatusNotifierWatcher`, без дублирования иконок). Поддерживает ЛКМ (список ящиков), СКМ (первый непрочитанный) и ПКМ (служебное меню).
4. **Сессия без системного трея (например, базовый GNOME без расширения AppIndicator)**:
   - Через короткую паузу определения трея (~1,5 с) приложение переключается в резервный режим без трея: открывает окно настроек (если не передан `--minimized`), показывает информационную полосу и кнопку «Выход» / «Quit» (а также `Ctrl+Q`) прямо в окне. Закрытие окна в этом режиме штатно завершает приложение вместо скрытия в недоступный фон. Повторный запуск `mailchecker` из меню приложений или терминала всегда возвращает окно настроек.

## Известные ограничения

- В чистых Wayland-композиторах без `StatusNotifierWatcher` (например, GNOME без расширения AppIndicator) значок трея не отображается на уровне протокола окружения: в этом случае используется резервный оконный режим с доступом к проверке, ящикам, настройкам и выходу.
- На Wayland позиционирование всплывающего окна списка ящиков по точным экранным координатам ограничено самим протоколом Wayland (композитор сам выбирает позицию toplevel-окна); на X11 используется нативное `GtkMenu` у курсора.
- Если в системе не установлен `libwebkit2gtk-4.1-0` (или `4.0`), окно настроек показывает нативный резервный экран GTK с инструкцией по установке пакета и кнопками «Повторить» / «Выйти», при этом фоновая проверка IMAP и трей продолжают работать.
- Если в системе нет запущенного Secret Service (например, минимальный WM без `gnome-keyring-daemon` или KWallet), сохранение и чтение паролей намеренно блокируется без отката на открытый файл.
- Кликабельность системных уведомлений (`ActionInvoked` -> открытие веб-почты) зависит от поддержки действий демоном уведомлений конкретного окружения (поддерживается в GNOME Shell, KDE Plasma, dunst, mako, XFCE notifyd).
- Настройки размера меню трея (`Small` / `Medium` / `Large`) применяются к нативным GTK-меню и всплывающему окну списка; внешний вид системного `DBusMenu` рендерится самой панелью рабочего стола.
