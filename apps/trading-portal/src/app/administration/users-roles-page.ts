import { HttpClient } from '@angular/common/http';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { firstValueFrom } from 'rxjs';
import { HOSTED_TRADING_AUTH } from '../auth/trading-session.service';

interface UserRow {
  id: string;
  email: string;
  emailConfirmed: boolean;
  displayName: string;
  requestCreated: boolean;
  disabledAt: string | null;
  roles: string[];
  pending: { id: string; accountType: string } | null;
}

@Component({
  imports: [FormsModule],
  templateUrl: './users-roles-page.html',
  styleUrl: './users-roles-page.scss',
})
export class UsersRolesPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly hosted = inject(HOSTED_TRADING_AUTH);
  protected readonly rows = signal<UserRow[]>([]);
  protected readonly message = signal('');
  protected readonly busy = signal(false);
  protected readonly offset = signal(0);
  protected readonly loadFailed = signal(false);
  protected readonly filter = signal('');
  protected readonly visibleRows = computed(() => {
    const query = this.filter().trim().toLowerCase();
    return this.rows().filter((row) =>
      [row.displayName, row.email, ...row.roles].some((value) =>
        value?.toLowerCase().includes(query),
      ),
    );
  });

  ngOnInit(): void {
    void this.load(0);
  }

  protected async load(offset: number): Promise<void> {
    this.busy.set(true);
    this.loadFailed.set(false);
    try {
      this.rows.set(
        await firstValueFrom(
          this.http.get<UserRow[]>('/api/v1/administration/users', { params: { offset } }),
        ),
      );
      this.offset.set(offset);
    } catch {
      this.rows.set([]);
      this.loadFailed.set(true);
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
