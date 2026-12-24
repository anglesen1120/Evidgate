// The provider and sender of every message the platform sends. The stored sender and key apply only
// once a key has been published here; until then the deployment's configuration is in use.

import type { SettingsGroup } from '../settings/settings-group';

function senderRefusal(reason: string): string | null {
  switch (reason) {
    case 'required':
      return $localize`:@@console.mail.sender-required:Enter the sender address. Nothing was saved.`;
    case 'domain_not_allowed':
      return $localize`:@@console.mail.sender-domain:This deployment does not allow sending from that domain. Nothing was saved.`;
    case 'unverified_sender':
      return $localize`:@@console.mail.sender-unverified:Resend has not verified this sender's domain. Verify it with Resend, then publish again. Nothing was saved.`;
    case 'too_long':
      return $localize`:@@console.mail.sender-long:The sender is too long: at most 400 characters. Nothing was saved.`;
    case 'secret_shaped':
      return $localize`:@@console.mail.sender-secret:This looks like a key. Type a key only in the key field. Nothing was saved.`;
    default:
      return null;
  }
}

function keyRefusal(reason: string): string | null {
  switch (reason) {
    case 'required':
      return $localize`:@@console.mail.key-required-server:Type the API key. The first publish needs it. Nothing was saved.`;
    case 'invalid_credential':
      return $localize`:@@console.mail.key-invalid:Resend rejected the key. Nothing was saved; what was in use still is.`;
    case 'send_only_key':
      return $localize`:@@console.mail.key-send-only:This key can only send. Use a Full access key, which also lets the sender domain be checked. Nothing was saved.`;
    case 'validation_timeout':
      return $localize`:@@console.mail.key-timeout:Resend did not answer in time. Nothing was saved. Publish again to retry.`;
    case 'not_verified':
      return $localize`:@@console.mail.key-unchecked:The key and sender could not be checked. Nothing was saved. Publish again to retry.`;
    case 'out_of_range':
      return $localize`:@@console.mail.key-long:The key is too long: at most 512 characters. Nothing was saved.`;
    default:
      return null;
  }
}

export const MAIL_GROUP: SettingsGroup = {
  id: 'mail.provider',
  anchor: 'mail',
  title: $localize`:@@console.mail.title:Outgoing mail`,
  context: $localize`:@@console.mail.title:Outgoing mail`,
  formTitle: $localize`:@@console.mail.form-title:Provider and sender`,
  publishLabel: $localize`:@@console.mail.publish:Publish mail settings`,
  description: '',
  changeColumn: $localize`:@@console.mail.change-column:Change (sender)`,
  namesSource: true,
  footnote: $localize`:@@console.mail.footnote:Publishing does not turn outgoing mail on; the deployment does that. Resend needs a Full access key. Until a key is published here, the deployment's sender and key stay in use.`,
  fields: [
    {
      kind: 'fixed',
      name: 'provider',
      label: $localize`:@@console.mail.provider:Provider`,
      shown: $localize`:@@console.mail.provider-fixed:Resend (fixed)`,
      invalid: $localize`:@@console.mail.provider-invalid:The server accepts only Resend as the provider. Nothing was saved.`,
    },
    {
      kind: 'line',
      name: 'sender',
      label: $localize`:@@console.mail.sender:Verified sender address`,
      hint: $localize`:@@console.mail.sender-hint:An address, or a name followed by the address in angle brackets.`,
      invalid: $localize`:@@console.mail.sender-invalid:Enter one sender: an address, or a name followed by the address in angle brackets. Nothing was saved.`,
      refusal: senderRefusal,
    },
  ],
  secrets: [
    {
      name: 'api_key',
      label: $localize`:@@console.mail.key:Mail API key`,
      required: $localize`:@@console.mail.key-required:Enter the API key. The first publish needs it, even if the deployment supplies one. Nothing was saved.`,
      consent: {
        title: $localize`:@@console.mail.consent-title:Use a new mail API key?`,
        body: $localize`:@@console.mail.consent-body:From the next message, the platform sends all outgoing mail with this key and the sender in the form. The key in use now is no longer used.`,
      },
      refusal: keyRefusal,
    },
  ],
  published: () => ({
    heading: $localize`:@@console.mail.published:Mail settings published`,
    body: $localize`:@@console.mail.published-body:The change is saved. Any secret you typed has been cleared. Publishing does not turn outgoing mail on.`,
  }),
};
