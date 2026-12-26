import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed, type ComponentFixture } from '@angular/core/testing';
import type { DownloadUrlResponse } from '@evidgate/sdk';
import { vi, type Mock } from 'vitest';

import { ArtifactDataService } from '../../../core/data/artifact-data.service';
import { ApiRequestError } from '../../../core/http/api-error';
import { SessionStore } from '../../../core/session/session.store';
import { apiError } from '../../../shared/testing/http-data.testing';
import { OPEN_DOWNLOAD } from '../../../shared/browser/signed-url';
import { ReportDownloadComponent } from './report-download.component';

interface Pending {
  readonly resolve: (answer: DownloadUrlResponse) => void;
  readonly reject: (cause: unknown) => void;
}

describe('ReportDownloadComponent', () => {
  let fixture: ComponentFixture<ReportDownloadComponent>;
  let pending: Map<string, Pending>;
  let openDownload: Mock<(url: string) => boolean>;

  const button = (): HTMLButtonElement =>
    (fixture.nativeElement as HTMLElement).querySelector('button')!;
  const answer = (id: string): DownloadUrlResponse => ({
    artifact_id: id,
    download_url: `https://storage.example.test/${id}`,
    expires_at: '2026-12-01T11:00:00Z',
  });

  /** Lets a settled answer run its continuation before the view is read. */
  async function flush(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function show(artifactId: string): Promise<void> {
    fixture.componentRef.setInput('artifactId', artifactId);
    await fixture.whenStable();
  }

  async function press(): Promise<void> {
    button().click();
    await fixture.whenStable();
  }

  beforeEach(async () => {
    pending = new Map();
    openDownload = vi.fn<(url: string) => boolean>(() => true);
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        {
          provide: ArtifactDataService,
          useValue: {
            getDownloadUrl: (id: string) =>
              new Promise<DownloadUrlResponse>((resolve, reject) =>
                pending.set(id, { resolve, reject }),
              ),
          },
        },
        { provide: SessionStore, useValue: { has: () => true } },
        { provide: OPEN_DOWNLOAD, useValue: openDownload },
      ],
    });
    fixture = TestBed.createComponent(ReportDownloadComponent);
    await show('a');
  });

  it('leaves the button active when an answer arrives after another report was chosen', async () => {
    await press();
    await show('b');
    pending.get('a')!.resolve(answer('a'));
    await flush();
    await show('a');

    expect(button().getAttribute('aria-disabled')).toBe('false');
    expect(openDownload).not.toHaveBeenCalled();
  });

  it('keeps the newer request busy when an older one fails late', async () => {
    await press();
    await show('b');
    await press();
    pending.get('a')!.reject(new ApiRequestError(apiError('forbidden', 403).error));
    await flush();

    expect(button().getAttribute('aria-busy')).toBe('true');
    pending.get('b')!.resolve(answer('b'));
    await flush();
    expect(openDownload).toHaveBeenCalledExactlyOnceWith('https://storage.example.test/b');
  });
});
