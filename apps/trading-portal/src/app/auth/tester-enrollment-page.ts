import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';

@Component({
  imports: [FormsModule, RouterLink],
  styleUrl: './auth-page.scss',
  template: `
    <article class="auth-card">
      <h1>Set up your Trading account</h1>
      <p>Use the email address approved for paper trading access.</p>
      @if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      }
      @if (challenge()) {
        <p>If your address is eligible, check your inbox for a six-digit code.</p>
        <form (ngSubmit)="verify()">
          <label
            >Email code
            <input
              name="code"
              [(ngModel)]="code"
              required
              inputmode="numeric"
              autocomplete="one-time-code"
              pattern="[0-9]{6}"
          /></label>
          <button type="submit" [disabled]="busy()">Verify email</button>
        </form>
      } @else {
        <form (ngSubmit)="register()">
          <label>Name <input name="name" [(ngModel)]="name" required autocomplete="name" /></label>
          <label
            >Email
            <input name="email" [(ngModel)]="email" required type="email" autocomplete="email"
          /></label>
          <label
            >Password
            <input
              name="password"
              [(ngModel)]="password"
              required
              type="password"
              autocomplete="new-password"
          /></label>
          <button type="submit" [disabled]="busy()">Send verification code</button>
        </form>
      }
      <a routerLink="/login">Back to sign in</a>
    </article>
  `,
})
export class TesterEnrollmentPage {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  protected readonly challenge = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected name = '';
  protected email = '';
  protected password = '';
  protected code = '';

  protected async register(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const result = await firstValueFrom(
        this.http.post<{ challengeId: string }>('/auth/local/register', {
          name: this.name,
          email: this.email,
          password: this.password,
        }),
      );
      if (!/^[0-9a-f-]{36}$/i.test(result?.challengeId ?? '')) throw new Error();
      this.password = '';
      this.challenge.set(result.challengeId);
    } catch {
      this.error.set('Account setup could not start. Check the form and try again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async verify(): Promise<void> {
    if (this.busy() || !/^[0-9]{6}$/.test(this.code)) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post('/auth/local/verify-email', {
          challengeId: this.challenge(),
          code: this.code,
        }),
      );
      this.code = '';
      await this.router.navigate(['/login']);
    } catch {
      this.error.set('The code could not be verified. Check it and try again.');
    } finally {
      this.busy.set(false);
    }
  }
}
