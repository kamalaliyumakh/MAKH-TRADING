# MAKH Trading — Authenticated Portal Smoke UAT

Test date: 24 August 2026  
Environment: Local Angular trading portal on port 4200  
Prerequisite: Browser-session UAT registration, email verification, password authentication and MFA completed

## Executive result

**PASS — all primary authenticated portal routes render after MFA.**

The test used a fresh UAT identity and exercised the complete registration → email verification → password → MFA sequence before visiting each portal destination. No route returned to login while the valid 30-minute session was active, and no protected route was exposed before authentication.

## Route results

| ID            | Route               | Expected protected surface | Result |
| ------------- | ------------------- | -------------------------- | ------ |
| UAT-PORTAL-01 | `/app`              | Trading dashboard          | Pass   |
| UAT-PORTAL-02 | `/app/scanner`      | Candidate scanner          | Pass   |
| UAT-PORTAL-03 | `/app/trading`      | Paper trading              | Pass   |
| UAT-PORTAL-04 | `/app/risk`         | Risk console               | Pass   |
| UAT-PORTAL-05 | `/app/journal`      | Trading journal            | Pass   |
| UAT-PORTAL-06 | `/app/reports`      | Reports                    | Pass   |
| UAT-PORTAL-07 | `/app/admin`        | Administration             | Pass   |
| UAT-PORTAL-08 | `/app/symbols/SYNB` | SYNB symbol workspace      | Pass   |

## Safety observations

- The portal consistently displays `Paper mode · Foundation only` and an `Entry locked` status.
- Dashboard data is identified as synthetic and not broker-authoritative.
- The risk console fails closed when authenticated risk context is unavailable.
- Risk pause controls remain unavailable, and consequential kill-switch actions remain review-only.
- Scanner and symbol surfaces do not authorize or submit trades.

## Acceptance boundary

This is local route/rendering smoke evidence, not production acceptance. API authorization, account isolation, provider-backed identity, data persistence, broker/risk/reconciliation authority, accessibility certification, performance/load evidence, cross-browser coverage and independent security testing remain mandatory.

No paper-trading trial, controlled-live pilot or production release is authorized by this result.

## Linode hosted follow-up — 29 November 2026

The public landing page is reachable over HTTPS and serves the MAKH Trading favicon. The hosted portal and API remain on loopback, and the automated deployment explicitly disables identity. The local UAT pass above does not certify hosted registration or login.

1. Implement first-party ASP.NET Core Identity in the MAKH API, with PostgreSQL-backed accounts and persistent Data Protection keys. Keep signing keys and email credentials on Linode.
2. Validate the portal SPA fallback, API routing and forwarded HTTPS handling before exposing any protected route. Keep trading entry locked and broker integrations disabled.
3. With a disposable test identity, verify registration (where enabled), email verification, login and MFA, protected deep links, anonymous denial, account isolation and logout. Record results separately from the local run.

### System administration acceptance criteria

Use ABP-style named permissions on the existing ASP.NET Core stack. Provide separate Client Sign In and Administrator Sign In entry points backed by the MAKH API and the same ASP.NET Core Identity store. The entry point determines where the user lands, not what privileges they receive. Administrator sign-in must deny a client account even if the client deliberately uses the administrator link.

| Role | Example permissions | Scope |
| --- | --- | --- |
| Client | `Portal.Access`, `Scanner.View`, `Reports.View`, `Profile.ManageOwn` | Own account and assigned resources only |
| System Administrator | `Administration.Access`, `Users.Manage`, `Roles.Manage`, `Permissions.Manage`, `Audit.View` | Platform administration only; no implicit trading authority |

Store roles, assignments and permission grants in PostgreSQL. Enforce named permissions server-side and return only the current user's effective grants to the portal for menu rendering. Keep client/account scoping in addition to permission checks. Require fresh MFA for administrator access and sensitive changes. Verify that revoked grants stop authorizing requests, including existing sessions, and audit every privileged grant or revocation.

**Superseding decision: first-party authentication, no Auth0 tenant required.** The MAKH API owns registration, password hashing, email verification and recovery, lockout, MFA and session revocation. Use ASP.NET Core Identity with EF Core for those capabilities. Preserve the requested JWT contract by issuing short-lived, signed MAKH access tokens after successful authentication; verify issuer, audience, signature and expiry. Keep raw tokens out of browser storage and check current account and permission grants server-side. The existing provider-based OIDC code is not the activation path. No hosted authentication changes are enabled by this document.

Implementation checkpoint: ASP.NET Core Identity now has a PostgreSQL model and migration for local credentials and roles. Each local credential record links to an existing platform user, and normalized email is unique. All 17 migrations passed on disposable PostgreSQL 16, and 67 API security tests passed. The migration creates no users or roles. Local registration, JWT issuance, administrator bootstrap, runtime database grants and hosted activation remain pending.

- Demo browser-session accounts and normal application users never see the Admin menu and cannot access administration endpoints or deep links.
- System Administrator is a platform-wide, database-backed grant, separate from account roles such as Risk Administrator. It does not grant order, broker, or live-trading authority.
- Bootstrap the first administrator with an explicit, audited provisioning command tied to a verified local Identity user ID. Seed role and permission definitions separately. Do not ship a default password or run the administrator grant on every deployment.
- Require authenticated, MFA-verified administrator access on the backend. The menu is shown only when the backend reports the permission. Verify ordinary-user denial, administrator access, and denial after revocation before exposing the administration surface.

The `Administration.Access` policy now checks the current PostgreSQL role grant for a confirmed local user rather than trusting a token permission claim. Fresh MFA is still required. The API security suite passed 68 tests, including a policy test with a simulated grant, MFA and revocation. The first-party sign-in flow, permission seeding and hosted verification remain pending.

### Tester feedback follow-up — 30 November 2026

Hosted cutover status: portal login HTML is live, but the public session API redirects to the landing page and deployment passes `Identity:Enabled=false`. Persistent users, backend role enforcement and the real access-request workflow are not live.

Cutover acceptance:

1. Wire registration, verification, sign-in, MFA, recovery and account settings to first-party Identity endpoints. Accounts must survive browser closure; closing a tab may end a session, never remove the account. Preserve random six-digit codes, but generate and verify them on the server with expiry, attempt limits and single-use enforcement. Never expose a real verification or recovery code in a public API response.
2. Route portal data through authenticated, account-scoped APIs. Label unavailable modules explicitly; remove demo fixture fallbacks from authenticated hosted views. Verify an ordinary client cannot reach administrator APIs and that users cannot read another account's data.
3. Persist access requests in PostgreSQL after validation and consent. Use a permission-protected administrator queue with Pending, Approved and Declined states and an audit record. Approval queues a retryable notification; it does not itself grant trading privileges. Deduplicate submissions without disclosing whether a particular email is registered. Test email delivery before enabling public intake.

The demo prevents registration from overwriting an existing account in the same tab and explains that browser-tab accounts are temporary. Account settings links to simulated password recovery; persistent identity and verified email changes remain pending. Risk controls explain limits and why entries can be blocked. The journal explains the intended split between automatic trade records and user-authored review notes; the current demo remains read-only. Performance reports can be filtered by an inclusive UTC trading-date range. Only one sample day is included, so multi-day sorting is not yet available. The portal build and 47 focused Angular tests passed locally.
