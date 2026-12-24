import {
  type AppLanguage,
  DEFAULT_LANGUAGE,
  getTranslations,
} from "./i18n";
import type {
  HostPlatform,
  ImapSecurityMode,
  ProviderPresetDto,
  SystemTimeFormatDto,
} from "./types";

export const PRESET_IDS = {
  gmail: "gmail",
  yandex: "yandex",
  mailru: "mailru",
  rambler: "rambler",
  custom: "custom",
} as const;

export const POLL_INTERVAL_SECONDS = [30, 60, 120, 300, 600] as const;

export function getPollIntervalOptions(
  language: AppLanguage
): ReadonlyArray<{ seconds: number; label: string }> {
  const t = getTranslations(language);
  return POLL_INTERVAL_SECONDS.map((seconds) => ({
    seconds,
    label:
      seconds >= 60 && seconds % 60 === 0
        ? t.globalSettings.pollMinutes(seconds / 60)
        : t.globalSettings.pollSeconds(seconds),
  }));
}

export function getSecurityModeOptions(
  language: AppLanguage
): ReadonlyArray<{ value: ImapSecurityMode; label: string }> {
  const t = getTranslations(language);
  return [
    { value: "sslOnConnect", label: "TLS (993)" },
    { value: "startTls", label: "STARTTLS (143)" },
    { value: "auto", label: t.editor.securityAutoTls },
  ];
}

export function getFallbackPresets(
  language: AppLanguage = DEFAULT_LANGUAGE
): ProviderPresetDto[] {
  const t = getTranslations(language);
  return [
    {
      id: PRESET_IDS.gmail,
      name: "Gmail",
      imapHost: "imap.gmail.com",
      imapPort: 993,
      securityMode: "sslOnConnect",
      defaultWebmailUrl: "https://mail.google.com/mail/u/0/",
      accentColorHex: "#EF4444",
      appPasswordHint: t.presets.gmailAppPasswordHint,
      multiAccountUrlHint: t.presets.gmailMultiAccountHint,
    },
    {
      id: PRESET_IDS.yandex,
      name: t.presets.yandexName,
      imapHost: "imap.yandex.ru",
      imapPort: 993,
      securityMode: "sslOnConnect",
      defaultWebmailUrl: "https://mail.yandex.ru/",
      accentColorHex: "#F97316",
      appPasswordHint: t.presets.yandexAppPasswordHint,
      multiAccountUrlHint: t.presets.yandexMultiAccountHint,
    },
    {
      id: PRESET_IDS.mailru,
      name: "Mail.ru",
      imapHost: "imap.mail.ru",
      imapPort: 993,
      securityMode: "sslOnConnect",
      defaultWebmailUrl: "https://e.mail.ru/inbox/",
      accentColorHex: "#3B82F6",
      appPasswordHint: t.presets.mailruAppPasswordHint,
      multiAccountUrlHint: t.presets.mailruMultiAccountHint,
    },
    {
      id: PRESET_IDS.rambler,
      name: t.presets.ramblerName,
      imapHost: "imap.rambler.ru",
      imapPort: 993,
      securityMode: "sslOnConnect",
      defaultWebmailUrl: "https://mail.rambler.ru/folder/INBOX",
      accentColorHex: "#6366F1",
      appPasswordHint: t.presets.ramblerAppPasswordHint,
      multiAccountUrlHint: t.presets.ramblerMultiAccountHint,
    },
    {
      id: PRESET_IDS.custom,
      name: t.presets.customName,
      imapHost: "",
      imapPort: 993,
      securityMode: "sslOnConnect",
      defaultWebmailUrl: "",
      accentColorHex: "#71717A",
      appPasswordHint: t.presets.customAppPasswordHint,
      multiAccountUrlHint: t.presets.customMultiAccountHint,
    },
  ];
}

export const FALLBACK_PRESETS: ProviderPresetDto[] =
  getFallbackPresets(DEFAULT_LANGUAGE);

