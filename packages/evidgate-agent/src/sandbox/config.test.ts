// The sandbox section of `evidgate-agent.yaml`: every accepted shape, every refusal and each
// numeric or list bound at its edge.
import { defaultProxyImage, defaultRegistryUrl, sandboxBounds } from './config.js';
import { describe, expect, it } from 'vitest';

import { parseConfig } from '../config.js';

const identity = '018f0000-0000-7000-8000-00000000a9e1';
const base = [
  'api_url: https://api.evidgate.test',
  `identity_id: ${identity}`,
  'key_file: keys/agent.pem',
  'secrets:',
  '  git_token:',
  '    env: GIT_TOKEN',
].join('\n');
const digest = '0123456789abcdef'.repeat(4);
const workspace = '  workspace_root: /var/lib/evidgate-agent/work';
const sandboxBody = ['  runtime: docker', workspace].join('\n');
const sandbox = ['sandbox:', sandboxBody].join('\n');
const engines = ['engines:', '  playwright:', '    image: mcr.microsoft.com/playwright'].join('\n');
const full = [sandbox, engines].join('\n');

function sandboxWith(...extra: string[]): string {
  return [sandbox, ...extra, engines].join('\n');
}

function configText(sections: string): string {
  return `${base}\n${sections}\n`;
}

function parse(sections: string) {
  return parseConfig(configText(sections), '/srv/agent');
}

function errorOf(sections: string): Error & { code?: string } {
  try {
    parse(sections);
  } catch (error) {
    if (error instanceof Error) {
      return error;
    }
    throw new Error('parseConfig threw a non-Error');
  }
  throw new Error('the sandbox configuration was accepted');
}

function repositoryWith(lines: string[]): string {
  return [full, 'repositories:', '  -', ...lines.map((line) => `    ${line}`)].join('\n');
}

function egressWith(entries: string[]): string {
  return [full, 'egress:', '  allow:', ...entries].join('\n');
}

