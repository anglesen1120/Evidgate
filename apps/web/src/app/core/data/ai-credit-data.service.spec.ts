import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import type { AiCreditView } from '@evidgate/sdk';

import { isApiRequestError } from '../http/api-error';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { AiCreditDataService } from './ai-credit-data.service';

const API_BASE_URL = `${location.origin}${API_BASE_PATH}`;
const CREDIT_URL = `${API_BASE_URL}/orgs/o-1/ai-credit`;

const VIEW: AiCreditView = {
  balance_micro: null,
  reserved_micro: null,
  period_cap_micro: null,
  period_spent_micro: null,
  period_start: null,
  unavailable_reason: 'no_ai_credit_account',
  usage: null,
  usage_by_action: null,
};

describe('AiCreditDataService', () => {
  let httpMock: HttpTestingController;
  let service: AiCreditDataService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideApi(API_BASE_URL),
        provideHttpClientTesting(),
        { provide: PlatformLocation, useClass: BrowserPlatformLocation },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    service = TestBed.inject(AiCreditDataService);
  });

  afterEach(() => httpMock.verify());

  it('reads the org address and returns the wire view as served', async () => {
    const read = service.read('o-1', new AbortController().signal);

    const request = await takeRequest(httpMock, CREDIT_URL);
    expect(request.request.method).toBe('GET');
    request.flush(JSON.stringify(VIEW), { status: 200, statusText: '', headers: JSON_HEADERS });

    await expect(read).resolves.toEqual(VIEW);
  });

  it('rejects a 403 as a typed forbidden failure', async () => {
    const read = service.read('o-1', new AbortController().signal).catch((error: unknown) => error);

    (await takeRequest(httpMock, CREDIT_URL)).flush(
      JSON.stringify({
        error: { code: 'forbidden', message: 'no', request_id: 'r-1', retryable: false },
      }),
      { status: 403, statusText: 'Forbidden', headers: JSON_HEADERS },
    );

    const error = await read;
    expect(isApiRequestError(error) && error.error.kind).toBe('forbidden');
  });
});
