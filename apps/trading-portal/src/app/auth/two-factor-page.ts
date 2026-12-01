import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { LocalUatAuthService } from './local-uat-auth.service';
import { HOSTED_TRADING_AUTH, TradingSessionService } from './trading-session.service';

@Component({
  selector: 'makh-two-factor-page',
  imports: [FormsModule, RouterLink],
  template: `
    <article class="auth-card">
      <div class="brand-lockup">
        <img src="/makh-trading-logo.png" alt="" /><span
          ><strong>MAKH</strong><small>TRADING</small></span
        >
      </div>
      <h1>Two-factor authentication</h1>
      @if (hosted) {
        <p class="lede">Enter the six-digit code sent to your email if sign-in is available.</p>
      } @else {
        <p class="lede">Enter the six-digit challenge for {{ email }}.</p>
        <p class="boundary">
          <strong>Local UAT MFA code:</strong> {{ testCode() || 'No active challenge' }}. This
          five-minute code is displayed only because no authenticator provider is connected.
        </p>
      }
      @if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      }
      <form (ngSubmit)="submit()">
        <label
          >Authentication code
          <input
            name="code"
            [(ngModel)]="code"
            inputmode="numeric"
            autocomplete="one-time-code"
            maxlength="6"
            required
        /></label>
        <button type="submit" [disabled]="busy()">Verify and continue</button>
      </form>
      <p class="secondary"><a routerLink="/login">Cancel and return to sign in</a></p>
    </article>
  `,
  styleUrl: './auth-page.scss',
})
export class TwoFactorPage {
  protected readonly hosted = inject(HOSTED_TRADING_AUTH);
  private readonly trading = this.hosted ? inject(TradingSessionService) : null;
  private readonly auth = inject(LocalUatAuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected readonly email = this.route.snapshot.queryParamMap.get('email') ?? '';
  protected readonly testCode = signal(this.hosted ? '' : this.auth.pendingMfaCode(this.email));
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected code = '';

  protected async submit(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      if (this.trading) await this.trading.verify(this.code);
      else if (!this.auth.verifyMfa(this.email, this.code)) throw new Error('Invalid code');
      const candidate = this.route.snapshot.queryParamMap.get('returnUrl');
      await this.router.navigateByUrl(candidate?.startsWith('/app') ? candidate : '/app');
    } catch {
      this.error.set('Sign-in could not be completed. Check your code or start again.');
    } finally {
      this.code = '';
      this.busy.set(false);
    }
  }
}