export function getPresetById(
  presets: readonly ProviderPresetDto[],
  presetId: string | null | undefined,
  language: AppLanguage = DEFAULT_LANGUAGE
): ProviderPresetDto {
  const list = presets.length > 0 ? presets : getFallbackPresets(language);
  if (!presetId) {
    return list[list.length - 1];
  }
  return (
    list.find((p) => p.id.toLowerCase() === presetId.toLowerCase()) ??
    list[list.length - 1]
  );
}

export function getProviderDotColor(presetId: string, enabled: boolean): string {
  if (!enabled) {
    return "#52525B";
  }

  switch (presetId.toLowerCase()) {
    case PRESET_IDS.gmail:
      return "#F87171";
    case PRESET_IDS.yandex:
      return "#FB923C";
    case PRESET_IDS.mailru:
      return "#60A5FA";
    case PRESET_IDS.rambler:
      return "#818CF8";
    default:
      return "#A1A1AA";
  }
}

function tryParseUrl(value: string): URL | null {
  if (!value) {
    return null;
  }
  try {
    return new URL(value);
  } catch {
    return null;
  }
}

export function yandexUidFromUrl(value: string): string {
  const url = tryParseUrl(value);
  const uid = url?.searchParams.get("uid") ?? "";
  return (url?.hostname === "mail.yandex.ru" || url?.hostname === "mail.360.yandex.ru") && /^\d+$/.test(uid) ? uid : "";
}

export function yandexInboxUrl(uid: string, currentUrl: string): string {
  const base = tryParseUrl(currentUrl)?.hostname === "mail.360.yandex.ru"
    ? "https://mail.360.yandex.ru/"
    : "https://mail.yandex.ru/";
  return uid ? `${base}?uid=${uid}#inbox` : base;
}

export function buildLoginWebmailUrl(presetId: string, email: string): string {
  const trimmed = email.trim();
  const id = presetId.toLowerCase();

  if (id === PRESET_IDS.gmail) {
    if (!trimmed) {
      return "https://mail.google.com/mail/u/0/";
    }
    return `https://mail.google.com/mail/?authuser=${encodeURIComponent(trimmed)}`;
  }

  if (id === PRESET_IDS.mailru) {
    if (!trimmed) {
      return "https://e.mail.ru/inbox/";
    }
    return `https://e.mail.ru/inbox/?x-email=${encodeURIComponent(trimmed)}`;
  }

  return "";
}

export function supportsLoginWebmailHelper(presetId: string): boolean {
  const id = presetId.toLowerCase();
  return id === PRESET_IDS.gmail || id === PRESET_IDS.mailru;
}

export function getShortPasswordHint(
  presetId: string,
  options: {
    isNew: boolean;
    hasStoredPassword: boolean;
    credentialsChanged: boolean;
  },
  language: AppLanguage = DEFAULT_LANGUAGE,
  platform: HostPlatform = "windows"
): string {
  const t = getTranslations(language, platform);

  if (!options.isNew && options.credentialsChanged) {
    return t.passwordHints.credentialsChanged;
  }

  if (!options.isNew && options.hasStoredPassword) {
    return t.passwordHints.stored;
  }

  switch (presetId.toLowerCase()) {
    case PRESET_IDS.gmail:
      return t.passwordHints.gmail;
    case PRESET_IDS.yandex:
      return t.passwordHints.yandex;
    case PRESET_IDS.mailru:
      return t.passwordHints.mailru;
    case PRESET_IDS.rambler:
      return t.passwordHints.rambler;
    default:
      return t.passwordHints.custom;
  }
}

const timeFormatterCache = new Map<string, Intl.DateTimeFormat>();

function getCachedFormatter(
  locale: string | undefined,
  options: Intl.DateTimeFormatOptions,
  cacheKey: string
): Intl.DateTimeFormat {
  const cached = timeFormatterCache.get(cacheKey);
  if (cached) {
    return cached;
  }

  let formatter: Intl.DateTimeFormat;
  try {
    formatter = new Intl.DateTimeFormat(locale, options);
  } catch {
    formatter = new Intl.DateTimeFormat(undefined, options);
  }

  if (timeFormatterCache.size >= 32) {
    timeFormatterCache.clear();
  }
  timeFormatterCache.set(cacheKey, formatter);
  return formatter;
}

