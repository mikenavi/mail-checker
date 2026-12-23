import type { HostPlatform } from "./types";

export type AppLanguage = "en" | "ru";

export const DEFAULT_LANGUAGE: AppLanguage = "en";

export const SUPPORTED_LANGUAGES: ReadonlyArray<{
  code: AppLanguage;
  nativeName: string;
}> = [
  { code: "en", nativeName: "English" },
  { code: "ru", nativeName: "Русский" },
];

export function normalizeLanguage(
  value: string | null | undefined
): AppLanguage {
  if (!value) {
    return DEFAULT_LANGUAGE;
  }

  const trimmed = value.trim().toLowerCase();
  if (
    trimmed === "ru" ||
    trimmed.startsWith("ru-") ||
    trimmed.startsWith("ru_")
  ) {
    return "ru";
  }

  return DEFAULT_LANGUAGE;
}

export function pluralizeRu(
  count: number,
  one: string,
  few: string,
  many: string
): string {
  const n = Math.abs(count) % 100;
  if (n >= 11 && n <= 19) {
    return many;
  }
  const mod = n % 10;
  if (mod === 1) {
    return one;
  }
  if (mod >= 2 && mod <= 4) {
    return few;
  }
  return many;
}

export interface Translations {
  appName: string;
  header: {
    noActiveMailboxes: string;
    unreadCount: (count: number) => string;
    errorsShort: (count: number) => string;
    errorsCount: (count: number) => string;
    noNewMail: string;
    checkingAriaLabel: string;
    checkNow: string;
    checkNowTooltip: string;
    addMailbox: string;
    quitApp: string;
    quitAppTooltip: string;
  };
  trayFallback: {
    banner: string;
  };
  emptyState: {
    title: string;
    description: string;
    addGmail: string;
    securityNote: string;
  };
  mailboxList: {
    asideAriaLabel: string;
    title: string;
    addMailboxAriaLabel: string;
    addMailboxTooltip: string;
    newMailbox: string;
    draft: string;
    fillDetailsHint: string;
    untitled: string;
    doubleClickOpenHint: string;
    notificationsMutedAria: string;
    badgeOff: string;
    badgeAuthError: string;
    badgeError: string;
    statusPending: string;
    statusChecking: string;
    statusError: string;
    statusPoll: string;
    openMail: string;
    delete: string;
  };
  editor: {
    newMailboxHeading: string;
    fallbackHeading: string;
    statusDisabled: string;
    statusPending: string;
    statusChecking: string;
    statusAuthError: string;
    statusNetworkError: string;
    statusPoll: string;
    checkMailboxAria: string;
    checkMailboxTooltip: string;
    retry: string;
    providerLabel: string;
    providerGroupAria: string;
    displayNameLabel: string;
    displayNamePlaceholder: string;
    usernameLabel: string;
    passwordLabel: string;
    passwordNewRequired: string;
    passwordSaved: string;
    passwordNotSet: string;
    passwordKeepPlaceholder: string;
    passwordEnterPlaceholder: string;
    hidePassword: string;
    showPassword: string;
    yandexUidLabel: string;
    yandexUidPlaceholder: string;
    yandexUidHint: string;
    webmailUrlLabel: string;
    fromLogin: string;
    fromLoginGmailTooltip: string;
    fromLoginMailRuTooltip: string;
    openUrl: string;
    imapHostLabel: string;
    imapPortLabel: string;
    securityLabel: string;
    securityAutoTls: string;
    folderLabel: string;
    useIdleLabel: string;
    notificationsLabel: string;
    enabledLabel: string;
    unsavedChanges: string;
    testing: string;
    test: string;
    cancel: string;
    save: string;
  };
  passwordHints: {
    credentialsChanged: string;
    stored: string;
    gmail: string;
    yandex: string;
    mailru: string;
    rambler: string;
    custom: string;
  };
  globalSettings: {
    pollLabel: string;
    pollSeconds: (seconds: number) => string;
    pollMinutes: (minutes: number) => string;
    sound: string;
    notifications: string;
    launchOnStartup: string;
    useLight: string;
    useDark: string;
    languageLabel: string;
    minimizeToTrayHint: string;
    trayUnavailableHint: string;
  };
  deleteDialog: {
    fallbackName: string;
    title: string;
    description: (displayName: string, username?: string) => string;
    cancel: string;
    deleting: string;
    confirm: string;
  };
  discardDialog: {
    title: string;
    description: string;
    keepEditing: string;
    discard: string;
  };
  feedback: {
    savingSettings: string;
    mailboxSaved: string;
    mailboxSavedPreview: string;
    saveFailed: string;
    testingConnection: string;
    testSuccess: (unreadCount: number, supportsIdle: boolean) => string;
    testFailed: string;
    deleteFailed: string;
    openWebmailMissingUrl: string;
    closeError: string;
  };
  bridge: {
    previewImapOnlyDesktop: string;
    previewBrowserOnlyDesktop: string;
    noHostConnection: string;
    requestTimeout: string;
  };
  presets: {
    yandexName: string;
    ramblerName: string;
    customName: string;
    gmailAppPasswordHint: string;
    gmailMultiAccountHint: string;
    yandexAppPasswordHint: string;
    yandexMultiAccountHint: string;
    mailruAppPasswordHint: string;
    mailruMultiAccountHint: string;
    ramblerAppPasswordHint: string;
    ramblerMultiAccountHint: string;
    customAppPasswordHint: string;
    customMultiAccountHint: string;
  };
}

