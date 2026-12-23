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
}

export interface AggregatedMailStateDto {
  totalUnread: number;
  errorCount: number;
  activeMailboxCount: number;
  isAnyChecking: boolean;
  mailboxes: MailboxSnapshotDto[];
}

export type AppSkin = "black" | "white" | "dark";

export interface GlobalSettingsDto {
  skin: AppSkin;
  language: AppLanguage;
  pollIntervalSeconds: number;
  soundEnabled: boolean;
  systemNotificationsEnabled: boolean;
  launchOnStartup: boolean;
}

export type HostPlatform = "windows" | "linux";

export interface HostCapabilitiesDto {
  platform: HostPlatform;
  trayAvailable: boolean;
  canExitFromWindow: boolean;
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
  language?: AppLanguage;
  pollIntervalSeconds?: number;
  soundEnabled?: boolean;
  systemNotificationsEnabled?: boolean;
  launchOnStartup?: boolean;
}

export interface UpdateGlobalSettingsResultDto {
  settings: GlobalSettingsDto;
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