describe('parseSandbox', () => {
  it('parseSandbox_SandboxAndEngines_AcceptsDefaultsTheRest', () => {
    const config = parse(full);
    const sandboxConfig = config.sandbox;

    expect(sandboxConfig?.runtime).toBe('docker');
    expect(sandboxConfig?.workspaceRoot).toBe('/var/lib/evidgate-agent/work');
    expect(sandboxConfig?.proxyImage).toBe(defaultProxyImage);
    expect(sandboxConfig?.engines.get('playwright')).toBe('mcr.microsoft.com/playwright');
    expect(sandboxConfig?.repositories.size).toBe(0);
    expect(sandboxConfig?.registry.url).toBe(defaultRegistryUrl);
    expect(sandboxConfig?.registry.host).toBe('registry.npmjs.org');
    expect(sandboxConfig?.registry.port).toBe(443);
    expect(sandboxConfig?.registry.private).toBe(false);
    expect(sandboxConfig?.registry.caFile).toBeUndefined();
    expect(sandboxConfig?.egress).toEqual([]);
    expect(sandboxConfig?.limits).toEqual({
      pids: 1024,
      workspaceMb: 10240,
      cpus: 2,
      memoryMb: 8192,
    });
    expect(Object.isFrozen(sandboxConfig)).toBe(true);
    expect(Object.isFrozen(sandboxConfig?.limits)).toBe(true);
  });

  it('parseSandbox_PodmanAndPinnedProxyImage_Accepts', () => {
    const sections = [
      'sandbox:',
      '  runtime: podman',
      workspace,
      `  proxy_image: registry.local:5000/team/squid@sha256:${digest}`,
      engines,
    ].join('\n');

    const sandboxConfig = parse(sections).sandbox;

    expect(sandboxConfig?.runtime).toBe('podman');
    expect(sandboxConfig?.proxyImage).toBe(`registry.local:5000/team/squid@sha256:${digest}`);
  });

  it('parseSandbox_SandboxDependentsWithoutSandbox_Refuses', () => {
    for (const [name, body] of [
      ['engines', 'engines:\n  playwright:\n    image: mcr.microsoft.com/playwright'],
      ['repositories', 'repositories: []'],
      ['registry', 'registry:\n  url: https://registry.example.com'],
      ['egress', 'egress:\n  allow: []'],
    ] as const) {
      const error = errorOf(body);
      expect(error.code).toBe('invalid_config');
      expect(error.message).toContain(`${name} needs sandbox`);
    }
  });

  it('parseSandbox_MissingOrNonMappingSandbox_Refuses', () => {
    expect(errorOf('sandbox:').message).toContain('sandbox must be a mapping');
    expect(errorOf('sandbox: 3').message).toContain('sandbox must be a mapping');
  });

  it('parseSandbox_MissingOrUnknownSandboxKeys_Refuses', () => {
    const unknown = errorOf(sandboxWith('  extra: 1'));
    expect(unknown.message).toContain('sandbox has an unknown key');

    const missingRuntime = errorOf(['sandbox:', workspace, engines].join('\n'));
    expect(missingRuntime.message).toContain('runtime must be a non-empty string');

    const missingRoot = errorOf(['sandbox:', '  runtime: docker', engines].join('\n'));
    expect(missingRoot.message).toContain('workspace_root must be a non-empty string');
  });

  it('parseSandbox_RuntimeOtherThanDockerOrPodman_Refuses', () => {
    const sections = [sandbox.replace('docker', 'containerd'), engines].join('\n');

    expect(errorOf(sections).message).toContain('sandbox.runtime must be docker or podman');
  });

  it('parseSandbox_UnsafeWorkspaceRoot_Refuses', () => {
    for (const bad of ['relative/path', '/', '//', '/var/lib/../etc', '/var/lib/a,b']) {
      const sections = [sandbox.replace('/var/lib/evidgate-agent/work', bad), engines].join('\n');
      expect(errorOf(sections).message).toMatch(/workspace_root/);
    }
    const control = [
      sandbox.replace('/var/lib/evidgate-agent/work', '"/var/lib/\\u0001"'),
      engines,
    ];
    expect(errorOf(control.join('\n')).message).toContain('workspace_root');
  });

  it('parseSandbox_ProxyImageWithTagOrUnpinnedDigest_Refuses', () => {
    for (const bad of [
      'ubuntu/squid:6',
      `ubuntu/squid:6@sha256:${digest}`,
      `ubuntu/squid@sha256:${digest.slice(1)}`,
      `ubuntu/squid@sha256:${digest.toUpperCase()}`,
      'ubuntu/squid',
      `Ubuntu/squid@sha256:${digest}`,
      '',
    ]) {
      const sections = sandboxWith(`  proxy_image: "${bad}"`);
      expect(errorOf(sections).message).toContain('sandbox.proxy_image');
    }
  });

  it('parseSandbox_EnginesWithoutPlaywrightOrWithATag_Refuses', () => {
    expect(errorOf(sandbox).message).toContain('engines is required with sandbox');
    const unknownFamily = errorOf([sandbox, 'engines:', '  node:', '    image: node'].join('\n'));
    expect(unknownFamily.message).toContain('engines has an unknown key');
    const missingImage = errorOf([sandbox, 'engines:', '  playwright: {}'].join('\n'));
    expect(missingImage.message).toContain('engines.playwright.image');
    for (const image of [
      'mcr.microsoft.com/playwright:v1',
      `mcr.microsoft.com/playwright@sha256:${digest}`,
      'playwright:latest',
      'mcr.microsoft.com/Playwright',
    ]) {
      const sections = [sandbox, engines.replace('mcr.microsoft.com/playwright', `"${image}"`)];
      expect(errorOf(sections.join('\n')).message).toContain('engines.playwright.image');
    }
  });

  it('parseSandbox_EngineImageWithRegistryPort_Accepts', () => {
    const sections = [
      sandbox,
      'engines:',
      '  playwright:',
      '    image: registry.local:5000/team/playwright',
    ].join('\n');

    expect(parse(sections).sandbox?.engines.get('playwright')).toBe(
      'registry.local:5000/team/playwright',
    );
  });

  it('parseSandbox_LimitBoundsAtTheirEdges_Enforces', () => {
    for (const [key, property, value] of [
      ['pids', 'pids', sandboxBounds.pids.min],
      ['pids', 'pids', sandboxBounds.pids.max],
      ['workspace_mb', 'workspaceMb', sandboxBounds.workspaceMb.min],
      ['workspace_mb', 'workspaceMb', sandboxBounds.workspaceMb.max],
      ['cpus', 'cpus', sandboxBounds.cpus.min],
      ['cpus', 'cpus', sandboxBounds.cpus.max],
      ['memory_mb', 'memoryMb', sandboxBounds.memoryMb.min],
      ['memory_mb', 'memoryMb', sandboxBounds.memoryMb.max],
    ] as const) {
      const sections = sandboxWith(`  ${key}: ${value}`);
      const limits: Partial<Record<string, number>> = parse(sections).sandbox?.limits ?? {};
      expect(limits[property]).toBe(value);
    }
    for (const [key, value] of [
      ['pids', sandboxBounds.pids.min - 1],
      ['pids', sandboxBounds.pids.max + 1],
      ['workspace_mb', sandboxBounds.workspaceMb.min - 1],
      ['workspace_mb', sandboxBounds.workspaceMb.max + 1],
      ['cpus', sandboxBounds.cpus.min - 1],
      ['cpus', sandboxBounds.cpus.max + 1],
      ['memory_mb', sandboxBounds.memoryMb.min - 1],
      ['memory_mb', sandboxBounds.memoryMb.max + 1],
      ['cpus', 1.5],
    ] as const) {
      const sections = sandboxWith(`  ${key}: ${value}`);
      expect(errorOf(sections).message).toContain(`sandbox.${key}`);
    }
    expect(errorOf(sandboxWith('  cpus: "2"')).message).toContain('sandbox.cpus');
  });
});