const EN_TRANSLATIONS: Translations = {
  appName: "Mail Checker",
  header: {
    noActiveMailboxes: "No active mailboxes",
    unreadCount: (count) => `${count} unread`,
    errorsShort: (count) => `· ${count} err.`,
    errorsCount: (count) => (count === 1 ? "1 error" : `${count} errors`),
    noNewMail: "No new mail",
    checkingAriaLabel: "Checking mail",
    checkNow: "Check now",
    checkNowTooltip: "Check all active mailboxes (F5)",
    addMailbox: "Add mailbox",
    quitApp: "Quit",
    quitAppTooltip: "Exit Mail Checker completely (Ctrl+Q)",
  },
  trayFallback: {
    banner:
      "No system tray detected in this session. Mail checking stays active while this window is open; closing the window exits the app.",
  },
  emptyState: {
    title: "Add your first mailbox",
    description:
      "Monitor multiple Gmail, Yandex, Mail.ru, and custom IMAP accounts from the system tray — no open browser and no OAuth required.",
    addGmail: "Add Gmail",
    securityNote:
      "App passwords are stored locally in Windows Credential Manager.",
  },
  mailboxList: {
    asideAriaLabel: "Mailboxes",
    title: "Mailboxes",
    addMailboxAriaLabel: "Add mailbox",
    addMailboxTooltip: "Add another mailbox",
    newMailbox: "New mailbox",
    draft: "Draft",
    fillDetailsHint: "Fill in the details on the right",
    untitled: "Untitled",
    doubleClickOpenHint: "Double-click to open webmail",
    notificationsMutedAria: "Notifications muted",
    badgeOff: "Off",
    badgeAuthError: "Auth",
    badgeError: "Error",
    statusPending: "pending",
    statusChecking: "checking…",
    statusError: "failed",
    statusPoll: "poll",
    openMail: "Open mail",
    delete: "Delete",
  },
  editor: {
    newMailboxHeading: "New mailbox",
    fallbackHeading: "Mailbox settings",
    statusDisabled: "Disabled",
    statusPending: "Pending",
    statusChecking: "Checking…",
    statusAuthError: "Auth error",
    statusNetworkError: "Connection error",
    statusPoll: "Poll",
    checkMailboxAria: "Check this mailbox",
    checkMailboxTooltip: "Check this mailbox now",
    retry: "Retry",
    providerLabel: "Provider",
    providerGroupAria: "IMAP provider",
    displayNameLabel: "Mailbox name",
    displayNamePlaceholder: "e.g., Work Gmail",
    usernameLabel: "Username / Email",
    passwordLabel: "App password",
    passwordNewRequired: "New password required",
    passwordSaved: "Saved",
    passwordNotSet: "Not set",
    passwordKeepPlaceholder: "Leave blank to keep current",
    passwordEnterPlaceholder: "Enter app password",
    hidePassword: "Hide",
    showPassword: "Show",
    yandexUidLabel: "Yandex UID",
    yandexUidPlaceholder: "Optional",
    yandexUidHint:
      "Enter the digits after uid= from your Yandex Mail URL. The link updates automatically.",
    webmailUrlLabel: "Webmail URL",
    fromLogin: "From login",
    fromLoginGmailTooltip:
      "Insert ?authuser= to open the matching Gmail account",
    fromLoginMailRuTooltip:
      "Insert ?x-email= to open the matching Mail.ru mailbox",
    openUrl: "Open",
    imapHostLabel: "IMAP server",
    imapPortLabel: "Port",
    securityLabel: "Encryption",
    securityAutoTls: "Auto TLS",
    folderLabel: "Folder",
    useIdleLabel: "Instant updates via IMAP IDLE",
    notificationsLabel: "System notifications and sound for this mailbox",
    enabledLabel: "Mailbox enabled (check in background)",
    unsavedChanges: "Unsaved changes",
    testing: "Testing…",
    test: "Test",
    cancel: "Cancel",
    save: "Save",
  },
  passwordHints: {
    credentialsChanged:
      "Username or server changed — re-enter the app password for this connection.",
    stored: "Password is stored in Windows Credential Manager.",
    gmail:
      "Enter the 16-character Google app password. Stored securely in Windows.",
    yandex:
      "Create an app password in Yandex ID and enable IMAP. Stored securely in Windows.",
    mailru:
      "Create an external app password in Mail ID. Stored securely in Windows.",
    rambler:
      "Enable IMAP access in Rambler Mail settings. Stored securely in Windows.",
    custom:
      "IMAP app password without OAuth. Stored locally in Windows Credential Manager.",
  },
  globalSettings: {
    pollLabel: "Poll",
    pollSeconds: (seconds) => `${seconds} sec`,
    pollMinutes: (minutes) => `${minutes} min`,
    sound: "Sound",
    notifications: "Notifications",
    launchOnStartup: "Start with Windows",
    useLight: "Switch to light theme",
    useDark: "Switch to dark theme",
    languageLabel: "Interface language",
    minimizeToTrayHint: "Closing minimizes to tray",
    trayUnavailableHint: "No system tray · closing exits",
  },
  deleteDialog: {
    fallbackName: "mailbox",
    title: "Delete mailbox?",
    description: (displayName, username) =>
      `Mailbox "${displayName}"${username ? ` (${username})` : ""} will be removed from monitoring. The saved app password will also be deleted from Windows Credential Manager.`,
    cancel: "Cancel",
    deleting: "Deleting…",
    confirm: "Delete",
  },
  discardDialog: {
    title: "Discard changes?",
    description: "Unsaved mailbox changes will be lost.",
    keepEditing: "Keep editing",
    discard: "Discard",
  },
  feedback: {
    savingSettings: "Saving settings…",
    mailboxSaved: "Mailbox saved. Background check started.",
    mailboxSavedPreview: "Mailbox saved (preview mode).",
    saveFailed: "Failed to save mailbox settings.",
    testingConnection: "Connecting to IMAP server over TLS…",
    testSuccess: (unreadCount, supportsIdle) =>
      `Connection successful · Unread: ${unreadCount} · ${supportsIdle ? "IDLE supported" : "polling mode"}`,
    testFailed: "Failed to test connection.",
    deleteFailed: "Failed to delete mailbox.",
    openWebmailMissingUrl: "Specify a webmail URL.",
    closeError: "Close",
  },
  bridge: {
    previewImapOnlyDesktop:
      "IMAP connection test is available in the Windows desktop app (WebView2).",
    previewBrowserOnlyDesktop:
      "Opening the system browser is available in the desktop app.",
    noHostConnection: "No connection to the application host.",
    requestTimeout: "Timed out waiting for a response from the application.",
  },
  presets: {
    yandexName: "Yandex",
    ramblerName: "Rambler",
    customName: "Other IMAP",
    gmailAppPasswordHint:
      "Enable 2-Step Verification in your Google Account and create an App Password (16 characters, no spaces).",
    gmailMultiAccountHint:
      "Click \"From login\" to insert the mailbox email into the Gmail URL.",
    yandexAppPasswordHint:
      "In Yandex ID → Security → App passwords, create a password for Mail and enable IMAP access.",
    yandexMultiAccountHint:
      "Enter your Yandex UID or copy the inbox URL with the uid parameter from your browser.",
    mailruAppPasswordHint:
      "In Mail ID → Security → Passwords for external apps, create a separate password with IMAP access.",
    mailruMultiAccountHint:
      "Use \"From login\" for x-email or specify any custom webmail URL.",
    ramblerAppPasswordHint:
      "Enable IMAP access for mail clients in Rambler Mail settings.",
    ramblerMultiAccountHint:
      "You can specify a URL for a specific folder or webmail view.",
    customAppPasswordHint:
      "Specify the server, port (993 for TLS or 143 for STARTTLS), username, and app password.",
    customMultiAccountHint:
      "Specify a webmail URL (https://...) if you want to open the mailbox from the tray.",
  },
};

