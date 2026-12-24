import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { SupportGrantsDataService } from './support-grants-data.service';

const baseUrl = `${location.origin}${API_BASE_PATH}`;

describe('SupportGrantsDataService', () => {
  let http: HttpTestingController;
  let data: SupportGrantsDataService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideApi(baseUrl),
        provideHttpClientTesting(),
        provideZonelessChangeDetection(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    data = TestBed.inject(SupportGrantsDataService);
  });

  afterEach(() => {
    http.verify();
    TestBed.resetTestingModule();
  });

  it('reads one cursor page of the organization and omits an absent cursor', async () => {
    const first = data.list('org1', { limit: 20 });
    const request = await takeRequest(http, `${baseUrl}/orgs/org1/support-grants`);
    expect([...new URL(request.request.urlWithParams).searchParams.keys()]).toEqual(['limit']);
    request.flush(JSON.stringify({ items: [], next_cursor: 'next' }), { headers: JSON_HEADERS });
    await expect(first).resolves.toEqual({ items: [], next_cursor: 'next' });

    const second = data.list('org1', { limit: 20, cursor: 'next' });
    const paged = await takeRequest(http, `${baseUrl}/orgs/org1/support-grants`);
    expect(new URL(paged.request.urlWithParams).searchParams.get('cursor')).toBe('next');
    paged.flush(JSON.stringify({ items: [], next_cursor: null }), { headers: JSON_HEADERS });
    await second;
  });

  it.each(['approve', 'revoke'] as const)(
    'posts %s with the key of the user intent',
    async (action) => {
      const pending = data[action]('grant1', { idempotencyKey: 'key-1' });
      const request = await takeRequest(http, `${baseUrl}/support-grants/grant1/${action}`);
      expect(request.request.method).toBe('POST');
      expect(request.request.headers.get('Idempotency-Key')).toBe('key-1');
      request.flush('', { status: 200, statusText: 'OK' });
      await expect(pending).resolves.toBeUndefined();
    },
  );
});
