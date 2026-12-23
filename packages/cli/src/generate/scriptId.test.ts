import { describe, expect, it } from 'vitest';

import { deriveScriptIdentity, type ScriptIdentityInput } from './scriptId.js';

const golden: ScriptIdentityInput = {
  orgId: '00000000-0000-7000-8000-000000000009',
  projectId: '00000000-0000-7000-8000-000000000001',
  caseId: '0198a000-0000-7000-8000-000000000002',
  caseVersionNo: 3,
  environmentKey: 'staging',
  environmentRevisionHash: `sha256:${'a'.repeat(64)}`,
  body: "import { expect, test } from '@playwright/test';\n",
};

describe('deriveScriptIdentity', () => {
  it('reproduces the shared golden vector', () => {
    const identity = deriveScriptIdentity(golden);
    expect(identity.scriptId).toBe('713233ce-1ddb-82e0-a9ec-1ddd1af577f2');
    expect(identity.fingerprint).toBe(
      '713233ce1ddb92e0a9ec1ddd1af577f2ea64a13bd8ff898de27219177f79b8a4',
    );
    expect(identity.content).toBe(
      `// evidgate.script: 713233ce-1ddb-82e0-a9ec-1ddd1af577f2\n${golden.body}`,
    );
    expect(identity.contentHash).toMatch(/^sha256:[0-9a-f]{64}$/);
  });

  it('is case-insensitive for ids and sensitive to every other input', () => {
    const base = deriveScriptIdentity(golden).fingerprint;
    expect(
      deriveScriptIdentity({ ...golden, projectId: golden.projectId.toUpperCase() }).fingerprint,
    ).toBe(base);
    const changed: Partial<ScriptIdentityInput>[] = [
      { orgId: '00000000-0000-7000-8000-00000000000a' },
      { caseVersionNo: 4 },
      { environmentKey: 'prod' },
      { environmentRevisionHash: `sha256:${'b'.repeat(64)}` },
      { body: `${golden.body}\n` },
    ];
    for (const change of changed) {
      expect(deriveScriptIdentity({ ...golden, ...change }).fingerprint).not.toBe(base);
    }
  });
});
