import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import {
  HOSTED_TRADING_AUTH,
  TradingSessionService,
  tradingReadInterceptor,
} from './trading-session.service';

describe('TradingSessionService', () => {
  it('checks account scope before attaching an in-memory token to read routes only', async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([tradingReadInterceptor])),
        provideHttpClientTesting(),
        { provide: HOSTED_TRADING_AUTH, useValue: true },
      ],
    });
    const service = TestBed.inject(TradingSessionService);
    const requests = TestBed.inject(HttpTestingController);
    const client = TestBed.inject(HttpClient);
    const challengeId = '11111111-1111-1111-1111-111111111111';
    const begin = service.begin('trader@example.test', 'test-password');
    requests.expectOne('/auth/local/sign-in').flush({ challengeId, expiresIn: 300 });
    await begin;
    expect(service.codeSecondsRemaining).toBeGreaterThan(0);
    await expect(service.resend()).rejects.toThrow('Cannot resend code');
    const verify = service.verify('012345');
    requests
      .expectOne('/auth/local/sign-in/verify')
      .flush({ accessToken: 'fixture-jwt', expiresIn: 600 });
    await Promise.resolve();
    const session = requests.expectOne('/auth/local/session');
    expect(session.request.headers.get('Authorization')).toBe('Bearer fixture-jwt');
    expect(service.token).toBeNull();
    session.flush({ accountId: challengeId, accountMode: 'paper' });
    await verify;
    client.get('/api/v1/dashboard').subscribe();
    const dashboard = requests.expectOne('/api/v1/dashboard');
    expect(dashboard.request.headers.get('Authorization')).toBe('Bearer fixture-jwt');
    dashboard.flush({});
    client.get('/api/v1/administration/access-requests/permission').subscribe();
    const admin = requests.expectOne('/api/v1/administration/access-requests/permission');
    expect(admin.request.headers.has('Authorization')).toBe(false);
    admin.flush({});
    service.clear();
    expect(service.token).toBeNull();
    const restore = service.ensureSession();
    expect(service.ensureSession()).toBe(restore);
    const refresh = requests.expectOne('/auth/local/browser-session/refresh');
    expect(refresh.request.headers.get('X-MAKH-Session')).toBe('1');
    refresh.flush({
      accessToken: 'restored-jwt',
      expiresIn: 600,
      adminMfaAvailable: true,
      adminElevated: false,
    });
    expect(await restore).toBe(true);
    expect(service.token).toBe('restored-jwt');
    expect(service.adminElevated).toBe(false);
    requests.verify();
  });
});
