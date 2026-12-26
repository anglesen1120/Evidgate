import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { HealingOptInView } from '@evidgate/sdk';

import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { createIntent } from '../http/intent';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { HealingOptInDataService } from './healing-optin-data.service';

const API_BASE_URL = `${location.origin}${API_BASE_PATH}`;
const OPTIN_URL = `${API_BASE_URL}/orgs/o1/healing/optin-requests`;
const STORED = { id: 'r1', state: 'requested' } as HealingOptInView;

describe('HealingOptInDataService generated operations', () => {
  let service: HealingOptInDataService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideApi(API_BASE_URL),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    service = TestBed.inject(HealingOptInDataService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
    TestBed.resetTestingModule();
  });

  it('reads the next page by its cursor', async () => {
    const page = { items: [], next_cursor: null, sole_consent_available: true, provider: 'mock' };
    const read = service.list('o1', 'c2');
    const request = await takeRequest(httpMock, `${OPTIN_URL}?cursor=c2`);
    expect(request.request.method).toBe('GET');
    expect(request.request.headers.has('Idempotency-Key')).toBe(false);
    request.flush(JSON.stringify(page), { headers: JSON_HEADERS });
    await expect(read).resolves.toEqual(page);
  });

  it.each([
    ['approve', 'approve', { test_data_only_acknowledged: true }],
    ['revoke', 'revoke', { reason: 'Trial over' }],
  ] as const)('sends %s to the row with the intent key', async (action, segment, body) => {
    const intent = createIntent();
    const write = service[action]('o1', 'r1', body, intent);
    const request = await takeRequest(httpMock, `${OPTIN_URL}/r1/${segment}`);
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe(intent.idempotencyKey);
    expect(JSON.parse(request.request.body as string)).toEqual(body);
    request.flush(JSON.stringify(STORED), { headers: JSON_HEADERS });
    await expect(write).resolves.toEqual(STORED);
  });

  it('requests consent for the provider and scope it is given', async () => {
    const body = { provider: 'mock', scope: { all: true } };
    const write = service.request('o1', body, createIntent());
    const request = await takeRequest(httpMock, OPTIN_URL);
    expect(request.request.method).toBe('POST');
    expect(JSON.parse(request.request.body as string)).toEqual(body);
    request.flush(JSON.stringify(STORED), { status: 201, statusText: '', headers: JSON_HEADERS });
    await expect(write).resolves.toEqual(STORED);
  });
});
