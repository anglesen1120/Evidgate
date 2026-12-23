// The AI settings screen's reads, its two settings groups and the platform switch behind the
// operator API fake. Models, host and key are synthetic; a sent key is only counted as "changed".
import historyWire from '../../../../fixtures/operator-console/settings-history.json';
import settingsWire from '../../../../fixtures/operator-console/settings.json';

export const SMALL_MODEL = 'example-model-small';
export const LARGE_MODEL = 'example-model-large';
export const NEXT_MODEL = 'example-model-next';
export const STOP_REASON = 'example drill';
/** The stored cap that says none was published. */
export const UNBOUNDED = Number.MAX_SAFE_INTEGER;

const OTHER_OPERATOR = '00000000-0000-4000-8000-00000000a002';
const OPERATOR = '00000000-0000-4000-8000-00000000a001';

export type AiGroup = 'ai' | 'ai.spend';

interface AiRevision {
  readonly seq: number;
  readonly fields: Readonly<Record<string, string | number>>;
  readonly actor: string | null;
  readonly at: string;
  readonly secretChanged: boolean;
}

const revisionId = (group: AiGroup, seq: number): string =>
  `${group === 'ai' ? '30000000' : '40000000'}-0000-7000-8000-${String(seq).padStart(12, '0')}`;

const first = (fields: AiRevision['fields']): AiRevision => ({
  seq: 1,
  fields,
  actor: null,
  at: '2030-01-02T08:00:00Z',
  secretChanged: false,
});

export class AiMock {
  readonly groups: Record<AiGroup, AiRevision[]> = {
    ai: [
      first({ small_model: '', large_model: '' }),
      {
        seq: 2,
        fields: { small_model: SMALL_MODEL, large_model: LARGE_MODEL },
        actor: OTHER_OPERATOR,
        at: '2030-01-08T10:00:00Z',
        secretChanged: true,
      },
    ],
    'ai.spend': [
      first({ daily_cap_micro: UNBOUNDED }),
      {
        seq: 2,
        fields: { daily_cap_micro: 25_000_000 },
        actor: OPERATOR,
        at: '2030-01-09T09:30:00Z',
        secretChanged: false,
      },
    ],
  };
  catalog: readonly string[] = [SMALL_MODEL, LARGE_MODEL, NEXT_MODEL];
  /** What the gateway uses when a model is stored blank. */
  deployed = { small_model: SMALL_MODEL, large_model: LARGE_MODEL };
  keyRotatedAt: string | null = '2030-01-08T10:00:00Z';
  /** Whether a paid provider is installed. */
  provider: 'http' | 'none' = 'http';
  canRaiseCap = true;
  canEnable = true;
  mode: string | null = 'enabled';
  private version = 2;
  private reason: string | null = null;
  private setBy: string | null = OPERATOR;
  private at: string | null = '2030-01-06T09:00:00Z';

  /** A platform nobody has configured: deployment models, no ceiling published, a switch never set. */
  clear(): void {
    this.groups.ai.length = 1;
    this.groups['ai.spend'].length = 1;
    this.keyRotatedAt = null;
    this.setSwitch(null, null, null);
    this.version = 0;
  }

  stop(): void {
    this.setSwitch('disabled', STOP_REASON, '2030-01-11T16:00:00Z');
  }

  setSwitch(mode: string | null, reason: string | null, at: string | null): void {
    this.mode = mode;
    this.reason = reason;
    this.setBy = mode === null ? null : OPERATOR;
    this.at = at;
    this.version += 1;
  }

  /** Someone else publishes, so the revision the page holds goes stale. */
  supersede(largeModel: string): void {
    const fields = { small_model: SMALL_MODEL, large_model: largeModel };
    this.add('ai', fields, OTHER_OPERATOR, false);
  }

  etag(group: AiGroup): string {
    return `"${revisionId(group, this.head(group).seq)}"`;
  }

  switchEtag(): string {
    return `"${this.version}"`;
  }

  overview(): object {
    return {
      provider: { name: this.provider === 'none' ? null : 'api.example.test', kind: this.provider },
      catalog: {
        version: 'example-catalog-1',
        models: this.catalog.map((id) => ({ id, reserve_micro: 1000 })),
      },
      system_switch: { etag: this.switchEtag(), ...this.switchState() },
      permissions: {
        can_publish: true,
        can_raise_cap: this.canRaiseCap,
        can_set_switch: true,
        can_enable: this.canEnable,
      },
    };
  }

  switchState(): object {
    const { mode, reason, setBy, at, version } = this;
    return { mode, reason, set_by: setBy, at, version };
  }

  view(group: AiGroup): object {
    const head = this.head(group);
    const source = head.seq === 1 ? 'deployment' : 'revision';
    const applied = Object.fromEntries(
      Object.entries(head.fields).map(([name, value]) => [
        name,
        { value: this.inUse(name, value), source },
      ]),
    );
    const secrets =
      group === 'ai'
        ? {
            provider_key: {
              configured: this.keyRotatedAt !== null,
              rotated_at: this.keyRotatedAt,
            },
          }
        : {};
    return {
      ...settingsWire,
      group,
      revision: this.wire(group, head),
      fields: head.fields,
      applied,
      secrets,
    };
  }

  // Nothing stored means the deployment's value; a paid provider without a ceiling spends nothing.
  private inUse(name: string, stored: string | number): string | number {
    if (stored === '') return this.deployed[name as keyof AiMock['deployed']];
    return stored === UNBOUNDED && this.provider === 'http' ? 0 : stored;
  }

  history(group: AiGroup): object {
    const revisions = this.groups[group];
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
        changed_secrets: revision.secretChanged ? ['provider_key'] : [],
      };
    });
    return { ...historyWire, items, next_cursor: null };
  }

  publish(group: AiGroup, body: unknown, at: string): void {
    // The cap endpoint takes the field itself; the settings group wraps its fields.
    const sent = body as { fields?: AiRevision['fields']; secrets?: object };
    const fields = sent.fields ?? (body as AiRevision['fields']);
    this.add(group, fields, OPERATOR, sent.secrets !== undefined);
    if (sent.secrets !== undefined) this.keyRotatedAt = at;
  }

  private add(
    group: AiGroup,
    fields: AiRevision['fields'],
    actor: string,
    secretChanged: boolean,
  ): void {
    const seq = this.head(group).seq + 1;
    this.groups[group].push({ seq, fields, actor, at: '2030-01-12T13:55:00Z', secretChanged });
  }

  private head(group: AiGroup): AiRevision {
    const revisions = this.groups[group];
    return revisions[revisions.length - 1] ?? first({});
  }

  private wire(group: AiGroup, { seq, actor, at }: AiRevision): object {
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
