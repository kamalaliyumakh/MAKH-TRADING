import { HttpClient } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';

@Component({
  imports: [FormsModule],
  template: `
    <section>
      <h1>My watchlist</h1>
      <p>Save symbols for research. Adding a symbol never opens an order.</p>
      @if (failure()) {
        <p role="alert">{{ failure() }}</p>
      }
      @if (busy()) {
        <p role="status">Working…</p>
      }
      @if (available()) {
        <form (ngSubmit)="add()">
          <label>Symbol <input name="symbol" [(ngModel)]="symbol" maxlength="12" required /></label>
          <button type="submit" [disabled]="busy()">Add symbol</button>
        </form>
        @if (!symbols().length) {
          <p>Your watchlist is empty.</p>
        }
        <ul>
          @for (item of symbols(); track item) {
            <li>
              {{ item }}
              <button
                type="button"
                [disabled]="busy()"
                [attr.aria-label]="'Remove ' + item"
                (click)="remove(item)"
              >
                Remove
              </button>
            </li>
          }
        </ul>
      }
    </section>
  `,
})
export class PersonalWatchlistPage implements OnInit {
  private readonly http = inject(HttpClient);
  private path = '';
  protected readonly symbols = signal<readonly string[]>([]);
  protected readonly busy = signal(false);
  protected readonly available = signal(false);
  protected readonly failure = signal('');
  protected symbol = '';

  ngOnInit(): void {
    void this.load();
  }

  private async load(): Promise<void> {
    this.busy.set(true);
    try {
      const session = await firstValueFrom(
        this.http.get<{ accountId: string; accountMode: string }>('/api/v1/session'),
      );
      if (session.accountMode !== 'paper' || !/^[a-f0-9-]{36}$/i.test(session.accountId))
        throw new Error();
      this.path = `/api/v1/paper/accounts/${session.accountId}/watchlist`;
      await this.refresh();
      this.available.set(true);
    } catch {
      this.failure.set('Your account does not have an available personal watchlist.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async add(): Promise<void> {
    const symbol = this.symbol.trim().toUpperCase();
    if (!/^[A-Z][A-Z0-9.-]{0,11}$/.test(symbol)) {
      this.failure.set('Enter a valid stock symbol.');
      return;
    }
    await this.update('PUT', symbol);
  }

  protected remove(symbol: string): Promise<void> {
    return this.update('DELETE', symbol);
  }

  private async update(method: 'PUT' | 'DELETE', symbol: string): Promise<void> {
    if (this.busy() || !this.available()) return;
    this.busy.set(true);
    this.failure.set('');
    try {
      await firstValueFrom(this.http.request(method, `${this.path}/${encodeURIComponent(symbol)}`));
      await this.refresh();
      if (method === 'PUT') this.symbol = '';
    } catch {
      this.failure.set('The watchlist could not be updated. Refresh and try again.');
    } finally {
      this.busy.set(false);
    }
  }

  private async refresh(): Promise<void> {
    this.symbols.set(await firstValueFrom(this.http.get<string[]>(this.path)));
  }
}
