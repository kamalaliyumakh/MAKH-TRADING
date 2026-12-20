import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';

@Component({
  imports: [RouterLink],
  styleUrl: './auth-page.scss',
  template: `
    <article class="auth-card">
      <h1>Verify your access request</h1>
      @if (confirmed()) {
        <p role="status">
          Email verified. Read-only paper access is approved while your request is reviewed.
        </p>
        <p>
          <a routerLink="/enroll">Set up a new account</a> or <a routerLink="/login">sign in</a>.
        </p>
      } @else {
        <p>Confirm that you requested access to MAKH Trading.</p>
        @if (error()) {
          <p class="error" role="alert">{{ error() }}</p>
        }
        <button type="button" [disabled]="busy() || !ticket" (click)="verify()">
          Verify my email
        </button>
        @if (!ticket) {
          <p>Open the verification link in your request email.</p>
        }
      }
    </article>
  `,
})
export class AccessConfirmPage {
  private readonly http = inject(HttpClient);
  protected readonly ticket = new URLSearchParams(
    inject(ActivatedRoute).snapshot.fragment ?? '',
  ).get('ticket');
  protected readonly confirmed = signal(false);
  protected readonly error = signal('');
  protected readonly busy = signal(false);

  protected async verify(): Promise<void> {
    if (!this.ticket || this.busy() || this.confirmed()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      await firstValueFrom(
        this.http.post('/api/v1/access-requests/verify', { ticket: this.ticket }),
      );
      this.confirmed.set(true);
    } catch {
      this.error.set('This link could not be verified. It may have expired or already been used.');
    } finally {
      this.busy.set(false);
    }
  }
}
