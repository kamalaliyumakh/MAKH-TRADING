import { TestBed } from '@angular/core/testing';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { NavigationEnd, provideRouter, Router } from '@angular/router';
import { App } from './app';
import { appConfig } from './app.config';
import { HOSTED_TRADING_AUTH, TradingSessionService } from './auth/trading-session.service';

describe('App', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([])],
    }).compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('renders a clearly locked paper foundation', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    expect(compiled.textContent).toContain('Paper only');
    expect(compiled.querySelector('.mode')?.getAttribute('title')).toContain(
      'No broker connection',
    );
  });

  it('moves keyboard focus to portal content without navigating', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    const skipLink = compiled.querySelector<HTMLAnchorElement>('.skip-link')!;
    const main = compiled.querySelector<HTMLElement>('#portal-content')!;

    skipLink.click();

    expect(document.activeElement).toBe(main);
  });
});

describe('Hosted sidebar navigation', () => {
  it('keeps the outlet mounted from sign-in through all three account reads', async () => {
    const session = { token: '', ensureSession: () => !!session.token };
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        ...appConfig.providers,
        provideHttpClientTesting(),
        { provide: HOSTED_TRADING_AUTH, useValue: true },
        { provide: TradingSessionService, useValue: session },
      ],
    });
    const fixture = TestBed.createComponent(App);
    const router = TestBed.inject(Router);
    const http = TestBed.inject(HttpTestingController);
    const root = fixture.nativeElement as HTMLElement;
    fixture.detectChanges();
    await router.navigateByUrl('/login');
    fixture.detectChanges();
    const outlet = root.querySelector('router-outlet')!;
    expect(root.querySelector('makh-login-page')).not.toBeNull();

    session.token = 'test-token';
    await router.navigateByUrl('/app/reports');
    fixture.detectChanges();
    expect(root.querySelector('router-outlet')).toBe(outlet);
    expect(root.querySelector('makh-reports-page')).not.toBeNull();

    const accountId = '00000000-0000-4000-8000-000000000001';
    for (const [route, path] of [
      ['scanner', '/api/v1/scanner/snapshot'],
      ['trading', `/api/v1/trading/accounts/${accountId}/overview`],
      ['risk', `/api/v1/risk/accounts/${accountId}/overview`],
    ]) {
      const navigated = new Promise<void>((resolve) => {
        const subscription = router.events.subscribe((event) => {
          if (event instanceof NavigationEnd && event.urlAfterRedirects === `/app/${route}`) {
            subscription.unsubscribe();
            resolve();
          }
        });
      });
      root.querySelector<HTMLAnchorElement>(`nav a[href="/app/${route}"]`)!.click();
      await navigated;
      fixture.detectChanges();
      if (route !== 'scanner') {
        http.expectOne('/api/v1/session').flush({
          accountId,
          accountMode: 'paper',
          subject: 'test-user',
          roles: [],
        });
      }
      const read = http.expectOne(path);
      expect(read.request.headers.get('Authorization')).toBe('Bearer test-token');
      read.flush(null, { status: 404, statusText: 'Not Found' });
    }
    http
      .match('/api/v1/administration/access-requests/permission')
      .forEach((request) => request.flush(null, { status: 403, statusText: 'Forbidden' }));
    http.verify();
  });
});
