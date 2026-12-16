import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { TradingSessionService } from './trading-session.service';

@Component({
  imports: [FormsModule, RouterLink],
  styleUrl: './auth-page.scss',
  template: `
    <article class="auth-card">
      <h1>Reset your Trading password</h1>
      @if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      }
      @if (!challenge()) {
        <p>Enter the email you verified when you set up your Trading account.</p>
        <form (ngSubmit)="request()">
          <label
            >Email
            <input name="email" type="email" autocomplete="email" [(ngModel)]="email" required
          /></label>
          <button type="submit" [disabled]="busy()">Send reset code</button>
        </form>
      } @else {
        <p role="status">
          If this email is eligible, a six-digit reset code was sent. It expires in five minutes.
        </p>
        <form (ngSubmit)="complete()">
          <label
            >Reset code
            <input
              name="code"
              inputmode="numeric"
              autocomplete="one-time-code"
              pattern="[0-9]{6}"
              maxlength="6"
              [(ngModel)]="code"
              required
          /></label>
          <label
            >New password
            <input
              name="password"
              type="password"
              autocomplete="new-password"
              minlength="8"
              maxlength="128"
              [(ngModel)]="password"
              required
          /></label>
          <label
            >Confirm new password
            <input
              name="confirm"
              type="password"
              autocomplete="new-password"
              maxlength="128"
              [(ngModel)]="confirmation"
              required
          /></label>
          <p>
            Use at least eight characters, including an uppercase letter, a lowercase letter, a
            number, and a symbol.
          </p>
          <button type="submit" [disabled]="busy()">Set new password</button>
        </form>
      }
      <p class="secondary"><a routerLink="/login">Back to sign in</a></p>
    </article>
  `,
})
export class PasswordRecoveryPage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly session = inject(TradingSessionService);
  protected readonly challenge = signal('');
  protected readonly error = signal('');
  protected readonly busy = signal(false);
  protected email = '';
  protected code = '';
  protected password = '';
  protected confirmation = '';

  protected async request(): Promise<void> {
    if (this.busy() || !this.email.trim()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const result = await firstValueFrom(
        this.http.post<{ challengeId: string }>('/auth/local/password-reset', {
          email: this.email.trim(),
        }),
      );
      if (!/^[0-9a-f-]{36}$/i.test(result?.challengeId ?? '')) throw new Error();
      this.challenge.set(result.challengeId);
    } catch {
      this.error.set('Password recovery could not start. Wait a minute and try again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async complete(): Promise<void> {
    if (this.busy()) return;
    if (
      !/^[0-9]{6}$/.test(this.code) ||
      this.password !== this.confirmation ||
      this.password.length < 8 ||
      !/[A-Z]/.test(this.password) ||
      !/[a-z]/.test(this.password) ||
      !/[0-9]/.test(this.password) ||
      !/[^a-zA-Z0-9]/.test(this.password)
    ) {
      this.error.set('Enter a six-digit code and matching passwords that meet the requirements.');
      return;
    }
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post('/auth/local/password-reset/complete', {
          challengeId: this.challenge(),
          code: this.code,
          password: this.password,
        }),
      );
      this.session.clear();
      await this.router.navigate(['/login'], { queryParams: { reset: 'true' } });
    } catch {
      this.error.set('The password was not changed. Check the code or request a fresh one.');
    } finally {
      this.password = '';
      this.confirmation = '';
      this.busy.set(false);
    }
  }
}