const RU_TRANSLATIONS: Translations = {
  appName: "Почтовая чекалка",
  header: {
    noActiveMailboxes: "Нет активных ящиков",
    unreadCount: (count) =>
      `${count} ${pluralizeRu(count, "непрочитанное", "непрочитанных", "непрочитанных")}`,
    errorsShort: (count) => `· ${count} ош.`,
    errorsCount: (count) => `Ошибок: ${count}`,
    noNewMail: "Новых писем нет",
    checkingAriaLabel: "Идёт проверка",
    checkNow: "Проверить сейчас",
    checkNowTooltip: "Проверить все активные ящики (F5)",
    addMailbox: "Добавить ящик",
    quitApp: "Выход",
    quitAppTooltip: "Полностью завершить работу приложения (Ctrl+Q)",
  },
  trayFallback: {
    banner:
      "В этой сессии системный трей не обнаружен. Проверка почты работает, пока открыто окно; закрытие окна завершит приложение.",
  },
  emptyState: {
    title: "Добавьте первый почтовый ящик",
    description:
      "Отслеживайте сразу несколько аккаунтов Gmail, Яндекса, Mail.ru и других IMAP-серверов в системном трее без открытого браузера и без OAuth.",
    addGmail: "Добавить Gmail",
    securityNote:
      "Пароли приложений сохраняются локально в Диспетчере учётных данных Windows.",
  },
  mailboxList: {
    asideAriaLabel: "Ящики",
    title: "Ящики",
    addMailboxAriaLabel: "Добавить ящик",
    addMailboxTooltip: "Добавить ещё один ящик",
    newMailbox: "Новый ящик",
    draft: "Черновик",
    fillDetailsHint: "Заполните параметры справа",
    untitled: "Без названия",
    doubleClickOpenHint: "Двойной щелчок открывает почту",
    notificationsMutedAria: "Уведомления отключены",
    badgeOff: "Выкл",
    badgeAuthError: "Вход",
    badgeError: "Ошибка",
    statusPending: "ожидание",
    statusChecking: "проверка…",
    statusError: "сбой",
    statusPoll: "опрос",
    openMail: "Открыть почту",
    delete: "Удалить",
  },
  editor: {
    newMailboxHeading: "Новый почтовый ящик",
    fallbackHeading: "Настройка ящика",
    statusDisabled: "Отключён",
    statusPending: "Ожидание",
    statusChecking: "Проверка…",
    statusAuthError: "Ошибка входа",
    statusNetworkError: "Ошибка сети",
    statusPoll: "Опрос",
    checkMailboxAria: "Проверить этот ящик",
    checkMailboxTooltip: "Проверить этот ящик сейчас",
    retry: "Повторить",
    providerLabel: "Провайдер",
    providerGroupAria: "Провайдер IMAP",
    displayNameLabel: "Название ящика",
    displayNamePlaceholder: "Например: Gmail рабочий",
    usernameLabel: "Логин / Email",
    passwordLabel: "Пароль приложения",
    passwordNewRequired: "Нужен новый пароль",
    passwordSaved: "Сохранён",
    passwordNotSet: "Не задан",
    passwordKeepPlaceholder: "Оставьте пустым, чтобы не менять",
    passwordEnterPlaceholder: "Введите пароль приложения",
    hidePassword: "Скрыть",
    showPassword: "Показать",
    yandexUidLabel: "UID Яндекса",
    yandexUidPlaceholder: "Необязательно",
    yandexUidHint:
      "Введите цифры после uid= из адреса почты. Ссылка обновится автоматически.",
    webmailUrlLabel: "Ссылка веб-почты",
    fromLogin: "По логину",
    fromLoginGmailTooltip:
      "Подставить ?authuser= для открытия нужного Gmail-аккаунта",
    fromLoginMailRuTooltip:
      "Подставить ?x-email= для открытия нужного ящика Mail.ru",
    openUrl: "Открыть",
    imapHostLabel: "IMAP-сервер",
    imapPortLabel: "Порт",
    securityLabel: "Шифрование",
    securityAutoTls: "Авто TLS",
    folderLabel: "Папка",
    useIdleLabel: "Мгновенные обновления через IMAP IDLE",
    notificationsLabel: "Системные уведомления и звук для этого ящика",
    enabledLabel: "Ящик включён (проверять в фоне)",
    unsavedChanges: "Не сохранено",
    testing: "Проверка…",
    test: "Проверить",
    cancel: "Отмена",
    save: "Сохранить",
  },
  passwordHints: {
    credentialsChanged:
      "Логин или сервер изменён — введите пароль приложения заново для этого подключения.",
    stored: "Пароль хранится в Диспетчере учётных данных Windows.",
    gmail:
      "Введите 16 символов из пароля приложения Google. Пароль хранится в Windows.",
    yandex:
      "Создайте пароль приложения в Яндекс ID и включите IMAP. Пароль хранится в Windows.",
    mailru:
      "Создайте пароль для внешнего приложения в Mail ID. Пароль хранится в Windows.",
    rambler:
      "Включите доступ по IMAP в настройках Рамблера. Пароль хранится в Windows.",
    custom:
      "Пароль приложения IMAP без OAuth. Хранится локально в Windows Credential Manager.",
  },
  globalSettings: {
    pollLabel: "Опрос",
    pollSeconds: (seconds) => `${seconds} сек`,
    pollMinutes: (minutes) => `${minutes} мин`,
    sound: "Звук",
    notifications: "Уведомления",
    launchOnStartup: "Автозапуск с Windows",
    useLight: "Включить светлую тему",
    useDark: "Включить тёмную тему",
    languageLabel: "Язык интерфейса",
    minimizeToTrayHint: "Закрытие окна сворачивает в трей",
    trayUnavailableHint: "Трей недоступен · закрытие завершает работу",
  },
  deleteDialog: {
    fallbackName: "ящик",
    title: "Удалить почтовый ящик?",
    description: (displayName, username) =>
      `Ящик «${displayName}»${username ? ` (${username})` : ""} будет удалён из проверки. Сохранённый пароль приложения также будет удалён из Диспетчера учётных данных Windows.`,
    cancel: "Отмена",
    deleting: "Удаление…",
    confirm: "Удалить",
  },
  discardDialog: {
    title: "Сбросить изменения?",
    description: "Несохранённые данные ящика будут потеряны.",
    keepEditing: "Продолжить редактирование",
    discard: "Сбросить",
  },
  feedback: {
    savingSettings: "Сохранение настроек…",
    mailboxSaved: "Ящик сохранён. Проверка запущена в фоне.",
    mailboxSavedPreview: "Ящик сохранён (режим предпросмотра).",
    saveFailed: "Не удалось сохранить настройки ящика.",
    testingConnection: "Подключение к IMAP-серверу по TLS…",
    testSuccess: (unreadCount, supportsIdle) =>
      `Подключение успешно · Непрочитанных: ${unreadCount} · ${supportsIdle ? "IDLE поддерживается" : "режим опроса"}`,
    testFailed: "Не удалось проверить подключение.",
    deleteFailed: "Не удалось удалить ящик.",
    openWebmailMissingUrl: "Укажите ссылку веб-почты.",
    closeError: "Закрыть",
  },
  bridge: {
    previewImapOnlyDesktop:
      "Проверка IMAP доступна в настольном приложении Windows (WebView2).",
    previewBrowserOnlyDesktop:
      "Открытие системного браузера доступно в настольном приложении.",
    noHostConnection: "Нет соединения с хостом приложения.",
    requestTimeout: "Превышено время ожидания ответа от приложения.",
  },
  presets: {
    yandexName: "Яндекс",
    ramblerName: "Рамблер",
    customName: "Другой IMAP",
    gmailAppPasswordHint:
      "Включите 2FA в Google Аккаунте и создайте пароль приложения (16 символов без пробелов).",
    gmailMultiAccountHint:
      "Кнопка «По логину» подставит адрес ящика в ссылку Gmail.",
    yandexAppPasswordHint:
      "В Яндекс ID → Безопасность → Пароли приложений создайте пароль для «Почта» и включите IMAP.",
    yandexMultiAccountHint:
      "Для каждого ящика скопируйте ссылку входящих с параметром uid из браузера.",
    mailruAppPasswordHint:
      "В Mail ID → Безопасность → Пароли для внешних приложений создайте пароль с доступом по IMAP.",
    mailruMultiAccountHint:
      "Можно подставить параметр x-email по логину или указать свою ссылку.",
    ramblerAppPasswordHint:
      "В настройках Рамблер/почты включите доступ почтовых программ по IMAP.",
    ramblerMultiAccountHint:
      "Можно указать ссылку на нужную папку или почтовый интерфейс.",
    customAppPasswordHint:
      "Укажите сервер, порт (993 для TLS или 143 для STARTTLS), логин и пароль приложения.",
    customMultiAccountHint:
      "Укажите ссылку на веб-интерфейс почты (https://...), если нужно открывать ящик из трея.",
  },
};