describe('parseSandboxRepositories', () => {
  it('parseSandboxRepositories_RepositoryWithAllFields_Accepts', () => {
    const sandboxConfig = parse(
      repositoryWith([
        'url: https://git.example.com:8443/acme/tests.git/',
        'secret: git_token',
        'username: bot-user',
        'private: true',
        'ca_file: certs/git-ca.pem',
      ]),
    ).sandbox;

    expect(sandboxConfig?.repositories.get('https://git.example.com:8443/acme/tests.git')).toEqual({
      url: 'https://git.example.com:8443/acme/tests.git',
      host: 'git.example.com',
      port: 8443,
      private: true,
      secret: 'git_token',
      username: 'bot-user',
      caFile: '/srv/agent/certs/git-ca.pem',
    });
  });

  it('parseSandboxRepositories_RepositoryFields_Defaults', () => {
    const entry = parse(
      repositoryWith(['url: https://git.example.com/acme/tests.git']),
    ).sandbox?.repositories.get('https://git.example.com/acme/tests.git');

    expect(entry).toEqual({
      url: 'https://git.example.com/acme/tests.git',
      host: 'git.example.com',
      port: 443,
      private: false,
      username: 'x-access-token',
    });
  });

  it('parseSandboxRepositories_RepositoryUrlNotHttpsOrWithCredentials_Refuses', () => {
    for (const [url, expected] of [
      ['http://git.example.com/acme/tests.git', 'must use https'],
      // Joined here so that no line reads as a committed credential.
      [['https://user', 'secret@git.example.com/acme/tests.git'].join(':'), 'user information'],
      ['https://git.example.com/acme/tests.git?token=x', 'query or fragment'],
      ['https://git.example.com/acme/tests.git#frag', 'query or fragment'],
      ['https://git.example.com/a b', 'must be an https URL'],
      ['https://[::1]/acme/tests.git', 'host must be a host name'],
      ['https://bad_host/acme/tests.git', 'host must be a host name'],
      ['git.example.com/acme/tests.git', 'is not a URL'],
      ['https://git.example.com:0/acme/tests.git', 'invalid port'],
    ] as const) {
      const error = errorOf(repositoryWith([`url: "${url}"`]));
      expect(error.message).toContain('repositories[0].url');
      expect(error.message).toContain(expected);
    }
  });

  it('parseSandboxRepositories_RepositoryDuplicateUrlIgnoringTrailingSlash_Refuses', () => {
    const sections = [
      full,
      'repositories:',
      '  - url: https://git.example.com/acme/tests.git',
      '  - url: https://git.example.com/acme/tests.git/',
    ].join('\n');

    expect(errorOf(sections).message).toContain('repositories[1].url duplicates');
  });

  it('parseSandboxRepositories_RepositoryUnknownOrMalformedFields_Refuses', () => {
    expect(
      errorOf(repositoryWith(['url: https://git.example.com/a', 'extra: 1'])).message,
    ).toContain('repositories[0] has an unknown key');
    expect(
      errorOf(repositoryWith(['url: https://git.example.com/a', 'secret: missing'])).message,
    ).toContain('repositories[0].secret must name a configured secret');
    for (const username of ['a:b', 'tab\there', '']) {
      const error = errorOf(
        repositoryWith(['url: https://git.example.com/a', `username: "${username}"`]),
      );
      expect(error.message).toContain('username');
    }
    expect(
      errorOf(repositoryWith(['url: https://git.example.com/a', 'private: "yes"'])).message,
    ).toContain('repositories[0].private must be true or false');
    expect(
      errorOf(repositoryWith(['url: https://git.example.com/a', 'ca_file: ""'])).message,
    ).toContain('repositories[0].ca_file');
  });

  it('parseSandboxRepositories_RepositoryListTypeAndBound_Enforces', () => {
    expect(errorOf([full, 'repositories: x'].join('\n')).message).toContain(
      'repositories must be a list',
    );
    const build = (count: number): string =>
      [
        full,
        'repositories:',
        ...Array.from({ length: count }, (_, index) => [
          `  - url: https://git.example.com/acme/r${index}.git`,
        ]).flat(),
      ].join('\n');
    expect(parse(build(sandboxBounds.repositories)).sandbox?.repositories.size).toBe(
      sandboxBounds.repositories,
    );
    expect(errorOf(build(sandboxBounds.repositories + 1)).message).toContain(
      `at most ${sandboxBounds.repositories}`,
    );
  });
});

