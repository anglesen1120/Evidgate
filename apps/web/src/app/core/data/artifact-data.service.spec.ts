import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import {
  EXACT_MATCH_PROFILE,
  JSON_HEADERS,
  takeRequestWith,
} from '../../shared/testing/http-data.testing';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { ArtifactDataService } from './artifact-data.service';

const takeRequest = takeRequestWith(EXACT_MATCH_PROFILE);
const BASE = `${location.origin}${API_BASE_PATH}`;

describe('ArtifactDataService', () => {
  let http: HttpTestingController;
  let service: ArtifactDataService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideApi(BASE),
        provideHttpClientTesting(),
        provideZonelessChangeDetection(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    service = TestBed.inject(ArtifactDataService);
  });
  afterEach(() => http.verify());

  it('reads a run’s files for one attempt and one file’s signed addresses', async () => {
    const files = service.listRunArtifacts('r-1', {
      limit: 20,
      execution_key: 'ab',
      attempt_no: 2,
    });
    (
      await takeRequest(http, `${BASE}/runs/r-1/artifacts?limit=20&execution_key=ab&attempt_no=2`)
    ).flush('{"items":[],"next_cursor":null}', { headers: JSON_HEADERS });
    await files;

    const url = service.getDownloadUrl('a-1');
    (await takeRequest(http, `${BASE}/artifacts/a-1/download-url`)).flush('{}', {
      headers: JSON_HEADERS,
    });
    await url;
  });
});
