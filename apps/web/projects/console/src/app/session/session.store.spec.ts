import { createEnvironmentInjector, EnvironmentInjector } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';

import { SessionStore } from './session.store';
import { settle } from '../console.test-support';

const START = Date.parse('2030-01-01T09:00:00Z');
const SESSION = {
  displayId: '00000000-0000-4000-8000-00000000a001',
  idleExpiresAt: new Date(START + 30 * 60_000).toISOString(),
  absoluteExpiresAt: new Date(START + 8 * 3_600_000).toISOString(),
  signedInRecently: true,
};

describe('a session shared by two tabs', () => {
  afterEach(() => vi.useRealTimers());

  it('moves the idle deadline of the other tab when one tab is used, sending no data', async () => {
    vi.useFakeTimers({ toFake: ['Date'], now: START });
    const first = TestBed.inject(SessionStore);
    const secondTab = createEnvironmentInjector(
      [SessionStore],
      TestBed.inject(EnvironmentInjector),
    );
    const second = secondTab.get(SessionStore);
    const heard: unknown[] = [];
    const listener = new BroadcastChannel('evidgate-console-activity');
    listener.onmessage = (event: MessageEvent<unknown>) => heard.push(event.data);
    first.signedIn(SESSION, START);
    second.signedIn(SESSION, START);

    vi.setSystemTime(START + 10 * 60_000);
    first.active();

    await settle(() => {
      const state = second.state();
      const idle = state.status === 'signed-in' ? Date.parse(state.session.idleExpiresAt) : 0;
      // Waiting advances the faked clock by a few milliseconds.
      expect(idle).toBeGreaterThanOrEqual(START + 40 * 60_000);
    });
    expect(heard).toEqual([null]);
    listener.close();
    secondTab.destroy();
  });
});
