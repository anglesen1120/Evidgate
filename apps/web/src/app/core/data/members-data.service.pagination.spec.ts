import { BrowserPlatformLocation, PlatformLocation } from '@angular/common';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideApi } from '../http/api-client';
import { API_BASE_PATH } from '../http/api-origin';
import { JSON_HEADERS, takeRequest } from '../../shared/testing/http-data.testing';
import { MembersDataService } from './members-data.service';

const BASE = `${location.origin}${API_BASE_PATH}`;

describe('MembersDataService page size', () => {
  let http: HttpTestingController;
  let service: MembersDataService;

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
    service = TestBed.inject(MembersDataService);
  });
  afterEach(() => http.verify());

  it('preserves the shared limit of 50 when the limit is omitted', async () => {
    const result = service.listMemberships('org-1');
    const request = await takeRequest(http, `${BASE}/orgs/org-1/memberships`);
    const url = new URL(request.request.urlWithParams);
    expect(url.searchParams.get('limit')).toBe('50');
    expect(url.searchParams.has('cursor')).toBe(false);
    request.flush({ items: [], next_cursor: null }, { headers: JSON_HEADERS });
    await expect(result).resolves.toEqual({ items: [], next_cursor: null });
  });

  it.each([undefined, 20, 50, 100])(
    'sends the selected limit %s with the opaque cursor',
    async (limit) => {
      const result = service.listMemberships('org-1', 'opaque+/cursor=', limit);
      const request = await takeRequest(http, `${BASE}/orgs/org-1/memberships`);
      const url = new URL(request.request.urlWithParams);
      expect(url.searchParams.get('limit')).toBe(String(limit ?? 50));
      expect(url.searchParams.get('cursor')).toBe('opaque+/cursor=');
      request.flush({ items: [], next_cursor: null }, { headers: JSON_HEADERS });
      await expect(result).resolves.toEqual({ items: [], next_cursor: null });
    },
  );

  it('reads every page of the member list for a picker', async () => {
    const result = service.listAllMemberships('org-1');
    const url = `${BASE}/orgs/org-1/memberships`;
    const first = await takeRequest(http, url);
    first.flush({ items: [{ id: 'm-1' }], next_cursor: 'c-2' }, { headers: JSON_HEADERS });
    const second = await takeRequest(http, url);
    expect(new URL(second.request.urlWithParams).searchParams.get('cursor')).toBe('c-2');
    second.flush({ items: [{ id: 'm-2' }], next_cursor: null }, { headers: JSON_HEADERS });
    await expect(result).resolves.toEqual([{ id: 'm-1' }, { id: 'm-2' }]);
  });
});
