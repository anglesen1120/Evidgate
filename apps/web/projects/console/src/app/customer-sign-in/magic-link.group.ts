// Whether an organization created from now on starts with the email sign-in link. Its own settings
// group with one switch and no secret.

import type { SettingsGroup } from '../settings/settings-group';

const ENABLED = 'default_enabled';

export const MAGIC_LINK_GROUP: SettingsGroup = {
  id: 'signin.magic_link',
  anchor: 'magic-link',
  title: $localize`:@@console.magic-link.title:Email sign-in link`,
  context: $localize`:@@console.magic-link.context:Email sign-in link default`,
  formTitle: $localize`:@@console.magic-link.form-title:Default for new organizations`,
  publishLabel: $localize`:@@console.magic-link.publish:Publish default`,
  description: '',
  changeColumn: $localize`:@@console.magic-link.change-column:Change (link for new organizations)`,
  fields: [
    {
      kind: 'boolean',
      name: ENABLED,
      label: $localize`:@@console.magic-link.label:New organizations start with the email sign-in link turned on`,
      rowLabel: $localize`:@@console.magic-link.form-title:Default for new organizations`,
      hint: $localize`:@@console.magic-link.hint:Applies only to organizations created after publishing. Existing organizations do not change.`,
      invalid: $localize`:@@console.magic-link.invalid:The server did not accept this value. Nothing was saved.`,
      on: $localize`:@@console.magic-link.on:On`,
      off: $localize`:@@console.magic-link.off:Off`,
    },
  ],
  published: (_revision, values) => ({
    heading: $localize`:@@console.magic-link.published:Default published`,
    body:
      values[ENABLED] === true
        ? $localize`:@@console.magic-link.published-on:Organizations created from now on start with the email sign-in link turned on. Existing organizations did not change.`
        : $localize`:@@console.magic-link.published-off:Organizations created from now on start with the email sign-in link turned off. Existing organizations did not change.`,
  }),
};
