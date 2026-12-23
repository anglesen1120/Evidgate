import { fieldText, type SettingsGroup } from './settings-group';

const FIELD = 'max_lifetime_days';

export const API_TOKEN_GROUP: SettingsGroup = {
  id: 'identity.api_token',
  anchor: 'api-token',
  title: $localize`:@@console.settings.api-token.title:Settings: API token lifetime`,
  description: $localize`:@@console.settings.api-token.description:Settings group identity.api_token.`,
  changeColumn: $localize`:@@console.settings.api-token.change-column:Change (days)`,
  formTitle: $localize`:@@console.settings.current:Current value`,
  publishLabel: $localize`:@@console.settings.publish:Publish new revision`,
  footnote: $localize`:@@console.settings.no-secret:This group has no secret slot.`,
  fields: [
    {
      kind: 'number',
      name: FIELD,
      label: $localize`:@@console.settings.api-token.days:Maximum API token lifetime (days)`,
      hint: $localize`:@@console.settings.api-token.days-hint:From 1 to 3650. Publishing creates a new revision; old ones are never edited.`,
      invalid: $localize`:@@console.settings.api-token.days-invalid:Enter a whole number from 1 to 3650. Nothing was saved.`,
      min: 1,
      max: 3650,
    },
  ],
  published: (revision, values) => ({
    heading: $localize`:@@console.notice.published-title:Revision ${revision}:revision: published`,
    body: $localize`:@@console.settings.api-token.published:The new maximum lifetime is ${fieldText(values[FIELD])}:days: days. Revision ${revision - 1}:previous: stays in history.`,
  }),
};
