import { TestBed } from '@angular/core/testing';

import { ApiGateway } from '../http/api-gateway';
import { LoginProvidersDataService } from './login-providers-data.service';

function answering(body: unknown): LoginProvidersDataService {
  TestBed.configureTestingModule({
    providers: [{ provide: ApiGateway, useValue: { call: () => Promise.resolve(body) } }],
  });
  return TestBed.inject(LoginProvidersDataService);
}

describe('LoginProvidersDataService', () => {
  const signal = new AbortController().signal;

  it('answers the configured providers', async () => {
    const service = answering({ providers: ['google', 'entra'] });
    await expect(service.list(signal)).resolves.toEqual(['google', 'entra']);
  });

  it('rejects an HTML page served with a 200, rather than returning no list', async () => {
    const service = answering('<!doctype html>');
    await expect(service.list(signal)).rejects.toThrow(TypeError);
  });
});
