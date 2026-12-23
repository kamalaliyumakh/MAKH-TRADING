import { Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { LocalUatAuthService } from './local-uat-auth.service';
import { HOSTED_TRADING_AUTH } from './trading-session.service';

@Component({
  selector: 'makh-account-settings',
  imports: [RouterLink],
  template: `
    <section aria-labelledby="account-heading">
      <h1 id="account-heading">Profile and settings</h1>
      @if (profile; as account) {
        <p>This local test account is temporary and belongs to this browser tab.</p>
        <dl>
          <dt>Name</dt>
          <dd>{{ account.name }}</dd>
          <dt>Email</dt>
          <dd>{{ account.email }}</dd>
        </dl>
        <h2>Password</h2>
        <p><a routerLink="/forgot-password">Reset local test password</a></p>
        <p>Local testing simulates password recovery and does not send email.</p>
      } @else {
        <p>Profile details and password changes aren’t available in this session.</p>
      }
      <h2>Email changes</h2>
      <p>Email changes require verification of the new address and aren’t available here yet.</p>
    </section>
  `,
  styles: [
    `
      dl {
        padding: 1rem;
        border: 1px solid #66788a;
        border-radius: 0.5rem;
      }
      dt {
        font-weight: 700;
      }
      dd {
        margin: 0.25rem 0 0.75rem;
        overflow-wrap: anywhere;
      }
    `,
  ],
})
export class AccountSettingsPage {
  readonly profile = inject(HOSTED_TRADING_AUTH) ? null : inject(LocalUatAuthService).profile();
}