const EN_LINUX_TRANSLATIONS: Translations = {
  ...EN_TRANSLATIONS,
  emptyState: {
    ...EN_TRANSLATIONS.emptyState,
    securityNote:
      "App passwords are stored locally in the system keyring (Secret Service).",
  },
  passwordHints: {
    ...EN_TRANSLATIONS.passwordHints,
    stored: "Password is stored in the system keyring (Secret Service).",
    gmail:
      "Enter the 16-character Google app password. Stored securely in Secret Service.",
    yandex:
      "Create an app password in Yandex ID and enable IMAP. Stored securely in Secret Service.",
    mailru:
      "Create an external app password in Mail ID. Stored securely in Secret Service.",
    rambler:
      "Enable IMAP access in Rambler Mail settings. Stored securely in Secret Service.",
    custom:
      "IMAP app password without OAuth. Stored locally in Secret Service.",
  },
  globalSettings: {
    ...EN_TRANSLATIONS.globalSettings,
    launchOnStartup: "Start on login",
  },
  deleteDialog: {
    ...EN_TRANSLATIONS.deleteDialog,
    description: (displayName, username) =>
      `Mailbox "${displayName}"${username ? ` (${username})` : ""} will be removed from monitoring. The saved app password will also be deleted from the system keyring (Secret Service).`,
  },
  bridge: {
    ...EN_TRANSLATIONS.bridge,
    previewImapOnlyDesktop:
      "IMAP connection test is available in the desktop app.",
  },
};

