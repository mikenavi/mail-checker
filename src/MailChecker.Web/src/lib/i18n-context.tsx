import { createContext, useContext, useMemo, type ReactNode } from "react";
import {
  type AppLanguage,
  DEFAULT_LANGUAGE,
  getTranslations,
  normalizeLanguage,
  type Translations,
} from "./i18n";
import type { HostPlatform } from "./types";

interface I18nContextValue {
  language: AppLanguage;
  platform: HostPlatform;
  t: Translations;
}

const I18nContext = createContext<I18nContextValue>({
  language: DEFAULT_LANGUAGE,
  platform: "windows",
  t: getTranslations(DEFAULT_LANGUAGE, "windows"),
});

export function I18nProvider({
  language,
  platform = "windows",
  children,
}: {
  language: string | null | undefined;
  platform?: HostPlatform;
  children: ReactNode;
}) {
  const normalized = normalizeLanguage(language);
  const value = useMemo<I18nContextValue>(
    () => ({
      language: normalized,
      platform,
      t: getTranslations(normalized, platform),
    }),
    [normalized, platform]
  );

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nContextValue {
  return useContext(I18nContext);
}
