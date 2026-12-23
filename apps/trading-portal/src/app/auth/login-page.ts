import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { LocalUatAuthService } from './local-uat-auth.service';
import { HOSTED_TRADING_AUTH, TradingSessionService } from './trading-session.service';

@Component({
  selector: 'makh-login-page',
  imports: [FormsModule, RouterLink],
  template: `
    <article class="auth-card">
      <div class="brand-lockup">
        <img src="/makh-trading-logo.png" alt="" /><span
          ><strong>MAKH</strong><small>TRADING</small></span
        >
      </div>
      <h1>Welcome back</h1>
      <p class="lede">
        {{ hosted ? 'Sign in to your Trading account.' : 'Sign in to the local test portal.' }}
      </p>
      @if (!hosted) {
        <p class="boundary">
          <strong>Local testing only:</strong> this account is stored in this browser tab.
        </p>
      }
      @if (verified()) {
        <p role="status">Email verified. Sign in to continue.</p>
      }
      @if (reset()) {
        <p role="status">Password reset. Sign in with the new password.</p>
      }
      @if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      }
      <form (ngSubmit)="submit()">
        <label
          >Email <input name="email" [(ngModel)]="email" type="email" autocomplete="email" required
        /></label>
        <label
          >Password
          <input
            name="password"
            [(ngModel)]="password"
            type="password"
            autocomplete="current-password"
            required
        /></label>
        <button type="submit" [disabled]="busy()">Sign in</button>
      </form>
      <p class="secondary">
        <a [routerLink]="hosted ? '/recover-password' : '/forgot-password'">Forgot password?</a>
      </p>
      @if (hosted) {
        <p class="secondary">Need an account? <a href="/signup">Sign up</a></p>
      } @else {
        <p class="secondary">Need an account? <a routerLink="/register">Register for UAT</a></p>
      }
    </article>
  `,
  styleUrl: './auth-page.scss',
})
export class LoginPage {
  protected readonly hosted = inject(HOSTED_TRADING_AUTH);
  private readonly trading = this.hosted ? inject(TradingSessionService) : null;
  private readonly auth = inject(LocalUatAuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected email = '';
  protected password = '';
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected readonly verified = signal(
    this.route.snapshot.queryParamMap.get('verified') === 'true',
  );
  protected readonly reset = signal(this.route.snapshot.queryParamMap.get('reset') === 'true');

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      if (this.trading) await this.trading.begin(this.email, this.password);
      else if (!(await this.auth.login(this.email, this.password)))
        throw new Error('Sign-in failed');
      const candidate = this.route.snapshot.queryParamMap.get('returnUrl');
      const returnUrl = candidate?.startsWith('/app') ? candidate : '/app';
      await this.router.navigate(['/two-factor'], {
        queryParams: this.hosted
          ? { returnUrl }
          : { email: this.email.trim().toLowerCase(), returnUrl },
      });
    } catch (failure) {
      const status = (failure as { status?: number } | null)?.status;
      this.error.set(
        status === 401
          ? 'Sign-in failed. Check your email and password and try again.'
          : status === 503
            ? 'We could not send a sign-in code right now. Please try again shortly.'
            : 'Sign-in could not be started. Check your details and try again.',
      );
    } finally {
      this.password = '';
      this.busy.set(false);
    }
  }
}
