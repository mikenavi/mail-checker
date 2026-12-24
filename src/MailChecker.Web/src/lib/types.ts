import type { AppLanguage } from "./i18n";

export type ImapSecurityMode = "sslOnConnect" | "startTls" | "auto";

export type MailboxConnectionState =
  | "pending"
  | "disabled"
  | "checking"
  | "reconnecting"
  | "idleListening"
  | "pollingReady"
  | "authError"
  | "error";

export interface ProviderPresetDto {
  id: string;
  name: string;
  imapHost: string;
  imapPort: number;
  securityMode: ImapSecurityMode;
  defaultWebmailUrl: string;
  accentColorHex: string;
  appPasswordHint: string;
  multiAccountUrlHint: string;
}

export interface MailboxConfigDto {
  id: string;
  displayName: string;
  presetId: string;
  imapHost: string;
  imapPort: number;
  securityMode: ImapSecurityMode;
  username: string;
  folderName: string;
  webmailUrl: string;
  notificationsEnabled: boolean;
  useIdle: boolean;
  enabled: boolean;
}

export interface MailboxEntryDto {
  config: MailboxConfigDto;
  hasStoredPassword: boolean;
}

export type MailboxEventKind = "error" | "reconnect" | "recovered";

export interface MailboxEventSnapshotDto {
  id: number;
  timestampUtc: string;
  kind: MailboxEventKind;
  reason: string;
  outcome: string;
}

export interface MailboxSnapshotDto {
  mailboxId: string;
  displayName: string;
  username: string;
  presetId: string;
  webmailUrl: string;
  enabled: boolean;
  notificationsEnabled: boolean;
  state: MailboxConnectionState;
  unreadCount: number | null;
  lastCheckedUtc: string | null;
  lastError: string | null;
  usingIdle: boolean;
  hasError: boolean;
  recentEvents?: MailboxEventSnapshotDto[];
}

export interface AggregatedMailStateDto {
  totalUnread: number;
  errorCount: number;
  activeMailboxCount: number;
  isAnyChecking: boolean;
  mailboxes: MailboxSnapshotDto[];
  notificationsPausedUntilUtc?: string | null;
}

export type AppSkin = "black" | "white" | "dark";

export type NotificationPausePreset = "resume" | "oneHour" | "untilMorning";

export interface GlobalSettingsDto {
  skin: AppSkin;
  trayMenuSize: "small" | "medium" | "large";
  language: AppLanguage;
  pollIntervalSeconds: number;
  soundEnabled: boolean;
  systemNotificationsEnabled: boolean;
  launchOnStartup: boolean;
  notificationsPausedUntilUtc?: string | null;
}

export type HostPlatform = "windows" | "linux" | "macos";

export interface SystemTimeFormatDto {
  locale: string;
  use24Hour: boolean;
  padHour: boolean;
}

export interface HostCapabilitiesDto {
  platform: HostPlatform;
  trayAvailable: boolean;
  canExitFromWindow: boolean;
  timeFormat?: SystemTimeFormatDto | null;
}

export interface PendingAddMailboxAction {
  type: "addMailbox";
  presetId: string;
}

export interface BootstrapPayload {
  settings: GlobalSettingsDto;
  presets: ProviderPresetDto[];
  mailboxes: MailboxEntryDto[];
  state: AggregatedMailStateDto;
  pendingAction?: PendingAddMailboxAction | null;
  host?: HostCapabilitiesDto | null;
  appVersion?: string;
}

export interface SettingsChangedPayload {
  settings: GlobalSettingsDto;
  mailboxes: MailboxEntryDto[];
  presets?: ProviderPresetDto[];
}

export interface HostCommandPayload {
  action: "addMailbox";
  presetId: string;
}

export interface SaveMailboxRequestPayload {
  isNew: boolean;
  config: MailboxConfigDto;
  password: string | null;
}

export interface SaveMailboxResultDto {
  mailboxId: string;
  message: string;
}

export interface TestConnectionRequestPayload {
  isNew: boolean;
  config: MailboxConfigDto;
  password: string | null;
}

export interface TestConnectionResultDto {
  success: boolean;
  unreadCount: number | null;
  supportsIdle: boolean;
  message: string;
}

export interface DeleteMailboxResultDto {
  deletedId: string;
}

export interface UpdateGlobalSettingsPayload {
  skin?: AppSkin;
  trayMenuSize?: GlobalSettingsDto["trayMenuSize"];
  language?: AppLanguage;
  pollIntervalSeconds?: number;
  soundEnabled?: boolean;
  systemNotificationsEnabled?: boolean;
  launchOnStartup?: boolean;
}

export interface UpdateGlobalSettingsResultDto {
  settings: GlobalSettingsDto;
}

export type UpdateCheckStatus =
  | "upToDate"
  | "updateAvailable"
  | "noStableRelease"
  | "rateLimited"
  | "timeout"
  | "networkError"
  | "invalidResponse";

export interface UpdateCheckResultDto {
  status: UpdateCheckStatus;
  currentVersion: string;
  latestVersion: string | null;
  releaseUrl: string | null;
  publishedAtUtc: string | null;
  checkedAtUtc: string;
  message: string;
}

export interface TestNotificationResultDto {
  success: boolean;
  errorMessage?: string | null;
}

export interface UiLifecycleStatePayload {
  hasUnsavedDraft: boolean;
  hasPasswordInput: boolean;
  hasOpenDialog: boolean;
  hasActiveOperation: boolean;
}

export interface HostResponseMessage<T = unknown> {
  type: "response";
  requestId: string;
  ok: boolean;
  error?: string;
  errors?: string[];
  data?: T;
}

export type HostMessage =
  | { type: "bootstrap"; payload: BootstrapPayload }
  | { type: "stateChanged"; payload: AggregatedMailStateDto }
  | { type: "settingsChanged"; payload: SettingsChangedPayload }
  | { type: "command"; payload: HostCommandPayload }
  | { type: "hostStateChanged"; payload: HostCapabilitiesDto }
  | HostResponseMessage;
