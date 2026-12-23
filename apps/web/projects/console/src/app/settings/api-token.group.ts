import { fieldText, type SettingsGroup } from './settings-group';

const FIELD = 'max_lifetime_days';

export const API_TOKEN_GROUP: SettingsGroup = {
  id: 'identity.api_token',
  title: $localize`:@@console.settings.api-token.title:Settings: API token lifetime`,
  description: $localize`:@@console.settings.api-token.description:Settings group identity.api_token. It is the only group the server has today; other groups appear when their tasks are built.`,
  changeColumn: $localize`:@@console.settings.api-token.change-column:Change (days)`,
  fields: [
    {
      name: FIELD,
      label: $localize`:@@console.settings.api-token.days:Maximum API token lifetime (days)`,
      hint: $localize`:@@console.settings.api-token.days-hint:From 1 to 3650. Publishing creates a new revision; old ones are never edited.`,
      invalid: $localize`:@@console.settings.api-token.days-invalid:Enter a whole number from 1 to 3650. Nothing was saved.`,
      min: 1,
      max: 3650,
    },
  ],
  published: (revision, values) =>
    $localize`:@@console.settings.api-token.published:The new maximum lifetime is ${fieldText(values[FIELD])}:days: days. Revision ${revision - 1}:previous: stays in history.`,
};
