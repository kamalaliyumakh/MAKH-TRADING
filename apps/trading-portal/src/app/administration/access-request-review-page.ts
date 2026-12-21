import { DatePipe } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import { Component, OnInit, inject, signal } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { catchError, firstValueFrom, map, of } from 'rxjs';
import { HOSTED_TRADING_AUTH } from '../auth/trading-session.service';

const queueUrl = '/api/v1/administration/access-requests';
const statuses = ['Pending', 'Approved', 'Declined'] as const;
type Status = (typeof statuses)[number];
type Decision = Exclude<Status, 'Pending'>;

interface RequestRow {
  readonly id: string;
  readonly name: string;
  readonly email: string;
  readonly country: string;
  readonly intendedUse: string;
  readonly submittedAt: string;
  readonly reviewedAt: string | null;
  readonly emailVerified?: boolean;
  readonly approvalNoticePending: boolean;
  readonly approvalNoticeAttempts: number;
  readonly approvalNoticeSentAt: string | null;
}

export const accessRequestReviewGuard: CanActivateFn = () => {
  const router = inject(Router);
  return inject(HttpClient)
    .get(queueUrl + '/permission', { observe: 'response', responseType: 'text' })
    .pipe(
      map((response) => (response.status === 204 ? true : router.createUrlTree(['/app']))),
      catchError(() => of(router.createUrlTree(['/app']))),
    );
};

@Component({
  selector: 'makh-access-request-review',
  imports: [DatePipe],
  template: `
    <section aria-labelledby="review-requests-heading">
      <h1 id="review-requests-heading">Access requests</h1>
      <p>Review requests for platform access. Approval never grants trading privileges.</p>
      <div class="controls" role="group" aria-label="Filter by request status">
        @for (status of statuses; track status) {
          <button
            type="button"
            [attr.aria-pressed]="filter() === status"
            [disabled]="busy()"
            (click)="load(status)"
          >
            {{ status }}
          </button>
        }
      </div>
      @if (busy()) {
        <p role="status">Working…</p>
      }
      @if (error()) {
        <p role="alert">{{ error() }}</p>
      }
      @if (!busy() && !error() && !rows().length) {
        <p>No {{ filter().toLowerCase() }} requests on this page.</p>
      }
      @for (row of rows(); track row.id) {
        <article>
          <h2>{{ row.name }}</h2>
          <p>{{ row.email }} · {{ row.country }} · {{ purposeLabel(row.intendedUse) }}</p>
          @if (row.emailVerified) {
            <p>Email verified · Read-only access</p>
          }
          <p>Submitted {{ row.submittedAt | date: 'medium' : 'UTC' }} UTC</p>
          @if (row.reviewedAt) {
            <p>Reviewed {{ row.reviewedAt | date: 'medium' : 'UTC' }} UTC</p>
          }
          @if (row.approvalNoticeSentAt) {
            <p>Approval email accepted by the mail provider</p>
          } @else if (row.approvalNoticePending && row.approvalNoticeAttempts >= 5) {
            <p>Approval email failed after five attempts. Check delivery configuration.</p>
          } @else if (row.approvalNoticePending) {
            <p>Approval email pending</p>
          }
          @if (filter() === 'Pending') {
            @if (selection()?.id === row.id) {
              <p>{{ selection()?.status === 'Approved' ? 'Approve' : 'Decline' }} this request?</p>
              <div class="controls">
                <button type="button" [disabled]="busy()" (click)="confirm()">
                  Confirm decision
                </button>
                <button type="button" [disabled]="busy()" (click)="selection.set(null)">
                  Cancel
                </button>
              </div>
            } @else {
              <div class="controls">
                <button
                  type="button"
                  [disabled]="busy()"
                  (click)="selection.set({ id: row.id, status: 'Approved' })"
                >
                  Approve
                </button>
                <button
                  type="button"
                  [disabled]="busy()"
                  (click)="selection.set({ id: row.id, status: 'Declined' })"
                >
                  Decline
                </button>
              </div>
            }
          }
        </article>
      }
      <div class="controls" aria-label="Pagination">
        <button
          type="button"
          [disabled]="busy() || offset() === 0"
          (click)="load(filter(), offset() - 50)"
        >
          Previous
        </button>
        <button
          type="button"
          [disabled]="busy() || rows().length < 50 || offset() >= 10000"
          (click)="load(filter(), offset() + 50)"
        >
          Next
        </button>
      </div>
    </section>
  `,
  styles: [
    `
      .controls {
        display: flex;
        flex-wrap: wrap;
        gap: 0.5rem;
        margin-block: 0.75rem;
      }
      button {
        min-height: 44px;
        padding: 0.5rem 0.75rem;
        cursor: pointer;
      }
      button[aria-pressed='true'] {
        outline: 2px solid currentColor;
        outline-offset: 2px;
      }
      article {
        padding: 1rem;
        margin-block: 0.75rem;
        border: 1px solid #66788a;
        border-radius: 0.5rem;
        overflow-wrap: anywhere;
      }
      h2 {
        margin: 0;
        font-size: 1.1rem;
      }
    `,
  ],
})
export class AccessRequestReviewPage implements OnInit {
  private readonly http = inject(HttpClient);
  private readonly hosted = inject(HOSTED_TRADING_AUTH);
  protected readonly statuses = statuses;
  protected readonly filter = signal<Status>('Pending');
  protected readonly offset = signal(0);
  protected readonly rows = signal<readonly RequestRow[]>([]);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly selection = signal<{ id: string; status: Decision } | null>(null);

  ngOnInit(): void {
    void this.load('Pending');
  }

  protected async load(status: Status, offset = 0): Promise<void> {
    this.filter.set(status);
    this.offset.set(offset);
    this.rows.set([]);
    this.selection.set(null);
    this.error.set('');
    this.busy.set(true);
    try {
      const rows = await firstValueFrom(
        this.http.get<RequestRow[]>(queueUrl + '/', {
          params: { status, offset },
        }),
      );
      if (!Array.isArray(rows)) throw new Error('Invalid review response');
      this.rows.set(rows);
    } catch {
      this.error.set('The review queue is unavailable. Check administrator access and try again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected async confirm(): Promise<void> {
    const decision = this.selection();
    if (!decision || this.busy()) return;
    this.busy.set(true);
    this.error.set('');
    try {
      const headers: Record<string, string> = this.hosted
        ? {}
        : {
            'X-CSRF-TOKEN': (await firstValueFrom(this.http.get<{ token: string }>('/auth/csrf')))
              .token,
          };
      await firstValueFrom(
        this.http.post(
          queueUrl + '/' + encodeURIComponent(decision.id) + '/decision',
          { status: decision.status },
          { headers },
        ),
      );
      await this.load(this.filter(), this.offset());
    } catch {
      this.rows.set([]);
      this.selection.set(null);
      this.error.set('The decision was not confirmed. Reload the queue before trying again.');
    } finally {
      this.busy.set(false);
    }
  }

  protected purposeLabel(value: string): string {
    return (
      (
        {
          research: 'Research and watchlists',
          paper: 'Paper-trading evaluation',
          risk: 'Risk controls and trade review',
        } as Record<string, string>
      )[value] ?? 'Not specified'
    );
  }
}