const RU_LINUX_TRANSLATIONS: Translations = {
  ...RU_TRANSLATIONS,
  emptyState: {
    ...RU_TRANSLATIONS.emptyState,
    securityNote:
      "Пароли приложений сохраняются локально в системной связке ключей (Secret Service).",
  },
  passwordHints: {
    ...RU_TRANSLATIONS.passwordHints,
    stored: "Пароль хранится в системной связке ключей (Secret Service).",
    gmail:
      "Введите 16 символов из пароля приложения Google. Пароль хранится в Secret Service.",
    yandex:
      "Создайте пароль приложения в Яндекс ID и включите IMAP. Пароль хранится в Secret Service.",
    mailru:
      "Создайте пароль для внешнего приложения в Mail ID. Пароль хранится в Secret Service.",
    rambler:
      "Включите доступ по IMAP в настройках Рамблера. Пароль хранится в Secret Service.",
    custom:
      "Пароль приложения IMAP без OAuth. Хранится локально в Secret Service.",
  },
  globalSettings: {
    ...RU_TRANSLATIONS.globalSettings,
    launchOnStartup: "Автозапуск при входе",
  },
  deleteDialog: {
    ...RU_TRANSLATIONS.deleteDialog,
    description: (displayName, username) =>
      `Ящик «${displayName}»${username ? ` (${username})` : ""} будет удалён из проверки. Сохранённый пароль приложения также будет удалён из системной связки ключей (Secret Service).`,
  },
  bridge: {
    ...RU_TRANSLATIONS.bridge,
    previewImapOnlyDesktop:
      "Проверка IMAP доступна в настольном приложении.",
  },
};

export function getTranslations(
  language: AppLanguage,
  platform: HostPlatform = "windows"
): Translations {
  if (platform === "linux") {
    return language === "ru" ? RU_LINUX_TRANSLATIONS : EN_LINUX_TRANSLATIONS;
  }
  return language === "ru" ? RU_TRANSLATIONS : EN_TRANSLATIONS;
}