function formatLocalTimeWithSystemFormat(
  date: Date,
  timeFormat: SystemTimeFormatDto | null | undefined,
  includeSeconds: boolean
): string {
  if (timeFormat) {
    const locale = timeFormat.locale.trim() || undefined;
    const hour: "2-digit" | "numeric" = timeFormat.padHour ? "2-digit" : "numeric";
    const hourCycle: "h23" | "h12" = timeFormat.use24Hour ? "h23" : "h12";
    const options: Intl.DateTimeFormatOptions = includeSeconds
      ? { hour, minute: "2-digit", second: "2-digit", hourCycle }
      : { hour, minute: "2-digit", hourCycle };
    const key = `t|${locale ?? ""}|${hour}|${hourCycle}|${includeSeconds ? 1 : 0}`;
    return getCachedFormatter(locale, options, key)
      .format(date)
      .replace(/[\u202F\u00A0]/g, " ");
  }

  // Standalone browser preview fallback (no native host): use OS/browser default locale.
  const options: Intl.DateTimeFormatOptions = includeSeconds
    ? { hour: "2-digit", minute: "2-digit", second: "2-digit" }
    : { hour: "2-digit", minute: "2-digit" };
  return getCachedFormatter(undefined, options, `t|default|${includeSeconds ? 1 : 0}`)
    .format(date)
    .replace(/[\u202F\u00A0]/g, " ");
}

export function formatShortLocalTime(
  isoUtc: string | null,
  timeFormat?: SystemTimeFormatDto | null
): string {
  if (!isoUtc) {
    return "";
  }
  const date = new Date(isoUtc);
  if (Number.isNaN(date.getTime())) {
    return "";
  }
  return formatLocalTimeWithSystemFormat(date, timeFormat, false);
}

export function formatEventLocalTime(
  isoUtc: string,
  timeFormat?: SystemTimeFormatDto | null
): string {
  const date = new Date(isoUtc);
  if (Number.isNaN(date.getTime())) {
    return "";
  }
  return formatLocalTimeWithSystemFormat(date, timeFormat, true);
}

export function formatMorningLocalTime(
  timeFormat?: SystemTimeFormatDto | null
): string {
  return formatLocalTimeWithSystemFormat(new Date(2000, 0, 1, 8, 0, 0), timeFormat, false);
}

export function isNotificationPauseActive(
  isoUtc: string | null | undefined,
  nowMs: number = Date.now()
): boolean {
  if (!isoUtc) {
    return false;
  }
  const targetMs = Date.parse(isoUtc);
  return !Number.isNaN(targetMs) && targetMs > nowMs;
}

export function formatPauseUntil(
  isoUtc: string | null | undefined,
  language: AppLanguage = DEFAULT_LANGUAGE,
  timeFormat?: SystemTimeFormatDto | null,
  nowMs: number = Date.now()
): string {
  if (!isoUtc) {
    return "";
  }
  const target = new Date(isoUtc);
  if (Number.isNaN(target.getTime()) || target.getTime() <= nowMs) {
    return "";
  }

  const now = new Date(nowMs);
  const timePart = formatLocalTimeWithSystemFormat(target, timeFormat, false);

  const sameDay =
    target.getFullYear() === now.getFullYear() &&
    target.getMonth() === now.getMonth() &&
    target.getDate() === now.getDate();
  if (sameDay) {
    return timePart;
  }

  const tomorrow = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1);
  const isTomorrow =
    target.getFullYear() === tomorrow.getFullYear() &&
    target.getMonth() === tomorrow.getMonth() &&
    target.getDate() === tomorrow.getDate();
  if (isTomorrow) {
    return language === "ru" ? `завтра ${timePart}` : `tomorrow ${timePart}`;
  }

  const locale = timeFormat?.locale.trim() || undefined;
  const datePart = getCachedFormatter(
    locale,
    { day: "2-digit", month: "2-digit" },
    `md|${locale ?? "default"}`
  ).format(target);
  return `${datePart} ${timePart}`;
}
