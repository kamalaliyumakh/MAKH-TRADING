import { DOCUMENT } from '@angular/common';
import { HttpClient, HttpInterceptorFn } from '@angular/common/http';
import { DestroyRef, Injectable, InjectionToken, inject } from '@angular/core';
import { firstValueFrom, from, switchMap, timeout } from 'rxjs';

export const HOSTED_TRADING_AUTH = new InjectionToken<boolean>('Hosted Trading authentication', {
  providedIn: 'root',
  factory: () =>
    inject(DOCUMENT).querySelector('meta[name="makh-auth-mode"]')?.getAttribute('content') ===
    'trading',
});

const readApi =
  /^\/api\/v1\/(?:session|dashboard|journal|scanner\/(?:snapshot|runs\/[a-f0-9-]{36})|symbols\/[^/?]+\/workspace|(?:trading|risk)\/accounts\/[a-f0-9-]{36}\/overview)$/i;
const watchlistApi = /^\/api\/v1\/paper\/accounts\/[a-f0-9-]{36}\/watchlist$/i;
const watchlistSymbolApi =
  /^\/api\/v1\/paper\/accounts\/[a-f0-9-]{36}\/watchlist\/[a-z0-9.-]{1,12}$/i;
const paperOrdersApi = /^\/api\/v1\/paper\/accounts\/[a-f0-9-]{36}\/simulated-orders$/i;
const paperCancelApi =
  /^\/api\/v1\/paper\/accounts\/[a-f0-9-]{36}\/simulated-orders\/[a-f0-9-]{36}\/cancel$/i;
const paperRiskApi = /^\/api\/v1\/paper\/accounts\/[a-f0-9-]{36}\/risk-rules$/i;
const adminReads =
  /^\/api\/v1\/administration\/(?:access-requests(?:\/permission)?\/?|users(?:\/permission)?)$/;
const adminDecision = /^\/api\/v1\/administration\/access-requests\/[a-f0-9-]{36}\/decision$/i;
const adminProfile = /^\/api\/v1\/administration\/users\/[a-f0-9-]{36}\/paper-profile$/i;

@Injectable({ providedIn: 'root' })
export class TradingSessionService {
  private readonly http = inject(HttpClient);
  private readonly document = inject(DOCUMENT);
  private restoring: Promise<boolean> | null = null;
  private ending = false;
  private lastActivity = 0;
  private challengeId: string | null = null;
  private codeDeadline = 0;
  private accessToken: string | null = null;
  private expiresAt = 0;
  adminMfaAvailable = false;
  adminElevated = false;

  constructor() {
    const browser = this.document.defaultView;
    if (!browser || !inject(HOSTED_TRADING_AUTH)) return;
    const noteActivity = () => {
      if (this.document.visibilityState === 'visible') this.lastActivity = Date.now();
    };
    const activity = ['pointerdown', 'keydown', 'touchstart'] as const;
    for (const event of activity)
      this.document.addEventListener(event, noteActivity, { passive: true });
    const timer = browser.setInterval(() => {
      if (
        this.accessToken &&
        !this.challengeId &&
        this.document.visibilityState === 'visible' &&
        Date.now() - this.lastActivity < 5 * 60_000 &&
        this.expiresAt - Date.now() < 5 * 60_000
      ) {
        void this.restore();
      }
    }, 60_000);
    inject(DestroyRef).onDestroy(() => {
      for (const event of activity) this.document.removeEventListener(event, noteActivity);
      browser.clearInterval(timer);
    });
  }

  get token(): string | null {
    return Date.now() < this.expiresAt ? this.accessToken : null;
  }

  ensureSession(): boolean | Promise<boolean> {
    return this.token ? true : this.restore();
  }

  private restore(): Promise<boolean> {
    if (this.challengeId || this.ending) return Promise.resolve(false);
    return (this.restoring ??= this.restoreFromCookie().finally(() => {
      this.restoring = null;
    }));
  }

  private async restoreFromCookie(): Promise<boolean> {
    try {
      const result = await firstValueFrom(
        this.http
          .post<{
            accessToken: string;
            expiresIn: number;
            adminMfaAvailable: boolean;
            adminElevated: boolean;
          }>('/auth/local/browser-session/refresh', null, { headers: { 'X-MAKH-Session': '1' } })
          .pipe(timeout(5000)),
      );
      this.setAccessToken(result);
      this.adminMfaAvailable = result.adminMfaAvailable === true;
      this.adminElevated = result.adminElevated === true;
      return true;
    } catch (error) {
      if ((error as { status?: number } | null)?.status === 401) this.clear();
      return false;
    }
  }

  async endBrowserSession(): Promise<void> {
    this.ending = true;
    try {
      await this.restoring;
      await firstValueFrom(
        this.http
          .post('/auth/local/browser-session/logout', null, {
            headers: { 'X-MAKH-Session': '1' },
          })
          .pipe(timeout(5000)),
      );
      this.clear();
    } finally {
      this.ending = false;
    }
  }

  async begin(email: string, password: string): Promise<void> {
    if (this.restoring) await this.restoring;
    this.clear();
    const result = await firstValueFrom(
      this.http.post<{ challengeId: string; expiresIn: number }>('/auth/local/sign-in', {
        email,
        password,
      }),
    );
    this.setChallenge(result);
  }

