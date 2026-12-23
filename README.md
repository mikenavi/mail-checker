# Почтовая чекалка для Windows и Linux (.NET 10 + WebView2 / WebKitGTK)

[![Download latest release](https://img.shields.io/badge/Download-latest%20release-2ea44f?style=for-the-badge&logo=github)](https://github.com/mikenavi/mail-checker/releases/latest)

Автономная настольная утилита в системном трее Windows и Linux для фоновой проверки нескольких почтовых ящиков одновременно — **Gmail**, **Яндекс Почта**, **Mail.ru**, **Рамблер** и любых других IMAP-серверов — без открытого браузера и без OAuth.

> Для Linux (GTK 3 + WebKitGTK, StatusNotifierItem / DBusMenu, Secret Service, пути XDG, скрипт сборки `linux-x64` и ограничения окружений) см. [docs/LINUX.md](docs/LINUX.md). Windows-сборка и релизный сценарий ниже сохранены без изменений.

## Скачивание и установка (Windows 10/11)

Готовые сборки публикуются на странице [**GitHub Releases**](https://github.com/mikenavi/mail-checker/releases/latest) автоматически через GitHub Actions ([`.github/workflows/release.yml`](.github/workflows/release.yml)) по тегам `v*`.

### Что входит в релиз

| Файл | Назначение |
| --- | --- |
| `MailChecker.exe` | Компактная однофайловая сборка (**framework-dependent**, `win-x64`). Требует установленный **.NET 10 Desktop Runtime (x64)**. |
| `MailChecker-Standalone.exe` | Автономная однофайловая сборка (**self-contained**, `win-x64`). Включает среду выполнения .NET 10 внутри и **не требует** установки .NET. |
| `SHA256SUMS` | Контрольные суммы SHA-256 файлов релиза. |
| `THIRD_PARTY_NOTICES.md` | Полные лицензии и уведомления о правах всех распространяемых сторонних пакетов (npm, NuGet, WebView2 SDK и .NET 10). |
| `LICENSE` | Лицензия MailChecker (MIT). |

### Установка и запуск

Оба файла — переносимые однофайловые сборки. **`MailChecker-Standalone.exe` полностью работоспособен под своим именем файла** (однофайловый пакет .NET, встроенные ресурсы интерфейса, мьютекс единственного экземпляра, `--exit` и автозапуск не зависят от имени EXE) — его можно запускать напрямую как `MailChecker-Standalone.exe` или установить/переименовать в `MailChecker.exe`.

1. **Простой запуск или ручная установка** (без скриптов):
   - Скачайте `MailChecker.exe` (если установлен .NET 10 Desktop Runtime x64) или `MailChecker-Standalone.exe` (если .NET 10 не установлен).
   - Вы можете запускать файл из любой постоянной папки. Рекомендуемый путь для постоянной установки — `%LocalAppData%\Programs\MailChecker\MailChecker.exe` (можно переименовать скачанный `MailChecker-Standalone.exe` в `MailChecker.exe` или оставить как `MailChecker-Standalone.exe`).
   - При включении автозапуска в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MailChecker` записывается фактический путь запущенного файла (например, `...\MailChecker-Standalone.exe` или `...\MailChecker.exe`) с аргументом `--minimized`. Если переместить файл и запустить основной экземпляр с нового пути, уже включённый автозапуск обновится автоматически.
   - **Обновление вручную**: закройте запущенный MailChecker через правый клик по значку в трее → «Выход» / «Exit» (или выполните `MailChecker-Standalone.exe --exit` / `MailChecker.exe --exit`), затем замените EXE. Данные в `%LocalAppData%\MailChecker` (`settings.json`, `logs\`, `WebView2\`) и пароли приложений в Windows Credential Manager (`MailChecker:mailbox:*`) сохраняются.
2. **Установка и обновление через скрипт** (если клонирован репозиторий):
   ```powershell
   # Для framework-dependent MailChecker.exe:
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -SourceExe .\MailChecker.exe

   # Для автономного MailChecker-Standalone.exe (установит в %LocalAppData%\Programs\MailChecker\MailChecker.exe):
   powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1 -SourceExe .\MailChecker-Standalone.exe
   ```
   Скрипт безопасно завершит уже запущенный экземпляр (включая `MailChecker-Standalone.exe`) через `--exit`, скопирует файл в `%LocalAppData%\Programs\MailChecker\MailChecker.exe` и обновит уже включённый автозапуск.

### Проверка контрольной суммы (`SHA256SUMS`)

Перед запуском рекомендуется проверить целостность скачанного файла в PowerShell и сравнить хеш с соответствующей строкой из `SHA256SUMS`:

```powershell
Get-FileHash .\MailChecker-Standalone.exe -Algorithm SHA256
# или для компактной сборки:
Get-FileHash .\MailChecker.exe -Algorithm SHA256
```

### Microsoft Edge WebView2 Runtime

Ни `MailChecker.exe`, ни `MailChecker-Standalone.exe` **не включают** сам браузерный движок **Microsoft Edge WebView2 Runtime** (внутри встроен только загрузчик `WebView2Loader.dll`). В **Windows 11** и большинстве актуальных систем **Windows 10** Evergreen WebView2 Runtime уже предустановлен. Если его нет, фоновая проверка почты и меню системного трея всё равно продолжат работать, а при открытии окна настроек появится резервный экран со ссылкой на официальную загрузку Microsoft Edge WebView2 Runtime (Evergreen).

### Неподписанные EXE и предупреждение Windows SmartScreen

Релизные `MailChecker.exe` и `MailChecker-Standalone.exe` **не подписаны цифровой подписью (Authenticode)**, поэтому при первом запуске Windows Defender SmartScreen может показать предупреждение «Windows защитила ваш компьютер» (*Windows protected your PC*).

- Релизные файлы собираются автоматически в GitHub Actions из исходного кода этого репозитория; для проверки используйте `SHA256SUMS` или соберите EXE локально из исходников по инструкции ниже.

## Возможности

- **Работа в системном трее (`NotifyIcon`)**:
  - Прозрачная иконка птицы-оригами без цифр: белая в обычном состоянии и красная при ошибке; точка внизу справа показывает непрочитанные письма (оранжевая при 1–9, красная при 10+, отсутствует при 0) независимо от ошибки.
  - Компактная подсказка (tooltip) на самом значке в трее с общей сводкой и ящиками с новыми письмами.
  - Левый клик сразу открывает список ящиков со счётчиками (без всплывающих подсказок при наведении на пункты списка). Повторный клик закрывает список. Выберите ящик, чтобы открыть его в браузере.
  - Средняя кнопка мыши (нажатие колёсика) открывает первый по порядку ящик с непрочитанными письмами и ссылкой на веб-почту. Если такого ящика нет, открывается список.
  - Правый клик открывает служебное меню. Окно настроек доступно через «Manage mailboxes…» / «Настройка ящиков…», там же доступны переключение размера меню (`Menu size` / `Размер меню`: `Small` / `Medium` / `Large` — «Маленький» / «Средний» / «Большой», по умолчанию «Маленький», включая старые конфиги, сохраняется сразу в `settings.json`) и переключение языка (`Language` / `Язык`).
  - Ручная проверка («Check now» / «Проверить сейчас»), быстрое переключение звука/уведомлений, настройка автозапуска с Windows и корректный выход (включая штатное завершение по `--exit`).
- **Поставка в один EXE (`v1.2.0`) и разделение программы и данных**:
  - Два однофайловых `win-x64` варианта со встроенной статической многоразмерной иконкой птицы-оригами и явной версией `1.2.0`, без установщика и автообновлений: компактный framework-dependent `MailChecker.exe` (требует .NET 10 Desktop Runtime) и автономный self-contained `MailChecker-Standalone.exe` (включает .NET 10 внутри).
  - Рекомендуемый каталог установки программы — `%LocalAppData%\Programs\MailChecker\MailChecker.exe` (при этом `MailChecker-Standalone.exe` также можно запускать напрямую под своим именем файла), а пользовательские данные остаются отдельно в `%LocalAppData%\MailChecker` (`settings.json`, `logs\mailchecker.log`, `WebView2\`) и **Windows Credential Manager** (`MailChecker:mailbox:<id>`).
  - При переезде EXE уже включённая запись автозапуска `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MailChecker` автоматически обновляется основным экземпляром на актуальный путь с `--minimized`; выключенный автозапуск никогда не включается сам, а второй экземпляр не может перехватить запись реестра.
- **Три темы настроек (WebView2 + React + shadcn/ui) и полная локализация (EN / RU)**:
  - В списке «Тема» рядом с языком и в меню трея можно выбрать чёрную (по умолчанию), белую или тёмную тему с тёплым серым фоном. Выбор сохраняется после перезапуска.
  - Поддержка двух языков: **English** (по умолчанию, включая старые `settings.json` без поля `language`) и **Русский**.
  - Мгновенное переключение языка без перезапуска через компактный селектор в нижней панели настроек (корректно работает и при `800×540`) или в служебном меню трея с полной синхронизацией WebView2, заголовка окна, fallback-экрана, трея, уведомлений, валидации и активных статусов/ошибок IMAP. Пользовательские названия ящиков не переводятся.
  - Современный интерфейс на компонентах `shadcn/ui` и иконках `lucide-react`, корректно работающий даже в маленьком окне `800×540`: при открытии окна показывается компактный обзор почты (непрочитанные с быстрым открытием, ошибки с деталями и временем последней проверки, спокойное состояние без новых писем), редактор открывается щелчком по строке ящика, через «Настройки» или «Добавить» с защитой несохранённых правок, почта открывается двойным щелчком по строке или клавишей Enter, у каждого ящика есть меню «⋮» (настроить, проверить, переместить выше/ниже, удалить), а порядок ящиков можно менять перетаскиванием или через меню.
  - Тёмная системная рамка и заголовок окна через Windows DWM.
  - Фронтенд встраивается в бинарник как `EmbeddedResource` и раздаётся напрямую через `WebResourceRequested` по виртуальному HTTPS-origin без запуска локального HTTP-сервера.
- **Фоновая проверка IMAP TLS без браузера**:
  - Поддержка **IMAP IDLE** (мгновенное обновление при поступлении или прочтении писем) с периодическим резервным опросом и автоматическим переподключением с экспоненциальной задержкой (backoff).
  - При первых двух неудачных фоновых проверках сохраняется последний известный счётчик и показывается «Переподключение…». После третьей подряд отображается ошибка. Ошибки входа и результат ручного теста подключения видны сразу.
  - Полная изоляция ящиков: ошибка сети или авторизации в одном аккаунте не мешает проверке остальных.
  - Безопасное чтение счётчика непрочитанных (`STATUS UNSEEN` / `ReadOnly`) без изменения флагов писем.
- **Несколько Gmail, Яндексов, Mail.ru и других IMAP одновременно**:
  - Встроенные пресеты серверов (`imap.gmail.com`, `imap.yandex.ru`, `imap.mail.ru`, `imap.rambler.ru`, «Другой IMAP») с автоматической нумерацией новых аккаунтов.
  - Индивидуальная настраиваемая ссылка веб-почты для каждого ящика (кнопка «По логину» подставляет `?authuser=...` для Gmail и `?x-email=...` для Mail.ru).
  - Проверка подключения прямо в форме настройки до сохранения.
- **Уведомления и тихий режим**:
  - Системные уведомления Windows и звуковой сигнал только при **увеличении** числа непрочитанных (без ложного всплеска при первом запуске и после временных обрывов сети).
  - Клик по уведомлению открывает соответствующий ящик в системном браузере.
  - Отключение уведомлений индивидуально по каждому ящику и глобально.
- **Безопасность**:
  - Пароли приложений хранятся **только** в **Windows Credential Manager** (`MailChecker:mailbox:<id>`) и никогда не передаются обратно в WebView2 UI; при смене логина или IMAP-хоста сохранённый пароль не переиспользуется.
  - В `%LocalAppData%\MailChecker\settings.json` сохраняются только несекретные параметры (структурно без поля пароля).
  - Локальный лог `%LocalAppData%\MailChecker\logs\mailchecker.log` очищается от секретов и команд авторизации через `SecretRedactor`.
  - В WebView2 включён строгий CSP, заблокированы внешние сетевые запросы, навигация, всплывающие окна, загрузки, разрешения и host objects; проверяется источник IPC; отключены автозаполнение и автосохранение паролей; профиль WebView2 изолирован в `%LocalAppData%\MailChecker\WebView2`.
  - При открытии веб-почты разрешены только валидные `http://` и `https://` ссылки (проверка через `WebUrlValidator`), открытие выполняется исключительно в системном браузере.

## Структура проекта

```text
.github/
  workflows/release.yml                 # GitHub Actions: сборка, тесты и публикация релизов по тегам v*
MailChecker.sln
Directory.Build.props                   # Общие параметры сборки и явная версия 1.2.0
scripts/
  generate-third-party-notices.mjs      # Генерация релизного THIRD_PARTY_NOTICES.md из восстановленных пакетов
  install.ps1                           # Скрипт установки/обновления одного EXE в %LocalAppData%\Programs\MailChecker
  linux-build.sh           # Воспроизводимый скрипт сборки, проверки зависимостей и запуска для Linux x64
docs/
  LINUX.md                 # Зависимости, сборка, поведение трея и ограничения Linux-порта
src/
  MailChecker.Core/        # Кроссплатформенная бизнес-логика (net10.0)
    Imap/                  # MailKit IMAP TLS/IDLE клиент и координатор воркеров
    Localization/          # Языки (EN по умолчанию / RU), коды ошибок IMAP и локализованные строки C#
    Models/                # Конфигурация ящиков (без паролей), настройки (включая language и trayMenuSize), снимки состояний
    Presets/               # Пресеты Gmail, Яндекс, Mail.ru, Рамблер, Другой IMAP (EN/RU)
    Security/              # Интерфейс хранилища паролей, SecretRedactor, WebUrlValidator
    Services/              # Движок уведомлений/дельт, backoff, --exit, автозапуск (Windows/XDG), локальный Unix IPC
    Storage/               # Канонические пути (AppPaths для Windows, XdgPaths для Linux), атомарное JSON-хранилище
    WebView/               # Общий IPC-мост WebViewBridge и раздача встроенных ресурсов EmbeddedWebAssets
  MailChecker.Web/         # Общий фронтенд настроек (React + TypeScript + Vite + Tailwind v4 + shadcn/ui)
    src/components/        # Шапка, пустой экран, обзор почты, список ящиков, редактор, панель настроек с выбором языка, диалог удаления
    src/components/ui/     # Настоящие компоненты shadcn/ui (Radix + Tailwind v4)
    src/lib/               # Словари и контекст i18n (EN/RU, Windows/Linux), типы IPC, мост WebView2/WebKitGTK, пресеты
  MailChecker.App/         # Windows-хост в трее и тонкое окно WebView2 (net10.0-windows)
    Assets/MailChecker.ico # Статическая многоразмерная иконка EXE и окна (16..256 px)
    Platform/              # Windows Credential Manager (advapi32), реестр HKCU Run, браузер, звук
    UI/                    # Тонкий WebView2 MainForm, иконки и тёмный трей
    TrayApplicationContext.cs
    Program.cs
  MailChecker.Linux/       # Linux-хост: GTK 3 + WebKitGTK, SNI/DBusMenu + X11 fallback, Secret Service (net10.0)
    Native/                # Минимальный P/Invoke слой GLib/GIO/GDBus, GTK 3, WebKit2GTK (4.1/4.0), libsecret-1
    Platform/              # Secret Service (без plaintext fallback), XDG autostart, xdg-open, звук, D-Bus уведомления
    UI/                    # Окно GTK+WebKitGTK, SNI/DBusMenu, GTK-попапы/GtkStatusIcon, рендерер иконок
    LinuxApplicationController.cs
    Program.cs
tests/
  MailChecker.Tests/       # Автотесты ключевой логики, WebViewBridge и Linux-компонентов на синтетических данных (net10.0, xUnit)
```


## Сборка, тесты и публикация

Требуются **.NET 10 SDK** и **Node.js 22+** (при использовании `mise` команды Node выполняются через `mise exec -- ...`).

### 1. Установка зависимостей и сборка фронтенда (`src/MailChecker.Web`)

Перед сборкой `MailChecker.App` обязательно соберите фронтенд, чтобы файлы `src/MailChecker.Web/dist` встроились в `MailChecker.exe` как `EmbeddedResource`:

```bash
cd src/MailChecker.Web
mise exec -- npm ci
mise exec -- npm run typecheck
mise exec -- npm run build
cd ../..
```

*(Если `package-lock.json` ещё не зафиксирован или зависимости обновляются, используйте `mise exec -- npm install` вместо `npm ci`. В среде без `mise` запускайте `npm` напрямую.)*

### 2. Запуск тестов ключевой логики (на Windows и Linux)

Тесты работают полностью на синтетических данных: не подключаются к реальным серверам, не меняют реестр Windows и не запрашивают пароли.

```bash
dotnet test MailChecker.sln
```

### 3. Сборка решения

```bash
dotnet build MailChecker.sln -c Release
```

*(В `MailChecker.App.csproj` включён `EnableWindowsTargeting=true`, поэтому сборка проверяется даже в среде Linux; запуск самого GUI-приложения выполняется на Windows 10/11.)*

### 4. Публикация однофайловых `.exe` для Windows (x64) и релизного `THIRD_PARTY_NOTICES.md`

- **Компактный framework-dependent `MailChecker.exe`** (требует установленный **.NET 10 Desktop Runtime**, `WebView2Loader.dll` включается внутрь через `IncludeNativeLibrariesForSelfExtract=true`):

```bash
dotnet publish src/MailChecker.App/MailChecker.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o publish/framework-dependent
```

- **Автономный self-contained `MailChecker-Standalone.exe`** (включает .NET 10 внутри, не требует отдельной установки .NET; после публикации переименовывается в `MailChecker-Standalone.exe`):

```bash
dotnet publish src/MailChecker.App/MailChecker.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o publish/self-contained
```

- **Генерация релизного `THIRD_PARTY_NOTICES.md`** из локально восстановленных пакетов (npm, NuGet, WebView2 SDK и .NET 10 host/runtime, включая транзитивные зависимости):

```bash
node scripts/generate-third-party-notices.mjs --output publish/release/THIRD_PARTY_NOTICES.md --rid win-x64
```

*(В GitHub Actions при пуше тега `v*`, например `v1.2.0`, workflow [`.github/workflows/release.yml`](.github/workflows/release.yml) автоматически выполняет `npm ci` + сборку Web, обязательные тесты `.NET 10`, обе публикации, проверку запуска `MailChecker.exe --exit` и `MailChecker-Standalone.exe --exit`, генерацию `THIRD_PARTY_NOTICES.md` и `SHA256SUMS` и прикладывает `MailChecker.exe`, `MailChecker-Standalone.exe`, `SHA256SUMS`, `THIRD_PARTY_NOTICES.md` и `LICENSE` к релизу.)*

### 5. Установка и обновление на Windows (для текущего пользователя)

Пути программы и пользовательских данных разделены:

- **Программа**: `%LocalAppData%\Programs\MailChecker\MailChecker.exe`
- **Данные (сохраняются при обновлении)**: `%LocalAppData%\MailChecker` (`settings.json`, `logs\mailchecker.log`, `WebView2\`)
- **Пароли приложений (сохраняются при обновлении)**: Windows Credential Manager (`MailChecker:mailbox:<id>`)

EXE и скрипт установки не подписаны цифровой подписью. Перед запуском проверьте исходники скрипта и используйте свою сборку.

Для установки или обновления одного EXE выполните в Windows PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

Дополнительные параметры:

- `-SourceExe <путь>` — указать конкретный `MailChecker.exe` или `MailChecker-Standalone.exe` (по умолчанию ищется в `publish\MailChecker.exe`, `publish\release\MailChecker.exe`, `publish\framework-dependent\MailChecker.exe` и т. д.).
- `-NoLaunch` — установить/обновить файл без автоматического запуска после копирования.
- `-NonInteractive` — не ждать ручного ввода, если старый процесс нужно закрыть вручную (вернёт код выхода `1` без изменения файлов).

Как скрипт безопасно обрабатывает обновление:

1. Если запущен экземпляр MailChecker (в том числе `MailChecker-Standalone.exe` или копия под другим именем файла) с поддержкой `--exit`, скрипт отправляет ему штатную команду завершения и ждёт выхода процесса и освобождения мьютекса.
2. Если запущена старая версия без `--exit` (код возврата `2`) или процесс не успел завершиться, скрипт **не убивает процесс и не перезаписывает работающий EXE** — он просит закрыть приложение вручную через значок трея («Выход» / «Exit») и продолжает только после завершения процесса.
3. Файл копируется через временный файл в `%LocalAppData%\Programs\MailChecker` с откатом при сбое.
4. Если автозапуск в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\MailChecker` уже был включён, путь обновляется на новый `%LocalAppData%\Programs\MailChecker\MailChecker.exe` с `--minimized`; выключенный автозапуск не включается.

### 6. Сборка и запуск на Linux (`linux-x64`)

Подробное руководство по системным библиотекам, XDG-путям, Secret Service и особенностям трея на разных окружениях Linux находится в [docs/LINUX.md](docs/LINUX.md).

Проверка зависимостей и воспроизводимая сборка:

```bash
./scripts/linux-build.sh --check-deps
./scripts/linux-build.sh
```

Запуск после сборки (или установка для текущего пользователя в `~/.local/bin/mailchecker`):

```bash
./scripts/linux-build.sh --skip-web --run
./scripts/linux-build.sh --install-user
```

### 7. Аргументы командной строки

- `--minimized` (или `/minimized`) — запуск свернутым в системный трей (используется в записи автозапуска Windows).
- `--exit` (или `/exit`) — штатное завершение уже работающего экземпляра через событие завершения и `ExitApplication()` с ожиданием освобождения одноэкземплярного мьютекса. Если процесс не запущен, UI не открывается.
  - Код возврата `0` — работающий экземпляр штатно завершён (или не был запущен).
  - Код возврата `1` — сигнал завершения отправлен, но процесс не успел завершиться за отведённое время.
  - Код возврата `2` — найден работающий экземпляр, но событие завершения недоступно (например, запущена старая версия без `--exit`).

## Настройка паролей приложений (без OAuth)

1. **Gmail** (`imap.gmail.com:993`, TLS):
   - Включите двухэтапную аутентификацию в Google Аккаунте и создайте **Пароль приложения** (16 символов без пробелов).
   - Для нескольких Gmail-аккаунтов задайте индивидуальную ссылку веб-почты, например `https://mail.google.com/mail/u/0/`, `https://mail.google.com/mail/u/1/` или нажмите кнопку **«По логину»** в редакторе ящика.
2. **Яндекс Почта** (`imap.yandex.ru:993`, TLS):
   - Для выбора аккаунта в браузере введите цифры после `uid=` в поле «UID Яндекса» и сохраните ящик. UID хранится в ссылке и не влияет на вход по IMAP.
   - В **Яндекс ID → Безопасность → Пароли приложений** создайте пароль для «Почта».
   - В настройках Яндекс Почты → «Почтовые программы» включите доступ «С сервера `imap.yandex.ru` по протоколу IMAP».
3. **Mail.ru** (`imap.mail.ru:993`, TLS):
   - В **Mail ID → Безопасность → Пароли для внешних приложений** создайте отдельный пароль для IMAP.
4. **Другие IMAP-серверы**:
   - Выберите пресет **«Другой IMAP»**, укажите адрес сервера, порт (`993` для TLS или `143` для STARTTLS), логин, пароль и при желании ссылку веб-почты.
   - Режим «Авто TLS» требует TLS сразу на порту 993 и STARTTLS на остальных портах. Если сервер не поддерживает шифрование, программа не отправит пароль.

## Ограничения

- Графическое приложение `MailChecker.App` предназначено для **Windows 10/11** (`NotifyIcon`, WebView2, Windows Credential Manager через `advapi32.dll`, автозапуск через `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`). Для **Linux** используется отдельный хост `MailChecker.Linux` (GTK 3 + WebKit2GTK, StatusNotifierItem / DBusMenu + X11 `GtkStatusIcon` fallback, Freedesktop Secret Service, пути XDG); подробности и ограничения окружений Linux описаны в [docs/LINUX.md](docs/LINUX.md).
- Для отображения окна настроек требуется установленный **Microsoft Edge WebView2 Runtime (Evergreen)** (предустановлен в Windows 11 и большинстве сборок Windows 10). При его отсутствии окно показывает понятный экран с кнопкой загрузки Runtime, при этом фоновая проверка почты и трей продолжают работать.
- При публикации в один `.exe` используется `IncludeNativeLibrariesForSelfExtract=true` (распаковка `WebView2Loader.dll` во временный каталог пользователя); профиль WebView2 хранится в `%LocalAppData%\MailChecker\WebView2`.
- Перед запуском `dotnet build` / `dotnet publish` необходимо собрать фронтенд (`src/MailChecker.Web/dist`); без `dist/index.html` приложение скомпилируется, но при открытии окна покажет предупреждение об отсутствии встроенного интерфейса.
- Поддерживается авторизация по логину и **паролю приложения** по IMAP TLS; OAuth2-авторизация (требующая регистрации `client_id` у провайдеров) намеренно не используется.
- Для каждого ящика отслеживается одна настраиваемая папка (по умолчанию `INBOX`).
- Системные уведомления используют стандартный `NotifyIcon.ShowBalloonTip` (Windows автоматически отображает их в центре уведомлений без установки MSIX/AppUserModelID).

## Приватность при отправке отчётов об ошибках

В настройках и журналах могут быть адреса почты, имена ящиков, ссылки на веб-почту и идентификаторы аккаунтов. Не прикладывайте к отчётам папку данных, профиль WebView2, пароли приложений и необработанные журналы. Перед отправкой скриншотов скройте личные данные.

## Сторонние компоненты

- Для исходного кода: [уведомления об авторских правах и лицензии компонентов интерфейса](THIRD_PARTY_NOTICES.md).
- Для готовых бинарных релизов (`MailChecker.exe` и `MailChecker-Standalone.exe`): расширенный файл `THIRD_PARTY_NOTICES.md` генерируется при сборке (`scripts/generate-third-party-notices.mjs`) из восстановленных локальных пакетов и включает полные лицензии и уведомления всех распространяемых зависимостей npm, NuGet (включая Microsoft Edge WebView2 SDK и транзитивные пакеты) и .NET 10 (включая `THIRD-PARTY-NOTICES.TXT` среды выполнения).

## Лицензия

[MIT](LICENSE).
