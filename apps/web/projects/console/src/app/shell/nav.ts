/** Only screens that work today: a later one is added here when its server side exists. */
export const NAV_ENTRIES = [
  { path: '/settings', label: $localize`:@@console.nav.settings:Settings and history` },
  { path: '/ai', label: $localize`:@@console.ai.title:AI settings` },
  {
    path: '/customer-sign-in',
    label: $localize`:@@console.sign-in-settings.heading:Customer sign-in and mail`,
  },
] as const;
