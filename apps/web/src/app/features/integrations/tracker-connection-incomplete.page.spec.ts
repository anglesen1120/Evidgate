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

    // The same page answers an expired read or write consent, so it claims neither was undone.
    expect(await (await harness.heading()).text()).toBe('The authorisation was not completed');
    expect(await (await harness.main()).text()).toContain(
      'Nothing was changed; an existing connection keeps working.',
    );
    expect(await (await harness.home()).getAttribute('href')).toBe('/');
  });
});
