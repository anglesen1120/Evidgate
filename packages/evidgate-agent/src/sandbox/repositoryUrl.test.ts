import { describe, expect, it } from 'vitest';

import { repositoryUrl } from './repositoryUrl.js';

describe('repositoryUrl', () => {
  it('repositoryUrl_CaseDefaultPortAndSlash_GivesOneSpelling', () => {
    expect(repositoryUrl('https://Git.Example.COM:443/acme/app/')).toBe(
      'https://git.example.com/acme/app',
    );
  });

  it('repositoryUrl_PathCase_IsKept', () => {
    expect(repositoryUrl('https://git.example.com/Acme/App')).toBe(
      'https://git.example.com/Acme/App',
    );
  });

  it('repositoryUrl_NotAUrl_StaysAsItIs', () => {
    expect(repositoryUrl('not a url/')).toBe('not a url');
  });
});
