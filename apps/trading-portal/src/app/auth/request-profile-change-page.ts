import { HttpClient } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';

@Component({
  template: `
    <section>
      <h1>Request a paper profile change</h1>
      <p>
        An admin can apply only the specific change you request. This does not grant live trading or
        admin access.
      </p>
      <label
        >Requested paper profile
        <select #profile>
          <option value="research">Research</option>
          <option value="paper">Paper trading</option>
          <option value="risk">Risk controls</option>
        </select>
      </label>
      <button type="button" [disabled]="busy()" (click)="submit(profile.value)">
        Send change request
      </button>
      @if (message()) {
        <p role="status">{{ message() }}</p>
      }
    </section>
  `,
})
export class RequestProfileChangePage {
  private readonly http = inject(HttpClient);
  protected readonly busy = signal(false);
  protected readonly message = signal('');
  protected submit(accountType: string): void {
    if (this.busy()) return;
    this.busy.set(true);
    this.http.post('/api/v1/account/change-requests', { accountType }).subscribe({
      next: () => {
        this.message.set('Your change request was sent.');
        this.busy.set(false);
      },
      error: () => {
        this.message.set(
          'The request was not sent. Your account may already have a pending request.',
        );
        this.busy.set(false);
      },
    });
  }
}
