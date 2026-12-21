import { HttpClient } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { HOSTED_TRADING_AUTH } from '../auth/trading-session.service';

interface UserRow {
  id: string;
  email: string;
  displayName: string;
  requestCreated: boolean;
  disabledAt: string | null;
  roles: string[];
  pending: { id: string; accountType: string } | null;
}

@Component({
  imports: [FormsModule],
  template: `
    <section>
      <h1>Users &amp; Roles</h1>
      <p>
        Manage paper profiles only. Request-created users must first request the exact profile
        change themselves.
      </p>
      @if (message()) {
        <p role="status">{{ message() }}</p>
      }
      @for (row of rows(); track row.id) {
        <article>
          <h2>{{ row.displayName }}</h2>
          <p>{{ row.email }} · {{ row.roles.join(', ') || 'No assigned roles' }}</p>
          @if (row.disabledAt) {
            <p>Disabled</p>
          } @else if (row.requestCreated) {
            @if (row.pending; as change) {
              <p>Requested paper profile: {{ change.accountType }}</p>
              <button
                type="button"
                [disabled]="busy()"
                (click)="save(row, change.accountType, change.id)"
              >
                Apply requested profile
              </button>
            } @else {
              <p>No user-authorized change pending.</p>
            }
          } @else {
            <label
              >Paper profile
              <select #profile>
                <option value="research">Research</option>
                <option value="paper">Paper trading</option>
                <option value="risk">Risk controls</option>
              </select>
            </label>
            <button type="button" [disabled]="busy()" (click)="save(row, profile.value)">
              Change paper profile
            </button>
          }
        </article>
      }
      <button type="button" [disabled]="busy() || offset() === 0" (click)="load(offset() - 50)">
        Previous
      </button>
      <button type="button" [disabled]="busy() || rows().length < 50" (click)="load(offset() + 50)">
        Next
      </button>
    </section>
  `,
})
export class UsersRolesPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly hosted = inject(HOSTED_TRADING_AUTH);
  protected readonly rows = signal<UserRow[]>([]);
  protected readonly message = signal('');
  protected readonly busy = signal(false);
  protected readonly offset = signal(0);

  ngOnInit(): void {
    void this.load(0);
  }

  protected async load(offset: number): Promise<void> {
    this.busy.set(true);
    try {
      this.rows.set(
        await firstValueFrom(
          this.http.get<UserRow[]>('/api/v1/administration/users', { params: { offset } }),
        ),
      );
      this.offset.set(offset);
    } catch {
      this.message.set('Users & Roles is unavailable for this admin session.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async save(row: UserRow, accountType: string, requestId?: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.message.set('');
    try {
      const headers: Record<string, string> = this.hosted
        ? {}
        : {
            'X-CSRF-TOKEN': (await firstValueFrom(this.http.get<{ token: string }>('/auth/csrf')))
              .token,
          };
      await firstValueFrom(
        this.http.put(
          `/api/v1/administration/users/${row.id}/paper-profile`,
          { accountType, requestId },
          { headers },
        ),
      );
      this.message.set('Paper profile updated.');
      await this.load(this.offset());
    } catch {
      this.message.set('Profile not changed. Check permissions and the pending user request.');
    } finally {
      this.busy.set(false);
    }
  }
}
