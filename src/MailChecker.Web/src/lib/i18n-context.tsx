import { createContext, useContext, useMemo, type ReactNode } from "react";
import {
  type AppLanguage,
  DEFAULT_LANGUAGE,
  getTranslations,
  normalizeLanguage,
  type Translations,
} from "./i18n";

interface I18nContextValue {
  language: AppLanguage;
  t: Translations;
}

const I18nContext = createContext<I18nContextValue>({
  language: DEFAULT_LANGUAGE,
  t: getTranslations(DEFAULT_LANGUAGE),
});

export function I18nProvider({
  language,
  children,
}: {
  language: string | null | undefined;
  children: ReactNode;
}) {
  const normalized = normalizeLanguage(language);
  const value = useMemo<I18nContextValue>(
    () => ({
      language: normalized,
      t: getTranslations(normalized),
    }),
    [normalized]
  );

  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
}

export function useI18n(): I18nContextValue {
  return useContext(I18nContext);
}
