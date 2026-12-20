import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute } from '@angular/router';
import { firstValueFrom } from 'rxjs';

interface SimulatedOrder {
  id: string;
  symbol: string;
  side: string;
  quantity: number;
  limitPrice: number;
  canceledAt: string | null;
}
interface PaperRules {
  maxQuantity: number;
  maxOrderNotional: number;
  maxOpenNotional: number;
  maxOpenOrders: number;
}

@Component({
  imports: [FormsModule],
  template: `
    <section>
      <h1>{{ isRisk ? 'Paper account risk rules' : 'Simulated orders' }}</h1>
      <p>
        Paper only. These controls do not connect to a broker, fill an order, or trade real money.
      </p>
      @if (error()) {
        <p role="alert">{{ error() }}</p>
      }
      @if (notice()) {
        <p role="status">{{ notice() }}</p>
      }
      @if (available() && isRisk) {
        <form (ngSubmit)="saveRules()">
          <label
            >Maximum shares per order
            <input
              name="maxQuantity"
              type="number"
              min="1"
              max="10000"
              required
              [(ngModel)]="rules.maxQuantity"
          /></label>
          <label
            >Maximum order value ($)
            <input
              name="maxOrderNotional"
              type="number"
              min="1"
              max="25000"
              step="0.01"
              required
              [(ngModel)]="rules.maxOrderNotional"
          /></label>
          <label
            >Maximum combined open order value ($)
            <input
              name="maxOpenNotional"
              type="number"
              min="1"
              max="100000"
              step="0.01"
              required
              [(ngModel)]="rules.maxOpenNotional"
          /></label>
          <label
            >Maximum open orders
            <input
              name="maxOpenOrders"
              type="number"
              min="1"
              max="100"
              required
              [(ngModel)]="rules.maxOpenOrders"
          /></label>
          <button type="submit" [disabled]="busy()">Save paper risk rules</button>
        </form>
      } @else if (available()) {
        <form (ngSubmit)="place()">
          <label>Symbol <input name="symbol" maxlength="12" required [(ngModel)]="symbol" /></label>
          <label
            >Side
            <select name="side" [(ngModel)]="side">
              <option>Buy</option>
              <option>Sell</option>
            </select></label
          >
          <label
            >Shares
            <input
              name="quantity"
              type="number"
              min="1"
              max="10000"
              step="1"
              required
              [(ngModel)]="quantity"
          /></label>
          <label
            >Limit price ($)
            <input
              name="limitPrice"
              type="number"
              min="0.0001"
              max="25000"
              step="0.0001"
              required
              [(ngModel)]="limitPrice"
          /></label>
          <button type="submit" [disabled]="busy()">Place simulated limit order</button>
        </form>
        <ul>
          @for (order of orders(); track order.id) {
            <li>
              {{ order.symbol }} · {{ order.side }} · {{ order.quantity }} ×
              {{ order.limitPrice }} USD
              @if (order.canceledAt) {
                · Canceled
              } @else {
                · Open
                <button type="button" [disabled]="busy()" (click)="cancel(order.id)">
                  Cancel simulated order
                </button>
              }
            </li>
          } @empty {
            <li>No simulated orders.</li>
          }
        </ul>
      }
    </section>
  `,
})
export class PaperWorkspacePage implements OnInit {
  private readonly http = inject(HttpClient);
  protected readonly isRisk = inject(ActivatedRoute).snapshot.data['paperRisk'] === true;
  private path = '';
  private orderKey: { id: string; signature: string } | null = null;
  protected readonly busy = signal(false);
  protected readonly available = signal(false);
  protected readonly error = signal('');
  protected readonly notice = signal('');
  protected readonly orders = signal<SimulatedOrder[]>([]);
  protected rules: PaperRules = {
    maxQuantity: 1,
    maxOrderNotional: 1,
    maxOpenNotional: 1,
    maxOpenOrders: 1,
  };
  protected symbol = '';
  protected side = 'Buy';
  protected quantity = 1;
  protected limitPrice = 1;

  ngOnInit(): void {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      const session = await firstValueFrom(
        this.http.get<{ accountId: string; accountMode: string }>('/api/v1/session'),
      );
      if (session.accountMode !== 'paper' || !/^[a-f0-9-]{36}$/i.test(session.accountId))
        throw new Error();
      this.path = `/api/v1/paper/accounts/${session.accountId}/${this.isRisk ? 'risk-rules' : 'simulated-orders'}`;
      if (this.isRisk) this.rules = await firstValueFrom(this.http.get<PaperRules>(this.path));
      else await this.refreshOrders();
      this.available.set(true);
    } catch {
      this.error.set('These paper controls are not available to your account.');
    }
  }

  protected saveRules(): Promise<void> {
    return this.change(async () => {
      this.rules = await firstValueFrom(this.http.put<PaperRules>(this.path, this.rules));
      this.notice.set('Paper risk rules saved.');
    });
  }

  protected place(): Promise<void> {
    return this.change(async () => {
      const order = {
        symbol: this.symbol.trim().toUpperCase(),
        side: this.side,
        quantity: this.quantity,
        limitPrice: this.limitPrice,
      };
      const signature = JSON.stringify(order);
      if (this.orderKey?.signature !== signature)
        this.orderKey = { signature, id: crypto.randomUUID() };
      await firstValueFrom(this.http.post(this.path, { id: this.orderKey.id, ...order }));
      await this.refreshOrders();
      this.orderKey = null;
      this.notice.set('Simulated order placed. No broker order was sent.');
    });
  }

  protected cancel(id: string): Promise<void> {
    return this.change(async () => {
      await firstValueFrom(this.http.post(`${this.path}/${encodeURIComponent(id)}/cancel`, null));
      await this.refreshOrders();
      this.notice.set('Simulated order canceled.');
    });
  }

  private async change(action: () => Promise<void>): Promise<void> {
    if (!this.available() || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await action();
    } catch (error) {
      this.error.set(
        error instanceof HttpErrorResponse && error.status === 409
          ? 'The action conflicts with your current paper order or risk limits.'
          : 'The paper action could not be completed.',
      );
    } finally {
      this.busy.set(false);
    }
  }

  private async refreshOrders(): Promise<void> {
    this.orders.set(await firstValueFrom(this.http.get<SimulatedOrder[]>(this.path)));
  }
}