describe('parseSandboxRegistry', () => {
  it('parseSandboxRegistry_RegistryWithPrivateAndCaFile_Accepts', () => {
    const sections = [
      full,
      'registry:',
      '  url: https://npm.example.com:8443/',
      '  private: true',
      '  ca_file: certs/registry-ca.pem',
    ].join('\n');

    expect(parse(sections).sandbox?.registry).toEqual({
      url: 'https://npm.example.com:8443',
      host: 'npm.example.com',
      port: 8443,
      private: true,
      caFile: '/srv/agent/certs/registry-ca.pem',
    });
  });

  it('parseSandboxRegistry_RegistryMalformed_Refuses', () => {
    expect(
      errorOf([full, 'registry:', '  url: http://npm.example.com'].join('\n')).message,
    ).toContain('registry.url must use https');
    expect(errorOf([full, 'registry:', '  extra: 1'].join('\n')).message).toContain(
      'registry has an unknown key',
    );
    expect(errorOf([full, 'registry:', '  private: 1'].join('\n')).message).toContain(
      'registry.private must be true or false',
    );
    expect(errorOf([full, 'registry:', '  ca_file: 7'].join('\n')).message).toContain(
      'registry.ca_file must be a non-empty string',
    );
  });
});

describe('parseSandboxEgress', () => {
  it('parseSandboxEgress_EgressEntriesAndLowerCasesHosts_Accepts', () => {
    const sections = egressWith([
      '    - host: App.Example.COM',
      '      port: 443',
      '      private: true',
      '    - host: 10.0.0.5',
      '      port: 8080',
    ]);

    expect(parse(sections).sandbox?.egress).toEqual([
      { host: 'app.example.com', port: 443, private: true },
      { host: '10.0.0.5', port: 8080, private: false },
    ]);
  });

  it('parseSandboxEgress_EgressHostOutsideHostNamesAndIpv4_Refuses', () => {
    for (const host of [
      '*.example.com',
      '::1',
      '[::1]',
      'https://app.example.com',
      'app.example.com:443',
      'bad_host.example.com',
      '300.1.2.3',
      '01.2.3.4',
      'app.example.com.',
      '',
      'a..b',
    ]) {
      const sections = egressWith([`    - host: "${host}"`, '      port: 443']);
      expect(errorOf(sections).message).toContain('egress.allow[0].host');
    }
  });

  it('parseSandboxEgress_EgressPortOutsideRange_Refuses', () => {
    for (const port of ['0', '65536', '1.5', '"443"', '-1']) {
      const sections = egressWith([`    - host: app.example.com`, `      port: ${port}`]);
      expect(errorOf(sections).message).toMatch(/port/);
    }
    const missing = egressWith(['    - host: app.example.com']);
    expect(errorOf(missing).message).toContain('egress.allow[0].port');
  });

  it('parseSandboxEgress_EgressMalformedSection_Refuses', () => {
    expect(errorOf([full, 'egress:', '  extra: []'].join('\n')).message).toContain(
      'egress has an unknown key',
    );
    expect(errorOf([full, 'egress: {}'].join('\n')).message).toContain('egress needs allow');
    expect(errorOf([full, 'egress:', '  allow: x'].join('\n')).message).toContain(
      'egress.allow must be a list',
    );
    expect(
      errorOf(egressWith(['    - host: app.example.com', '      port: 443', '      x: 1'])),
    ).toBeDefined();
    expect(
      errorOf(egressWith(['    - host: app.example.com', '      port: 443', '      private: "no"']))
        .message,
    ).toContain('egress.allow[0].private must be true or false');
  });

  it('parseSandboxEgress_EgressListBound_Enforces', () => {
    const build = (count: number): string =>
      egressWith(
        Array.from({ length: count }, (_, index) => [
          `    - host: h${index}.example.com`,
          '      port: 443',
        ]).flat(),
      );
    expect(parse(build(sandboxBounds.egress)).sandbox?.egress.length).toBe(sandboxBounds.egress);
    expect(errorOf(build(sandboxBounds.egress + 1)).message).toContain(
      `at most ${sandboxBounds.egress}`,
    );
  });
});
