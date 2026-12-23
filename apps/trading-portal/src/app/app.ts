import { Component, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { LocalUatAuthService } from './auth/local-uat-auth.service';
import { HOSTED_TRADING_AUTH, TradingSessionService } from './auth/trading-session.service';
import { firstValueFrom, timeout } from 'rxjs';

@Component({
  selector: 'makh-root',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  private readonly router = inject(Router);
  private readonly http = inject(HttpClient, { optional: true });
  private readonly auth = inject(LocalUatAuthService);
  private readonly trading = inject(HOSTED_TRADING_AUTH) ? inject(TradingSessionService) : null;
  protected readonly authRoute = signal(true);
  protected readonly menuOpen = signal(false);
  protected readonly pageName = signal('Dashboard');
  protected readonly canReviewAccess = signal(false);
  protected readonly canManageUsers = signal(false);
  protected readonly signOutError = signal('');
  protected readonly signingOut = signal(false);
  private permissionCheck = 0;
  private serverSessionSeen = false;
  protected readonly sections = [
    {
      label: 'Workspace',
      links: [
        { label: 'Dashboard', path: '/app', icon: '◫' },
        { label: 'Scanner', path: '/app/scanner', icon: '⌁' },
        ...(this.trading ? [{ label: 'My watchlist', path: '/app/watchlist', icon: '☆' }] : []),
      ],
    },
    {
      label: 'Paper workspace',
      links: [
        ...(this.trading
          ? [
              { label: 'Simulated orders', path: '/app/simulated-orders', icon: '⇄' },
              { label: 'Paper risk rules', path: '/app/paper-risk-rules', icon: '◇' },
            ]
          : []),
      ],
    },
    {
      label: 'Trading & risk overview',
      links: [
        { label: 'Paper trading', path: '/app/trading', icon: '⇄' },
        { label: 'Risk controls', path: '/app/risk', icon: '◇' },
      ],
    },
    {
      label: 'Records',
      links: [
        { label: 'Trading journal', path: '/app/journal', icon: '▤' },
        { label: 'Reports', path: '/app/reports', icon: '⌗' },
      ],
    },
  ].filter((section) => section.links.length);

  constructor() {
    this.setRouteState(this.router.url);
    this.router.events.subscribe((event) => {
      if (event instanceof NavigationEnd) {
        this.menuOpen.set(false);
        this.setRouteState(event.urlAfterRedirects);
      }
    });
  }

  protected async logout(): Promise<void> {
    if (this.signingOut()) return;
    this.signingOut.set(true);
    this.signOutError.set('');
    try {
      if (this.serverSessionSeen && this.http) {
        const csrf = await firstValueFrom(
          this.http.get<{ token: string }>('/auth/csrf').pipe(timeout(5000)),
        );
        const response = await firstValueFrom(
          this.http
            .post('/auth/logout', null, {
              headers: { 'X-CSRF-TOKEN': csrf.token },
              observe: 'response',
              responseType: 'text',
            })
            .pipe(timeout(5000)),
        );
        if (response.status !== 204) throw new Error('Server sign-out was not confirmed');
      }
      this.permissionCheck++;
      this.serverSessionSeen = false;
      this.canReviewAccess.set(false);
      this.canManageUsers.set(false);
      if (this.trading) await this.trading.endBrowserSession();
      await this.auth.logout(this.router);
    } catch {
      this.signOutError.set('Sign-out could not be confirmed. Try again.');
    } finally {
      this.signingOut.set(false);
    }
  }

  protected skipToContent(event: Event): void {
    event.preventDefault();
    document.getElementById('portal-content')?.focus();
  }

  private setRouteState(url: string): void {
    const path = url.split(/[?#]/, 1)[0];
    const labels: Record<string, string> = {
      '/app/admin/users': 'Users & Roles',
      '/app/admin/access-requests': 'Access requests',
      '/app/settings': 'Profile',
      '/app/request-profile-change': 'Request access change',
    };
    this.pageName.set(
      labels[path] ??
        this.sections.flatMap((section) => section.links).find((link) => link.path === path)
          ?.label ??
        (path.startsWith('/app/symbols/') ? 'Symbol workspace' : 'Dashboard'),
    );
    this.authRoute.set(
      url.startsWith('/login') ||
        url.split(/[?#]/, 1)[0] === '/admin-mfa' ||
        url.split(/[?#]/, 1)[0] === '/enroll' ||
        url.split(/[?#]/, 1)[0] === '/access-confirm' ||
        url.startsWith('/register') ||
        url.startsWith('/verify-email') ||
        url.startsWith('/forgot-password') ||
        url.split(/[?#]/, 1)[0] === '/recover-password' ||
        url.startsWith('/reset-password') ||
        url.startsWith('/two-factor'),
    );
    void this.refreshAdminMenu();
  }

  private async refreshAdminMenu(): Promise<void> {
    const check = ++this.permissionCheck;
    if (this.authRoute() || !this.http) {
      this.canReviewAccess.set(false);
      this.canManageUsers.set(false);
      return;
    }
    const [allowed, manage] = await Promise.all([
      this.checkAdminPermission('/api/v1/administration/access-requests/permission'),
      this.trading?.adminElevated
        ? this.checkAdminPermission('/api/v1/administration/users/permission')
        : false,
    ]);
    if (check === this.permissionCheck) {
      this.serverSessionSeen ||= allowed && !this.trading;
      this.canReviewAccess.set(allowed);
      this.canManageUsers.set(manage);
    }
  }

  private async checkAdminPermission(url: string): Promise<boolean> {
    if (!this.http) return false;
    try {
      const response = await firstValueFrom(
        this.http
          .get(url, {
            observe: 'response',
            responseType: 'text',
          })
          .pipe(timeout(5000)),
      );
      return response.status === 204;
    } catch {
      return false;
    }
  }
}
