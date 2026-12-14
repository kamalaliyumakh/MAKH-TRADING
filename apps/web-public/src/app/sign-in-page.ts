import { Component, isDevMode } from '@angular/core';

@Component({
  selector: 'makh-sign-in-page',
  template: `
    <section class="auth-handoff" aria-labelledby="demo-heading">
      <p class="demo-label">MAKH Trading demo</p>
      <h1 id="demo-heading">Continue to the MAKH portal</h1>
      <p class="intro">Explore the scanner, risk controls, and reports with sample data.</p>
      <div class="actions">
        <a class="primary-link" [href]="portalBase + '/login'">Sign in to the demo</a>
        <a class="secondary-link" [href]="portalBase + '/enroll'">Set up an approved account</a>
      </div>
      <aside class="disclosure" aria-label="Demo account limitations">
        <strong>Temporary browser account</strong>
        <p>
          Use fictional details and a unique demo password. Your demo account is stored in this
          browser tab, not on our server. The demo does not place trades or open brokerage accounts.
        </p>
      </aside>
    </section>
  `,
  styles: [
    `
      :host {
        display: block;
        padding: clamp(2rem, 7vw, 5rem) 1rem;
      }
      .auth-handoff {
        box-sizing: border-box;
        width: min(100%, 46rem);
        margin-inline: auto;
        padding: clamp(1.25rem, 5vw, 3rem);
        border: 1px solid #33465a;
        border-radius: 1rem;
        background: #101d2a;
        color: #f2f6fc;
      }
      .demo-label {
        margin: 0 0 0.75rem;
        color: #ffb380;
        font-weight: 750;
      }
      h1 {
        margin: 0;
        font-size: clamp(1.75rem, 4vw, 2.75rem);
        line-height: 1.12;
        color: inherit;
      }
      .intro {
        margin: 1rem 0 0;
        color: #c5d2e0;
      }
      .actions {
        display: flex;
        flex-wrap: wrap;
        gap: 0.8rem;
        margin: 1.5rem 0;
      }
      .actions a {
        display: inline-flex;
        align-items: center;
        justify-content: center;
        min-height: 44px;
        padding: 0.75rem 1rem;
        border: 1px solid transparent;
        border-radius: 0.5rem;
        font-weight: 750;
        text-align: center;
        text-decoration: none;
      }
      .actions .primary-link {
        color: #121b26;
        background: #ff9a55;
      }
      .actions .secondary-link {
        color: #f2f6fc;
        border-color: #698199;
      }
      .actions .primary-link:hover {
        background: #ffb380;
      }
      .actions .secondary-link:hover {
        background: #25394d;
      }
      .actions a:focus-visible {
        outline: 2px solid #ffb380;
        outline-offset: 3px;
      }
      .disclosure {
        padding: 1rem;
        border-left: 0.2rem solid #ff9a55;
        border-radius: 0.35rem;
        background: #1c2a39;
      }
      .disclosure p {
        margin: 0.35rem 0 0;
        color: #c5d2e0;
      }
      @media (max-width: 30rem) {
        .actions {
          display: grid;
        }
      }
    `,
  ],
})
export class SignInPage {
  readonly portalBase = isDevMode() ? 'http://127.0.0.1:4200' : '/portal';
}
