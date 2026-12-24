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
import { ReportComparisonDataService } from './report-comparison-data.service';

const takeRequest = takeRequestWith(EXACT_MATCH_PROFILE);
const BASE = `${location.origin}${API_BASE_PATH}`;

describe('ReportComparisonDataService', () => {
  let http: HttpTestingController;
  let service: ReportComparisonDataService;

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
    service = TestBed.inject(ReportComparisonDataService);
  });
  afterEach(() => http.verify());

  it('reads report pages, a comparison page and a download URL', async () => {
    const reports = service.listReports('r-1', { limit: 20 });
    (await takeRequest(http, `${BASE}/runs/r-1/reports?limit=20`)).flush('{"items":[]}', {
      headers: JSON_HEADERS,
    });
    await reports;

    const detail = service.getComparison('r-1', 'rep-1', { limit: 100, cursor: '100' });
    (
      await takeRequest(http, `${BASE}/runs/r-1/reports/rep-1/comparison?limit=100&cursor=100`)
    ).flush('{}', { headers: JSON_HEADERS });
    await detail;

    const url = service.getDownloadUrl('a-1');
    (await takeRequest(http, `${BASE}/artifacts/a-1/download-url`)).flush('{}', {
      headers: JSON_HEADERS,
    });
    await url;
  });
});
