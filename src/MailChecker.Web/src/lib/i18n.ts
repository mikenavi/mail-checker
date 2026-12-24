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
    loading: string;
    noActiveMailboxes: string;
    unreadCount: (count: number) => string;
    errorsShort: (count: number) => string;
    errorsCount: (count: number) => string;
    noNewMail: string;
    checkingAriaLabel: string;
    checkNow: string;
    checkNowTooltip: string;
    addMailbox: string;
    backToOverview: string;
    backToOverviewTooltip: string;
    quitApp: string;
    quitAppTooltip: string;
    pausedUntil: (until: string) => string;
    resumeAlertsTooltip: string;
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
    checkAllAriaLabel: string;
    addMailboxAriaLabel: string;
    addMailboxTooltip: string;
    newMailbox: string;
    draft: string;
    fillDetailsHint: string;
    untitled: string;
    doubleClickOpenHint: string;
    notificationsMutedAria: string;
    badgeOff: string;
    statusPending: string;
    reconnecting: string;
    statusChecking: string;
    statusError: string;
    statusPoll: string;
    openMail: string;
    openMailMissingUrlTooltip: string;
    actionsAriaLabel: (name: string) => string;
    menuConfigure: string;
    menuHistory: string;
    menuCheckNow: string;
    menuMoveUp: string;
    menuMoveDown: string;
    menuDelete: string;
    dragHint: string;
    delete: string;
  };
  overview: {
    title: string;
    checkingNow: string;
    lastCheckAt: (time: string) => string;
    lastAttemptAt: (time: string) => string;
    waitingFirstCheck: string;
    allPausedShort: string;
    unreadHeading: string;
    unreadSummary: (totalUnread: number, mailboxCount: number) => string;
    open: string;
    staleUnreadTooltip: string;
    errorsHeading: string;
    configure: string;
    history: string;
    unknownError: string;
    allReadTitle: string;
    allReadDescription: string;
    otherMailboxesClear: string;
    pausedTitle: string;
    pausedDescription: string;
    initialCheckTitle: string;
    waitingTitle: string;
    activeCount: (count: number) => string;
    idleCount: (count: number) => string;
    disabledCount: (count: number) => string;
    settingsHint: string;
  };
  editor: {
    newMailboxHeading: string;
    fallbackHeading: string;
    tabSettings: string;
    tabHistory: string;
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
  history: {
    sessionCaption: string;
    eventsCount: (count: number) => string;
    emptyTitle: string;
    emptyDescription: string;
    checkNow: string;
    kinds: {
      error: string;
      reconnect: string;
      recovered: string;
    };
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
    title: string;
    back: string;
    appearance: string;
    checking: string;
    startup: string;
    backup: string;
    exportFile: string;
    importFile: string;
    backupHint: string;
    exported: string;
    imported: string;
    cleanupWarning: string;
    replaceTitle: string;
    incoming: string;
    removed: string;
    missing: string;
    autoStart: string;
    on: string;
    off: string;
    replace: string;
    cancel: string;
    draftHint: string;
    traySize: string;
    sizes: { small: string; medium: string; large: string };
    pollLabel: string;
    pollSeconds: (seconds: number) => string;
    pollMinutes: (minutes: number) => string;
    sound: string;
    notifications: string;
    pauseAlerts: string;
    pauseHint: string;
    pauseOneHour: string;
    pauseUntilMorning: (time: string) => string;
    pausedUntilStatus: (until: string) => string;
    resumeNow: string;
    testNotificationLabel: string;
    testNotificationHint: string;
    testNotificationButton: string;
    testNotificationSending: string;
    testNotificationSent: string;
    testNotificationSentWhileMuted: string;
    updatesHeading: string;
    currentVersionLabel: string;
    latestStableLabel: string;
    checkForUpdates: string;
    checkingUpdates: string;
    openRelease: string;
    updatesHint: string;
    updateUpToDate: (version: string) => string;
    updateAvailable: (version: string) => string;
    updateNoStable: string;
    updateRateLimited: string;
    updateTimeout: string;
    updateNetworkError: string;
    updateInvalidResponse: string;
    launchOnStartup: string;
    theme: string;
    skins: { black: string; white: string; dark: string };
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
    previewOnlyDesktop: string;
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
    loading: "Loading…",
    noActiveMailboxes: "No active mailboxes",
    unreadCount: (count) => `${count} unread`,
    errorsShort: (count) => `· ${count} err.`,
    errorsCount: (count) => (count === 1 ? "1 error" : `${count} errors`),
    noNewMail: "No new mail",
    checkingAriaLabel: "Checking mail",
    checkNow: "Check now",
    checkNowTooltip: "Check all active mailboxes (F5)",
    addMailbox: "Add mailbox",
    backToOverview: "Overview",
    backToOverviewTooltip: "Return to mail overview (Esc)",
    quitApp: "Quit",
    quitAppTooltip: "Exit Mail Checker completely (Ctrl+Q)",
    pausedUntil: (until) => `Paused until ${until}`,
    resumeAlertsTooltip: "Click to resume sound and system notifications now",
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
    checkAllAriaLabel: "Check all mailboxes",
    addMailboxAriaLabel: "Add mailbox",
    addMailboxTooltip: "Add another mailbox",
    newMailbox: "New mailbox",
    draft: "Draft",
    fillDetailsHint: "Fill in the details on the right",
    untitled: "Untitled",
    doubleClickOpenHint: "Click for settings, double-click to open webmail",
    notificationsMutedAria: "Notifications muted",
    badgeOff: "Off",
    statusPending: "pending",
    reconnecting: "Reconnecting…",
    statusChecking: "checking…",
    statusError: "failed",
    statusPoll: "poll",
    openMail: "Open mail",
    openMailMissingUrlTooltip: "Webmail URL is not set",
    actionsAriaLabel: (name) => `Actions for ${name}`,
    menuConfigure: "Settings",
    menuHistory: "History",
    menuCheckNow: "Check mailbox",
    menuMoveUp: "Move up",
    menuMoveDown: "Move down",
    menuDelete: "Delete…",
    dragHint: "Drag to reorder",
    delete: "Delete",
  },
  overview: {
    title: "Mail overview",
    checkingNow: "Checking…",
    lastCheckAt: (time) => `Checked ${time}`,
    lastAttemptAt: (time) => `Attempted ${time}`,
    waitingFirstCheck: "Waiting for first check",
    allPausedShort: "Monitoring paused",
    unreadHeading: "Unread mail",
    unreadSummary: (total, boxes) =>
      `${total} ${total === 1 ? "message" : "messages"} in ${boxes} ${boxes === 1 ? "mailbox" : "mailboxes"}`,
    open: "Open",
    staleUnreadTooltip:
      "Last check failed; showing the previous unread count",
    errorsHeading: "Needs attention",
    configure: "Configure",
    history: "History",
    unknownError: "Connection check failed.",
    allReadTitle: "All caught up",
    allReadDescription: "No unread mail across your active mailboxes.",
    otherMailboxesClear: "No unread mail in the other active mailboxes.",
    pausedTitle: "Monitoring is paused",
    pausedDescription:
      "All mailboxes are disabled. Click a mailbox to configure and enable it.",
    initialCheckTitle: "Checking mailboxes…",
    waitingTitle: "Waiting for first check",
    activeCount: (count) =>
      count === 1 ? "1 active mailbox" : `${count} active mailboxes`,
    idleCount: (count) => `${count} via IDLE`,
    disabledCount: (count) => `${count} disabled`,
    settingsHint:
      "Click a mailbox for settings or double-click to open webmail.",
  },
  editor: {
    newMailboxHeading: "New mailbox",
    fallbackHeading: "Mailbox settings",
    tabSettings: "Settings",
    tabHistory: "History",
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
  history: {
    sessionCaption: "Current session only · kept in memory (up to 25 events)",
    eventsCount: (count) => (count === 1 ? "1 event" : `${count} events`),
    emptyTitle: "No connection events yet",
    emptyDescription:
      "Errors, reconnects, transient IDLE interruptions, and recoveries for this mailbox will appear here.",
    checkNow: "Check mailbox",
    kinds: {
      error: "Error",
      reconnect: "Reconnect",
      recovered: "Recovered",
    },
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
    title: "Settings",
    back: "Back",
    appearance: "Appearance and language",
    checking: "Mail checks and alerts",
    startup: "Startup and closing",
    backup: "Settings backup",
    exportFile: "Export",
    importFile: "Import",
    backupHint: "Includes mailboxes, their order and app settings. Passwords stay on this device.",
    exported: "Backup saved.",
    imported: "Settings imported.",
    cleanupWarning: "Settings imported. Some old passwords could not be removed from the system store.",
    replaceTitle: "Replace all mailboxes and settings?",
    incoming: "Mailboxes in backup",
    removed: "Current mailboxes and saved passwords to remove",
    missing: "Disabled until you enter a password",
    autoStart: "Start at login",
    on: "On",
    off: "Off",
    replace: "Replace all",
    cancel: "Cancel",
    draftHint: "Save or discard the mailbox draft before importing.",
    traySize: "Tray menu size",
    sizes: { small: "Small", medium: "Medium", large: "Large" },
    pollLabel: "Check interval",
    pollSeconds: (seconds) => `${seconds} sec`,
    pollMinutes: (minutes) => `${minutes} min`,
    sound: "Sound",
    notifications: "Notifications",
    pauseAlerts: "Temporary pause",
    pauseHint:
      "Pauses sound and system notifications while keeping your settings intact. Mail checks and unread counters keep running.",
    pauseOneHour: "1 hour",
    pauseUntilMorning: (time) => `Until ${time}`,
    pausedUntilStatus: (until) => `Alerts paused until ${until}`,
    resumeNow: "Resume now",
    testNotificationLabel: "Test notification",
    testNotificationHint:
      "Send a test system notification with sound now without changing settings or unread counts.",
    testNotificationButton: "Send test",
    testNotificationSending: "Sending…",
    testNotificationSent: "Test notification sent.",
    testNotificationSentWhileMuted:
      "Test notification sent. New-mail alerts are currently muted or paused.",
    updatesHeading: "Updates",
    currentVersionLabel: "Current version",
    latestStableLabel: "Latest stable",
    checkForUpdates: "Check for updates",
    checkingUpdates: "Checking…",
    openRelease: "Open release",
    updatesHint:
      "Manually checks public GitHub Releases (mikenavi/mail-checker). Sends no mailbox data and never installs automatically.",
    updateUpToDate: (version) =>
      `You are on the latest stable version (v${version}).`,
    updateAvailable: (version) =>
      `Version v${version} is available on GitHub Releases.`,
    updateNoStable: "No stable release was found on GitHub.",
    updateRateLimited: "GitHub API rate limit reached. Try again later.",
    updateTimeout: "Update check timed out. Check your connection and try again.",
    updateNetworkError:
      "Could not reach GitHub Releases. Check your internet connection.",
    updateInvalidResponse:
      "Received an unexpected or untrusted response from GitHub Releases.",
    launchOnStartup: "Start with Windows",
    theme: "Theme",
    skins: { black: "Black", white: "White", dark: "Dark" },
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
    previewOnlyDesktop: "This action is available in the desktop app.",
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
  appName: "Mail Checker",
  header: {
    loading: "Загрузка…",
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
    backToOverview: "К обзору",
    backToOverviewTooltip: "Вернуться к обзору почты (Esc)",
    quitApp: "Выход",
    quitAppTooltip: "Полностью завершить работу приложения (Ctrl+Q)",
    pausedUntil: (until) => `Пауза до ${until}`,
    resumeAlertsTooltip: "Нажмите, чтобы сразу возобновить звук и уведомления",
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
    checkAllAriaLabel: "Проверить все ящики",
    addMailboxAriaLabel: "Добавить ящик",
    addMailboxTooltip: "Добавить ещё один ящик",
    newMailbox: "Новый ящик",
    draft: "Черновик",
    fillDetailsHint: "Заполните параметры справа",
    untitled: "Без названия",
    doubleClickOpenHint: "Щелчок открывает настройки, двойной щелчок — почту",
    notificationsMutedAria: "Уведомления отключены",
    badgeOff: "Выкл",
    statusPending: "ожидание",
    reconnecting: "Переподключение…",
    statusChecking: "проверка…",
    statusError: "сбой",
    statusPoll: "опрос",
    openMail: "Открыть почту",
    openMailMissingUrlTooltip: "Ссылка веб-почты не указана",
    actionsAriaLabel: (name) => `Действия для «${name}»`,
    menuConfigure: "Настройки",
    menuHistory: "История",
    menuCheckNow: "Проверить ящик",
    menuMoveUp: "Переместить выше",
    menuMoveDown: "Переместить ниже",
    menuDelete: "Удалить…",
    dragHint: "Перетащите для изменения порядка",
    delete: "Удалить",
  },
  overview: {
    title: "Обзор почты",
    checkingNow: "Проверка…",
    lastCheckAt: (time) => `Проверено в ${time}`,
    lastAttemptAt: (time) => `Попытка в ${time}`,
    waitingFirstCheck: "Ожидание первой проверки",
    allPausedShort: "Проверка на паузе",
    unreadHeading: "Непрочитанные письма",
    unreadSummary: (total, boxes) =>
      `${total} ${pluralizeRu(total, "письмо", "письма", "писем")} в ${boxes} ${pluralizeRu(boxes, "ящике", "ящиках", "ящиках")}`,
    open: "Открыть",
    staleUnreadTooltip:
      "Последняя проверка завершилась ошибкой; показано предыдущее значение",
    errorsHeading: "Требуют внимания",
    configure: "Настроить",
    history: "История",
    unknownError: "Не удалось проверить подключение.",
    allReadTitle: "Все письма прочитаны",
    allReadDescription: "В активных ящиках нет непрочитанных писем.",
    otherMailboxesClear: "В остальных активных ящиках новых писем нет.",
    pausedTitle: "Проверка приостановлена",
    pausedDescription:
      "Все ящики отключены. Нажмите на ящик, чтобы настроить и включить его.",
    initialCheckTitle: "Проверяем ящики…",
    waitingTitle: "Ожидание первой проверки",
    activeCount: (count) =>
      `${count} ${pluralizeRu(count, "активный ящик", "активных ящика", "активных ящиков")}`,
    idleCount: (count) => `${count} через IDLE`,
    disabledCount: (count) =>
      `${count} ${pluralizeRu(count, "отключён", "отключено", "отключено")}`,
    settingsHint:
      "Нажмите на ящик, чтобы настроить его. Двойной щелчок откроет почту.",
  },
  editor: {
    newMailboxHeading: "Новый почтовый ящик",
    fallbackHeading: "Настройка ящика",
    tabSettings: "Настройки",
    tabHistory: "История",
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
  history: {
    sessionCaption: "Только текущая сессия · хранится в памяти (до 25 событий)",
    eventsCount: (count) =>
      `${count} ${pluralizeRu(count, "событие", "события", "событий")}`,
    emptyTitle: "Событий пока нет",
    emptyDescription:
      "Здесь появятся ошибки, переподключения, кратковременные сбои IDLE и восстановления этого ящика.",
    checkNow: "Проверить ящик",
    kinds: {
      error: "Ошибка",
      reconnect: "Переподключение",
      recovered: "Восстановлено",
    },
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
      "Пароль приложения IMAP без OAuth. Хранится локально в Диспетчере учётных данных Windows.",
  },
  globalSettings: {
    title: "Настройки",
    back: "Назад",
    appearance: "Оформление и язык",
    checking: "Проверка почты и оповещения",
    startup: "Запуск и закрытие",
    backup: "Резервная копия",
    exportFile: "Экспорт",
    importFile: "Импорт",
    backupHint: "В копию входят ящики, их порядок и настройки приложения. Пароли остаются на устройстве.",
    exported: "Копия сохранена.",
    imported: "Настройки импортированы.",
    cleanupWarning: "Настройки импортированы. Не удалось удалить часть старых паролей из системного хранилища.",
    replaceTitle: "Заменить все ящики и настройки?",
    incoming: "Ящиков в копии",
    removed: "Текущих ящиков к удалению вместе с паролями",
    missing: "Будут отключены до ввода пароля",
    autoStart: "Автозапуск",
    on: "Вкл.",
    off: "Выкл.",
    replace: "Заменить всё",
    cancel: "Отмена",
    draftHint: "Перед импортом сохраните или отмените изменения ящика.",
    traySize: "Размер меню в трее",
    sizes: { small: "Маленький", medium: "Средний", large: "Большой" },
    pollLabel: "Интервал проверки",
    pollSeconds: (seconds) => `${seconds} сек`,
    pollMinutes: (minutes) => `${minutes} мин`,
    sound: "Звук",
    notifications: "Уведомления",
    pauseAlerts: "Временная пауза",
    pauseHint:
      "Приостанавливает звук и системные уведомления без изменения ваших настроек. Проверка почты и счётчики продолжают работать.",
    pauseOneHour: "1 час",
    pauseUntilMorning: (time) => `До ${time}`,
    pausedUntilStatus: (until) => `Уведомления на паузе до ${until}`,
    resumeNow: "Возобновить",
    testNotificationLabel: "Тестовое уведомление",
    testNotificationHint:
      "Отправить тестовое системное уведомление со звуком сейчас. Не меняет настройки и счётчики.",
    testNotificationButton: "Отправить тест",
    testNotificationSending: "Отправка…",
    testNotificationSent: "Тестовое уведомление отправлено.",
    testNotificationSentWhileMuted:
      "Тестовое уведомление отправлено. Для новых писем оповещения сейчас отключены или на паузе.",
    updatesHeading: "Обновления",
    currentVersionLabel: "Текущая версия",
    latestStableLabel: "Последняя стабильная",
    checkForUpdates: "Проверить обновления",
    checkingUpdates: "Проверка…",
    openRelease: "Открыть релиз",
    updatesHint:
      "Проверяет публичные GitHub Releases (mikenavi/mail-checker) только вручную. Данные ящиков не отправляются, автоустановки нет.",
    updateUpToDate: (version) =>
      `Установлена последняя стабильная версия (v${version}).`,
    updateAvailable: (version) =>
      `На GitHub Releases доступна версия v${version}.`,
    updateNoStable: "Стабильные релизы на GitHub не найдены.",
    updateRateLimited: "Превышен лимит запросов GitHub API. Попробуйте позже.",
    updateTimeout:
      "Превышено время ожидания проверки обновлений. Проверьте сеть и повторите попытку.",
    updateNetworkError:
      "Не удалось связаться с GitHub Releases. Проверьте интернет-соединение.",
    updateInvalidResponse:
      "Получен некорректный или недоверенный ответ GitHub Releases.",
    launchOnStartup: "Автозапуск с Windows",
    theme: "Тема",
    skins: { black: "Чёрная", white: "Белая", dark: "Тёмная" },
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
    previewOnlyDesktop: "Это действие доступно в настольном приложении.",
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
      "Укажите UID Яндекса или скопируйте ссылку входящих с параметром uid из браузера.",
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
    launchOnStartup: "Start at login",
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

const EN_MACOS_TRANSLATIONS: Translations = {
  ...EN_TRANSLATIONS,
  header: {
    ...EN_TRANSLATIONS.header,
    checkNowTooltip: "Check all active mailboxes (⌘R / F5)",
    quitAppTooltip: "Quit Mail Checker completely (⌘Q)",
  },
  trayFallback: {
    banner:
      "Menu bar icon is unavailable in this session. Mail checking stays active while this window is open; closing the window quits the app.",
  },
  emptyState: {
    ...EN_TRANSLATIONS.emptyState,
    description:
      "Monitor multiple Gmail, Yandex, Mail.ru, and custom IMAP accounts from the menu bar — no open browser and no OAuth required.",
    securityNote: "App passwords are stored locally in macOS Keychain.",
  },
  passwordHints: {
    ...EN_TRANSLATIONS.passwordHints,
    stored: "Password is stored in macOS Keychain.",
    gmail:
      "Enter the 16-character Google app password. Stored securely in macOS Keychain.",
    yandex:
      "Create an app password in Yandex ID and enable IMAP. Stored securely in macOS Keychain.",
    mailru:
      "Create an external app password in Mail ID. Stored securely in macOS Keychain.",
    rambler:
      "Enable IMAP access in Rambler Mail settings. Stored securely in macOS Keychain.",
    custom:
      "IMAP app password without OAuth. Stored locally in macOS Keychain.",
  },
  globalSettings: {
    ...EN_TRANSLATIONS.globalSettings,
    traySize: "Menu bar menu size",
    launchOnStartup: "Start at login",
    minimizeToTrayHint: "Closing keeps Mail Checker in the menu bar",
    trayUnavailableHint: "Menu bar icon unavailable · closing quits",
  },
  deleteDialog: {
    ...EN_TRANSLATIONS.deleteDialog,
    description: (displayName, username) =>
      `Mailbox "${displayName}"${username ? ` (${username})` : ""} will be removed from monitoring. The saved app password will also be deleted from macOS Keychain.`,
  },
  bridge: {
    ...EN_TRANSLATIONS.bridge,
    previewImapOnlyDesktop:
      "IMAP connection test is available in the desktop app.",
  },
  presets: {
    ...EN_TRANSLATIONS.presets,
    customMultiAccountHint:
      "Specify a webmail URL (https://...) if you want to open the mailbox from the menu bar.",
  },
};

const RU_MACOS_TRANSLATIONS: Translations = {
  ...RU_TRANSLATIONS,
  header: {
    ...RU_TRANSLATIONS.header,
    checkNowTooltip: "Проверить все активные ящики (⌘R / F5)",
    quitAppTooltip: "Полностью завершить работу приложения (⌘Q)",
  },
  trayFallback: {
    banner:
      "Иконка в строке меню недоступна в этой сессии. Проверка почты работает, пока открыто окно; закрытие окна завершит приложение.",
  },
  emptyState: {
    ...RU_TRANSLATIONS.emptyState,
    description:
      "Отслеживайте сразу несколько аккаунтов Gmail, Яндекса, Mail.ru и других IMAP-серверов в строке меню — без открытого браузера и без OAuth.",
    securityNote:
      "Пароли приложений сохраняются локально в Связке ключей macOS.",
  },
  passwordHints: {
    ...RU_TRANSLATIONS.passwordHints,
    stored: "Пароль хранится в Связке ключей macOS.",
    gmail:
      "Введите 16 символов из пароля приложения Google. Пароль хранится в Связке ключей macOS.",
    yandex:
      "Создайте пароль приложения в Яндекс ID и включите IMAP. Пароль хранится в Связке ключей macOS.",
    mailru:
      "Создайте пароль для внешнего приложения в Mail ID. Пароль хранится в Связке ключей macOS.",
    rambler:
      "Включите доступ по IMAP в настройках Рамблера. Пароль хранится в Связке ключей macOS.",
    custom:
      "Пароль приложения IMAP без OAuth. Хранится локально в Связке ключей macOS.",
  },
  globalSettings: {
    ...RU_TRANSLATIONS.globalSettings,
    traySize: "Размер меню в строке меню",
    launchOnStartup: "Автозапуск при входе",
    minimizeToTrayHint: "Закрытие окна оставляет приложение в строке меню",
    trayUnavailableHint: "Иконка в строке меню недоступна · закрытие завершает работу",
  },
  deleteDialog: {
    ...RU_TRANSLATIONS.deleteDialog,
    description: (displayName, username) =>
      `Ящик «${displayName}»${username ? ` (${username})` : ""} будет удалён из проверки. Сохранённый пароль приложения также будет удалён из Связки ключей macOS.`,
  },
  bridge: {
    ...RU_TRANSLATIONS.bridge,
    previewImapOnlyDesktop:
      "Проверка IMAP доступна в настольном приложении.",
  },
  presets: {
    ...RU_TRANSLATIONS.presets,
    customMultiAccountHint:
      "Укажите ссылку на веб-интерфейс почты (https://...), если нужно открывать ящик из строки меню.",
  },
};

export function getTranslations(
  language: AppLanguage,
  platform: HostPlatform = "windows"
): Translations {
  if (platform === "macos") {
    return language === "ru" ? RU_MACOS_TRANSLATIONS : EN_MACOS_TRANSLATIONS;
  }
  if (platform === "linux") {
    return language === "ru" ? RU_LINUX_TRANSLATIONS : EN_LINUX_TRANSLATIONS;
  }
  return language === "ru" ? RU_TRANSLATIONS : EN_TRANSLATIONS;
}
