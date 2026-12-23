// The two identity providers customers can sign in with. Each is its own settings group, so a change
// to one never touches the other, or how operators sign in.

import type { SettingsGroup } from '../settings/settings-group';

const CLIENT_ID = 'client_id';

function providerGroup(
  id: string,
  anchor: string,
  name: string,
  publishLabel: string,
  heading: string,
  consentTitle: string,
): SettingsGroup {
  return {
    id,
    anchor,
    title: name,
    formTitle: name,
    context: name,
    publishLabel,
    description: $localize`:@@console.sign-in-settings.description:Affects customers only; operator sign-in does not change.`,
    changeColumn: $localize`:@@console.sign-in-settings.change-column:Change (Client ID)`,
    namesSource: true,
    firstSaveNote: $localize`:@@console.sign-in-settings.first-save:The first save needs both the client ID and the secret.`,
    fields: [
      {
        kind: 'text',
        name: CLIENT_ID,
        label: $localize`:@@console.sign-in-settings.client-id:Client ID`,
        rowLabel: $localize`:@@console.sign-in-settings.client-id-row:Client ID (${name}:provider:)`,
        invalid: $localize`:@@console.sign-in-settings.client-id-invalid:Enter the client ID without spaces. Nothing was saved.`,
      },
    ],
    secrets: [
      {
        name: 'client_secret',
        label: $localize`:@@console.sign-in-settings.client-secret:Client secret`,
        required: $localize`:@@console.sign-in-settings.client-secret-required:Enter the client secret. The first save needs it. Nothing was saved.`,
        consent: {
          title: consentTitle,
          body: $localize`:@@console.sign-in-settings.consent:Customers who sign in with ${name}:provider: are checked with this client secret from their next sign-in. The one in use now is no longer used.`,
        },
      },
    ],
    published: () => ({
      heading,
      body: $localize`:@@console.sign-in-settings.published:The change is saved. Any secret you typed has been cleared.`,
    }),
  };
}

export const SIGN_IN_GROUPS: readonly SettingsGroup[] = [
  providerGroup(
    'signin.google',
    'google',
    'Google Workspace',
    $localize`:@@console.sign-in-settings.publish-google:Publish Google settings`,
    $localize`:@@console.sign-in-settings.published-google:Google Workspace settings published`,
    $localize`:@@console.sign-in-settings.consent-google:Use a new Google client secret?`,
  ),
  providerGroup(
    'signin.entra',
    'entra',
    'Microsoft Entra ID',
    $localize`:@@console.sign-in-settings.publish-entra:Publish Entra ID settings`,
    $localize`:@@console.sign-in-settings.published-entra:Microsoft Entra ID settings published`,
    $localize`:@@console.sign-in-settings.consent-entra:Use a new Entra ID client secret?`,
  ),
];
