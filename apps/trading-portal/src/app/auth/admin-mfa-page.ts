import { HttpClient } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { TradingSessionService } from './trading-session.service';

@Component({
  imports: [FormsModule, RouterLink],
  styleUrl: './auth-page.scss',
  template: `
    <article class="auth-card">
      <h1>Administrator verification</h1>
      <p>Use a code from your authenticator app. This is separate from the code sent by email.</p>
      @if (error()) {
        <p class="error" role="alert">{{ error() }}</p>
      }
      @if (enrolled() === false && !key()) {
        <button type="button" [disabled]="busy()" (click)="setup()">Set up authenticator</button>
      }
      @if (key()) {
        <p>
          Add a time-based account named MAKH Trading to your authenticator app. Enter this setup
          key there. Keep the key private.
        </p>
        <p>
          <code>{{ key() }}</code>
        </p>
      }
      @if (enrolled() || key()) {
        <form (ngSubmit)="verify()">
          <label
            >Authenticator code
            <input
              name="code"
              [(ngModel)]="code"
              maxlength="6"
              inputmode="numeric"
              autocomplete="one-time-code"
              pattern="[0-9]{6}"
              required
            />
          </label>
          <button type="submit" [disabled]="busy()">Verify administrator sign-in</button>
        </form>
      }
      <p class="secondary">
        <a routerLink="/login" (click)="clear()">Cancel and return to sign in</a>
      </p>
    </article>
  `,
})
export class AdminMfaPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly trading = inject(TradingSessionService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  protected enrolled = signal<boolean | null>(null);
  protected key = signal('');
  protected busy = signal(false);
  protected error = signal('');
  protected code = '';

  ngOnInit(): void {
    void this.load();
  }

  private async load(): Promise<void> {
    this.busy.set(true);
    try {
      const status = await firstValueFrom(
        this.http.get<{ enrolled: boolean }>('/auth/local/admin-mfa/status'),
      );
      this.enrolled.set(status.enrolled === true);
    } catch {
      this.error.set('Administrator verification is unavailable. Start sign-in again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async setup(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      this.key.set(await this.trading.setupAuthenticator());
    } catch {
      this.error.set('Authenticator setup is unavailable. Start sign-in again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async verify(): Promise<void> {
    if (this.busy() || !/^[0-9]{6}$/.test(this.code)) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await this.trading.verifyAuthenticator(this.code);
      this.key.set('');
      const next = this.route.snapshot.queryParamMap.get('returnUrl');
      await this.router.navigateByUrl(next === '/app' || next?.startsWith('/app/') ? next : '/app');
    } catch {
      this.error.set('The code was not accepted. Use a new code from your authenticator app.');
    } finally {
      this.code = '';
      this.busy.set(false);
    }
  }

  protected clear(): void {
    this.key.set('');
    this.trading.clear();
  }
}