  get codeSecondsRemaining(): number {
    return Math.max(0, Math.ceil((this.codeDeadline - Date.now()) / 1000));
  }

  async resend(): Promise<void> {
    if (!this.challengeId || this.codeSecondsRemaining > 0) throw new Error('Cannot resend code');
    const result = await firstValueFrom(
      this.http.post<{ challengeId: string; expiresIn: number }>('/auth/local/sign-in/resend', {
        challengeId: this.challengeId,
      }),
    );
    this.setChallenge(result);
  }

  private setChallenge(result: { challengeId: string; expiresIn: number }): void {
    if (
      !result?.challengeId ||
      !/^[a-f0-9-]{36}$/i.test(result.challengeId) ||
      result.expiresIn !== 300
    )
      throw new Error('Sign-in unavailable');
    this.challengeId = result.challengeId;
    this.codeDeadline = Date.now() + result.expiresIn * 1000;
  }

  async verify(code: string): Promise<void> {
    if (!this.challengeId || !/^[0-9]{6}$/.test(code))
      throw new Error('Invalid or expired challenge');
    const result = await firstValueFrom(
      this.http.post<{ accessToken: string; expiresIn: number }>('/auth/local/sign-in/verify', {
        challengeId: this.challengeId,
        code,
      }),
    );
    this.challengeId = null;
    this.codeDeadline = 0;
    if (typeof result?.accessToken !== 'string' || !result.accessToken || result.expiresIn !== 600)
      throw new Error('Sign-in unavailable');
    const session = await firstValueFrom(
      this.http.get<{
        accountId: string | null;
        accountMode: string | null;
        adminMfaAvailable?: boolean;
      }>('/auth/local/session', { headers: { Authorization: 'Bearer ' + result.accessToken } }),
    );
    this.adminMfaAvailable = session?.adminMfaAvailable === true;
    if (!this.adminMfaAvailable && (!session?.accountId || session.accountMode !== 'paper'))
      throw new Error('No active paper account');
    this.setAccessToken(result);
    this.lastActivity = Date.now();
  }

  async setupAuthenticator(): Promise<string> {
    const result = await firstValueFrom(
      this.http.post<{
        key: string;
        accessToken: string;
        expiresIn: number;
      }>('/auth/local/admin-mfa/setup', null),
    );
    if (!/^[A-Z2-7]{16,64}$/i.test(result?.key ?? '')) throw new Error('Invalid setup');
    this.setAccessToken(result);
    return result.key;
  }

  async verifyAuthenticator(code: string): Promise<void> {
    const result = await firstValueFrom(
      this.http.post<{ accessToken: string; expiresIn: number }>('/auth/local/admin-mfa/verify', {
        code,
      }),
    );
    this.setAccessToken(result);
    this.adminElevated = true;
  }

  private setAccessToken(result: { accessToken: string; expiresIn: number }): void {
    if (typeof result?.accessToken !== 'string' || !result.accessToken || result.expiresIn !== 600)
      throw new Error('Sign-in unavailable');
    this.accessToken = result.accessToken;
    this.expiresAt = Date.now() + result.expiresIn * 1000;
  }

  clear(): void {
    this.challengeId = null;
    this.codeDeadline = 0;
    this.accessToken = null;
    this.expiresAt = 0;
    this.lastActivity = 0;
    this.adminMfaAvailable = false;
    this.adminElevated = false;
  }
}

export const tradingReadInterceptor: HttpInterceptorFn = (request, next) => {
  if (!inject(HOSTED_TRADING_AUTH)) return next(request);
  const allowed =
    (request.method === 'POST' && request.url === '/api/v1/account/change-requests') ||
    (request.method === 'GET' &&
      (readApi.test(request.url) ||
        watchlistApi.test(request.url) ||
        paperOrdersApi.test(request.url) ||
        paperRiskApi.test(request.url))) ||
    (['PUT', 'DELETE'].includes(request.method) && watchlistSymbolApi.test(request.url)) ||
    (request.method === 'PUT' && paperRiskApi.test(request.url)) ||
    (request.method === 'POST' &&
      (paperOrdersApi.test(request.url) || paperCancelApi.test(request.url)));
  const authenticatorRoute =
    (request.method === 'GET' && request.url === '/auth/local/admin-mfa/status') ||
    (request.method === 'POST' && /^\/auth\/local\/admin-mfa\/(setup|verify)$/.test(request.url));
  const adminRoute =
    (request.method === 'GET' && adminReads.test(request.url)) ||
    (request.method === 'POST' && adminDecision.test(request.url)) ||
    (request.method === 'PUT' && adminProfile.test(request.url));
  if (!allowed && !authenticatorRoute && !adminRoute) return next(request);
  const session = inject(TradingSessionService);
  const send = () => {
    const token = adminRoute && !session.adminElevated ? null : session.token;
    return next(
      token ? request.clone({ setHeaders: { Authorization: 'Bearer ' + token } }) : request,
    );
  };
  return session.token || authenticatorRoute
    ? send()
    : from(Promise.resolve(session.ensureSession())).pipe(switchMap(send));
};
