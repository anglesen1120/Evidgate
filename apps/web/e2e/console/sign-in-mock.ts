// The two customer sign-in groups behind the operator API fake. Values are synthetic; a sent secret
// is only counted as "changed", never kept.
import historyWire from '../../../../fixtures/operator-console/settings-history.json';
import settingsWire from '../../../../fixtures/operator-console/settings.json';

export type Provider = 'google' | 'entra';

export const GOOGLE_CLIENT_ID = '830912450071-exampleexampleexample.apps.googleusercontent.com';
export const ENTRA_CLIENT_ID = '11111111-2222-4333-8444-555555555555';

interface SignInRevision {
  readonly seq: number;
  readonly clientId: string;
  readonly actor: string | null;
  readonly at: string;
  readonly secretChanged: boolean;
}

export interface ProviderState {
  revisions: SignInRevision[];
  source: 'deployment' | 'revision';
  /** `none`, `deployment`, or when it was last rotated. */
  secret: string;
}

const revisionId = (provider: Provider, seq: number): string =>
  `${provider === 'google' ? '10000000' : '20000000'}-0000-7000-8000-${String(seq).padStart(12, '0')}`;

export const firstSignIn = (clientId: string): SignInRevision => ({
  seq: 1,
  clientId,
  actor: null,
  at: '2030-01-02T08:00:00Z',
  secretChanged: false,
});

export class SignInMock {
  readonly providers: Record<Provider, ProviderState> = {
    google: {
      revisions: [
        firstSignIn('old-client.apps.googleusercontent.com'),
        {
          seq: 2,
          clientId: GOOGLE_CLIENT_ID,
          actor: '00000000-0000-4000-8000-00000000a002',
          at: '2030-01-08T11:20:00Z',
          secretChanged: true,
        },
      ],
      source: 'revision',
      secret: '2030-01-08T11:20:00Z',
    },
    entra: {
      revisions: [firstSignIn(ENTRA_CLIENT_ID)],
      source: 'deployment',
      secret: 'deployment',
    },
  };

  /** A provider nobody has configured. */
  clear(provider: Provider): void {
    this.providers[provider] = { revisions: [firstSignIn('')], source: 'revision', secret: 'none' };
  }

  /** Someone else publishes, so the revision the page holds goes stale. */
  supersede(provider: Provider, clientId: string): void {
    this.add(provider, clientId, '00000000-0000-4000-8000-00000000a002', false);
  }

  etag(provider: Provider): string {
    return `"${revisionId(provider, this.head(provider).seq)}"`;
  }

  view(provider: Provider): object {
    const { source, secret } = this.providers[provider];
    const head = this.head(provider);
    return {
      ...settingsWire,
      group: `signin.${provider}`,
      revision: this.wire(provider, head),
      fields: { client_id: head.clientId },
      applied: { client_id: { value: head.clientId, source } },
      secrets: {
        client_secret: {
          configured: secret !== 'none',
          rotated_at: secret === 'none' || secret === 'deployment' ? null : secret,
        },
      },
    };
  }

  history(provider: Provider): object {
    const { revisions } = this.providers[provider];
    const items = [...revisions].reverse().map((revision) => {
      const before = revisions.find((other) => other.seq === revision.seq - 1);
      return {
        ...historyWire.items[0],
        ...this.wire(provider, revision),
        predecessor_id: before ? revisionId(provider, before.seq) : null,
        before: before ? { client_id: before.clientId } : null,
        after: { client_id: revision.clientId },
        previous_hash: before ? `example-hash-000${before.seq}` : null,
        new_hash: `example-hash-000${revision.seq}`,
        changed_secrets: revision.secretChanged ? ['client_secret'] : [],
      };
    });
    return { ...historyWire, items, next_cursor: null };
  }

  publish(provider: Provider, body: unknown, at: string): void {
    const sent = body as { fields: { client_id: string }; secrets?: object };
    this.add(
      provider,
      sent.fields.client_id,
      '00000000-0000-4000-8000-00000000a001',
      sent.secrets !== undefined,
    );
    this.providers[provider].source = 'revision';
    if (sent.secrets !== undefined) this.providers[provider].secret = at;
  }

  private add(provider: Provider, clientId: string, actor: string, secretChanged: boolean): void {
    const seq = this.head(provider).seq + 1;
    this.providers[provider].revisions.push({
      seq,
      clientId,
      actor,
      at: '2030-01-12T13:55:00Z',
      secretChanged,
    });
  }

  private head(provider: Provider): SignInRevision {
    const { revisions } = this.providers[provider];
    return revisions[revisions.length - 1] ?? firstSignIn('');
  }

  private wire(provider: Provider, { seq, actor, at }: SignInRevision): object {
    return {
      id: revisionId(provider, seq),
      seq,
      actor_type: actor === null ? 'system' : 'operator',
      actor_id: actor,
      request_id: `req-example-${String(seq).padStart(4, '0')}`,
      created_at: at,
    };
  }
}
