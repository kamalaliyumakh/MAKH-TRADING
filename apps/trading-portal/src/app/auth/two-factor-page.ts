import { Component, DestroyRef, computed, inject, signal } from '@angular/core';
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
        <p class="lede">Enter the six-digit code sent to your email.</p>
        @if (seconds() > 0) {
          <p>
            Code expires in <strong>{{ countdown() }}</strong
            >.
          </p>
        } @else {
          <p role="status">The code has expired or this sign-in is no longer active.</p>
          <button type="button" [disabled]="busy()" (click)="resend()">Send a new code</button>
        }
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
        <button type="submit" [disabled]="busy() || (hosted && seconds() === 0)">
          Verify and continue
        </button>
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
  protected readonly seconds = signal(this.trading?.codeSecondsRemaining ?? 0);
  protected readonly countdown = computed(
    () => `${Math.floor(this.seconds() / 60)}:${String(this.seconds() % 60).padStart(2, '0')}`,
  );
  protected code = '';

  constructor() {
    if (this.trading) {
      const timer = setInterval(
        () => this.seconds.set(this.trading?.codeSecondsRemaining ?? 0),
        250,
      );
      inject(DestroyRef).onDestroy(() => clearInterval(timer));
    }
  }

  protected async resend(): Promise<void> {
    if (!this.trading || this.busy() || this.seconds() > 0) return;
    this.busy.set(true);
    this.error.set('');
    this.code = '';
    try {
      await this.trading.resend();
      this.seconds.set(this.trading.codeSecondsRemaining);
    } catch {
      this.error.set('A new code could not be sent. Return to sign in and try again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async submit(): Promise<void> {
    if (this.busy() || (this.hosted && this.seconds() === 0)) return;
    this.busy.set(true);
    this.error.set('');
    try {
      if (this.trading) await this.trading.verify(this.code);
      else if (!this.auth.verifyMfa(this.email, this.code)) throw new Error('Invalid code');
      const candidate = this.route.snapshot.queryParamMap.get('returnUrl');
      if (this.trading?.adminMfaAvailable) {
        await this.router.navigate(['/admin-mfa'], {
          queryParams: { returnUrl: candidate?.startsWith('/app') ? candidate : '/app' },
        });
        return;
      }
      await this.router.navigateByUrl(candidate?.startsWith('/app') ? candidate : '/app');
    } catch {
      this.error.set('Sign-in could not be completed. Check your code or start again.');
    } finally {
      this.code = '';
      this.busy.set(false);
    }
  }
}
