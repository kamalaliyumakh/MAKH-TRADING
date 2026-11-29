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

1. Configure a dev-only HTTPS OIDC tenant, test accounts, approved callback URLs and persistent Data Protection keys. Keep identity secrets on Linode.
2. Validate the portal SPA fallback, API routing and forwarded HTTPS handling before exposing any protected route. Keep trading entry locked and broker integrations disabled.
3. With a disposable test identity, verify registration (where enabled), email verification, login and MFA, protected deep links, anonymous denial, account isolation and logout. Record results separately from the local run.

### System administration acceptance criteria

**Selected dev identity provider: Auth0.** Use a dedicated dev tenant and a confidential Regular Web Application for the ASP.NET Core backend. Configure the tenant's HTTPS issuer as `Identity__Authority` and store `Identity__ClientSecret` on Linode only. Keep hosted identity disabled until the callback route, HTTPS forwarding, persistent key storage, and real MFA claims have been verified. Auth0 authenticates the user; Trading's PostgreSQL grants determine whether that user is a System Administrator. The public demo must not grant privileges to browser-session accounts.

- Demo browser-session accounts and normal application users never see the Admin menu and cannot access administration endpoints or deep links.
- System Administrator is a platform-wide, database-backed grant, separate from account roles such as Risk Administrator. It does not grant order, broker, or live-trading authority.
- Bootstrap the first administrator with an explicit, audited provisioning command after the dev OIDC tenant is configured. Bind the grant to a verified issuer and subject, not an email match or a password stored in seed data. Do not run this bootstrap on every deployment.
- Require authenticated, MFA-verified administrator access on the backend. The menu is shown only when the backend reports the permission. Verify ordinary-user denial, administrator access, and denial after revocation before exposing the administration surface.
