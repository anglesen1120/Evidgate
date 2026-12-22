import { ComponentHarness } from '@angular/cdk/testing';
import { TestbedHarnessEnvironment } from '@angular/cdk/testing/testbed';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { TrackerConnectionIncompletePage } from './tracker-connection-incomplete.page';

class PageHarness extends ComponentHarness {
  static hostSelector = 'app-tracker-connection-incomplete-page';
  readonly main = this.locatorFor('main#main-content');
  readonly heading = this.locatorFor('h1');
  readonly home = this.locatorFor('a');
}

describe('TrackerConnectionIncompletePage', () => {
  it('answers without a session or any data and leads back into the app', async () => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideRouter([])],
    });

    const harness = await TestbedHarnessEnvironment.harnessForFixture(
      TestBed.createComponent(TrackerConnectionIncompletePage),
      PageHarness,
    );

    expect(await (await harness.heading()).text()).toBe('The connection was not completed');
    expect(await (await harness.main()).text()).toContain('Nothing was connected.');
    expect(await (await harness.home()).getAttribute('href')).toBe('/');
  });
});
