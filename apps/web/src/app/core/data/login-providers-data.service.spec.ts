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

  it('answers the configured providers and whether the mail link can be requested', async () => {
    const service = answering({ providers: ['google', 'entra'], magic_link: true });
    await expect(service.list(signal)).resolves.toEqual({
      providers: ['google', 'entra'],
      magic_link: true,
    });
  });

  it('answers magic_link false, so the page hides the mail form', async () => {
    const service = answering({ providers: ['google'], magic_link: false });
    await expect(service.list(signal)).resolves.toEqual({
      providers: ['google'],
      magic_link: false,
    });
  });

  it('rejects an HTML page served with a 200, rather than returning no list', async () => {
    const service = answering('<!doctype html>');
    await expect(service.list(signal)).rejects.toThrow(TypeError);
  });

  it('rejects a list answer that carries no magic_link flag', async () => {
    const service = answering({ providers: ['google'] });
    await expect(service.list(signal)).rejects.toThrow(TypeError);
  });
});
