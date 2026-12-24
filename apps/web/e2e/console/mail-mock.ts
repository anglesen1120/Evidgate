// The email sign-in link and outgoing mail groups behind the operator API fake, and the test send.
// Values are synthetic; a sent key is only counted as "changed", never kept.
import historyWire from '../../../../fixtures/operator-console/settings-history.json';
import settingsWire from '../../../../fixtures/operator-console/settings.json';

export type MailGroup = 'magic' | 'mail';
export type MailEndpoint =
  `${MailGroup}${'Settings' | 'History' | 'Publish'}` | 'mailTest' | 'mailResult';

export const SENDER = 'no-reply@example.test';
export const TEST_ID = '40000000-0000-7000-8000-000000000001';
const OPERATOR = '00000000-0000-4000-8000-00000000a001';
const OTHER_OPERATOR = '00000000-0000-4000-8000-00000000a002';

type Fields = Readonly<Record<string, unknown>>;

function groupEndpoints(group: MailGroup, name: string): [string, MailEndpoint][] {
  const path = `/internal/operator/settings/${name}`;
  return [
    [`GET ${path}`, `${group}Settings`],
    [`GET ${path}/history`, `${group}History`],
    [`PUT ${path}`, `${group}Publish`],
  ];
}

export const MAIL_ENDPOINTS: Readonly<Record<string, MailEndpoint>> = Object.fromEntries([
  ...groupEndpoints('magic', 'signin.magic_link'),
  ...groupEndpoints('mail', 'mail.provider'),
  ['POST /internal/operator/mail/diagnostics', 'mailTest'],
  [`GET /internal/operator/mail/diagnostics/${TEST_ID}`, 'mailResult'],
]);

export const isMail = (endpoint: string): endpoint is MailEndpoint =>
  /^(magic|mail)[A-Z]/.test(endpoint);

export interface MailReply {
  readonly status: number;
  readonly body: object;
  readonly etag?: string;
}

interface Revision {
  readonly seq: number;
  readonly fields: Fields;
  readonly actor: string | null;
  readonly at: string;
  readonly secretChanged: boolean;
}

export interface TestResult {
  readonly state: 'queued' | 'provider_accepted' | 'failed' | 'suppressed';
  readonly failure_code?: string;
}

const first = (fields: Fields): Revision => ({
  seq: 1,
  fields,
  actor: null,
  at: '2030-01-02T08:00:00Z',
  secretChanged: false,
});

const revisionId = (group: MailGroup, seq: number): string =>
  `${group === 'magic' ? '30000000' : '31000000'}-0000-7000-8000-${String(seq).padStart(12, '0')}`;

export class MailMock {
  private revisions: Record<MailGroup, Revision[]> = {
    magic: [first({ default_enabled: true })],
    mail: [
      first({ provider: 'resend', sender: '' }),
      {
        seq: 2,
        fields: { provider: 'resend', sender: SENDER },
        actor: OTHER_OPERATOR,
        at: '2030-01-08T11:20:00Z',
        secretChanged: true,
      },
    ],
  };
  /** `none`, or when the mail key was last rotated. */
  private key = '2030-01-08T11:20:00Z';
  /** What the next read of the test's result answers. */
  result: TestResult = { state: 'queued' };

  /** Mail nobody has configured. */
  clear(): void {
    this.revisions.mail = [first({ provider: 'resend', sender: '' })];
    this.key = 'none';
  }

  /** Someone else publishes, so the revision the page holds goes stale. */
  supersede(group: MailGroup, fields: Fields): void {
    this.add(group, fields, OTHER_OPERATOR, false);
  }

  etag(group: MailGroup): string {
    return `"${revisionId(group, this.head(group).seq)}"`;
  }

  /** `null`: the request names a revision that is no longer current. */
  answer(
    endpoint: MailEndpoint,
    sent: { readonly ifMatch: string | undefined; body(): unknown },
    at: string,
  ): MailReply | null {
    if (endpoint === 'mailResult') return { status: 200, body: this.test() };
    if (endpoint === 'mailTest') {
      if (sent.ifMatch !== this.etag('mail')) return null;
      const queued = { ...this.test(), state: 'queued', failure_code: undefined };
      return { status: 202, body: queued };
    }
    const group: MailGroup = endpoint.startsWith('magic') ? 'magic' : 'mail';
    if (endpoint.endsWith('History')) return { status: 200, body: this.history(group) };
    if (endpoint.endsWith('Publish')) {
      if (sent.ifMatch !== this.etag(group)) return null;
      this.publish(group, sent.body(), at);
    }
    return { status: 200, body: this.view(group), etag: this.etag(group) };
  }
  private view(group: MailGroup): object {
    const head = this.head(group);
    const base = {
      ...settingsWire,
      group: group === 'magic' ? 'signin.magic_link' : 'mail.provider',
      revision: this.wire(group, head),
      fields: head.fields,
    };
    if (group === 'magic') return { ...base, applied: {}, secrets: {} };
    const source = this.key === 'none' ? 'deployment' : 'revision';
    return {
      ...base,
      applied: Object.fromEntries(
        Object.entries(head.fields).map(([name, value]) => [name, { value, source }]),
      ),
      secrets: {
        api_key: {
          configured: this.key !== 'none',
          rotated_at: this.key === 'none' ? null : this.key,
        },
      },
    };
  }

  private history(group: MailGroup): object {
    const revisions = this.revisions[group];
    const items = [...revisions].reverse().map((revision) => {
      const before = revisions.find((other) => other.seq === revision.seq - 1);
      return {
        ...historyWire.items[0],
        ...this.wire(group, revision),
        predecessor_id: before ? revisionId(group, before.seq) : null,
        before: before ? before.fields : null,
        after: revision.fields,
        previous_hash: before ? `example-hash-000${before.seq}` : null,
        new_hash: `example-hash-000${revision.seq}`,
        changed_secrets: revision.secretChanged ? ['api_key'] : [],
      };
    });
    return { ...historyWire, items, next_cursor: null };
  }

  private publish(group: MailGroup, body: unknown, at: string): void {
    const sent = body as { fields: Fields; secrets?: object };
    this.add(group, sent.fields, OPERATOR, sent.secrets !== undefined);
    if (sent.secrets !== undefined) this.key = at;
  }

  private test(): object {
    return { id: TEST_ID, revision_id: revisionId('mail', this.head('mail').seq), ...this.result };
  }

  private add(group: MailGroup, fields: Fields, actor: string, secretChanged: boolean): void {
    const seq = this.head(group).seq + 1;
    this.revisions[group].push({ seq, fields, actor, at: '2030-01-12T13:55:00Z', secretChanged });
  }

  private head(group: MailGroup): Revision {
    const revisions = this.revisions[group];
    return revisions[revisions.length - 1] ?? first({});
  }

  private wire(group: MailGroup, { seq, actor, at }: Revision): object {
    return {
      id: revisionId(group, seq),
      seq,
      actor_type: actor === null ? 'system' : 'operator',
      actor_id: actor,
      request_id: `req-example-${String(seq).padStart(4, '0')}`,
      created_at: at,
    };
  }
}
