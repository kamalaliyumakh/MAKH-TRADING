# MAKH Trading Platform — Environment and Promotion Plan

Last updated: 29 November 2026

## Linode dev configuration

Target: the existing Linode shared with MAKH Social, without Docker. PostgreSQL is installed on the server; confirm its version and provision a separate Trading database and roles before deploying. The requested hostname is `makhtradindemo.makh.ng`. Verify spelling, DNS, TLS and tester-only access before opening ingress.

Create a GitHub environment named `development` in MAKH-TRADING and restrict it to the `development` branch. Once the deployment workflow is reviewed and enabled, a push to `development` should build and test that revision, then deploy only if those checks pass. Serialize deployment jobs to avoid overlapping changes on the shared server.

| GitHub environment setting | Type | Value or purpose |
|---|---|---|
| `LINODE_HOST` | Variable | SSH hostname or address |
| `LINODE_PORT` | Variable | SSH port, typically 22; confirm before use |
| `LINODE_USER` | Variable | Dedicated, non-root Trading deploy user |
| `LINODE_KNOWN_HOSTS` | Variable | Trusted SSH host-key entry verified out of band |
| `LINODE_SSH_KEY` | Secret | Dedicated Trading deploy private key |
| `LINODE_DEPLOY_PATH` | Variable | Trading-only release path |
| `LINODE_ENV_FILE` | Variable | Server-side systemd environment file path: `/etc/makh-trading-dev/runtime.env`. Do not store file contents here. |
| `LINODE_API_SERVICE_NAME`, `LINODE_WORKER_SERVICE_NAME` | Variables | Trading-only service unit names if using systemd |
| `LINODE_APP_BASE_URL` | Variable | `https://makhtradindemo.makh.ng` |

Keep app secrets in restricted, server-side environment files. The API and any database-enabled worker use `ConnectionStrings__Platform` with a Trading runtime role. The one-off migration process takes `MAKH_POSTGRES_MIGRATION_CONNECTION` with a separate migration role; do not give that credential to the running workloads. Keep `Platform__Environment=dev`, `Platform__AccountMode=synthetic`, and `Platform__EntryLocked=true` until an approved access model is in place. Leave external dispatch and broker connectivity disabled. If authenticated UAT uses OIDC, configure a dev-only identity provider and Data Protection separately; do not copy MAKH Social's client secret or key ring.

For the proposed systemd rollout, use `EnvironmentFile=/etc/makh-trading-dev/runtime.env` in the Trading units. Create the file on Linode with owner `root:root` and mode `0600`. Do not upload or print it in Actions. Keep the API bind address and port in its own unit, after checking for conflicts on the shared host. The runtime file and GitHub variables do not activate deployment: the workflow, service units, reverse-proxy route and a valid hostname certificate must be verified separately.

The branch-triggered `linode-dev-package.yml` workflow packages only after the build and tests pass. Its deployment job downloads the same run's artifact, checks its checksum, and transfers it directly to Linode using the GitHub `development` environment. Activation uses Trading-only transient systemd units and checks the API and both frontend entry pages on loopback. The worker remains network-isolated. Activation runs the release's EF migrator before stopping current services. It applies only pending migrations using the root-owned migration.env file, separate from runtime credentials. A failed migration aborts activation. Rollback restarts application binaries only and never downgrades the schema; use backward-compatible migrations or plan a coordinated database rollout. Activation does not enable hosted login or modify Nginx or TLS. Restrict deployments to a protected `development` branch: the current SSH credential has root access to the shared server.

## First shared dev rollout — proposed, not authorized

Objective: give Engineering and QA a private environment to exercise the Angular landing page and portal, C# API and worker, and PostgreSQL using synthetic fixtures and test identities. The repository's dev configuration is entry-locked. No real user data, licensed feeds, broker credentials, paper/live connectivity, or public access are in scope. The Scanner Certification Gate's Reject / Defer decision is unchanged.

1. **Confirm the Linode target and owner.** Linode is the selected hosting platform; the Azure Bicep template is not part of this rollout. Use MAKH Social's deployment setup as a reference once its runbook or GitHub configuration is available. Confirm the target instance, whether it is shared, who owns access, and how releases, TLS, backups and rollbacks are handled. If both apps share an instance, give Trading separate workload identities, routes, database roles, secrets, and deployment paths. Record approval before provisioning. Do not put secrets in this plan or Git.
2. **Build from an approved revision.** Review the current feature branch and choose the exact commit to deploy. Run required CI, build both Angular applications, and package the API and worker as immutable images. The current release workflow publishes build artifacts; confirm the image build/publish and frontend hosting steps before scheduling the rollout.
3. **Prepare isolated data and identity.** Set up dev-only test identities and synthetic fixtures. Verify private PostgreSQL 18 access and backups. Apply migrations with the migration role; verify the runtime role cannot run DDL. Confirm external data and broker integrations are disabled before starting the workloads.
4. **Roll out privately after approval.** Apply the reviewed infrastructure plan, run the migration, deploy API and worker by image digest, then deploy both Angular builds with dev-only endpoints. Expose access only to approved testers. Keep all trading permissions off.
5. **Run and record smoke tests.** Verify landing-page access, test-user registration and login, authenticated portal routing, scanner discovery and real-time recovery with synthetic fixtures, and unauthenticated access denial. Check workload health, database connectivity, logging, and that no external provider or broker connections are present.
6. **Stop or roll back on failure.** Stop on authentication bypass, trading authority, external connectivity, migration error, or failed smoke checks. Disable dev ingress and stop affected workloads if needed. Redeploy the prior approved artifacts if the schema is compatible; otherwise use the approved database restore or roll-forward procedure. For the first rollout, keep the environment closed until corrected. Record the commit, image digests, smoke results, and Engineering/QA sign-off.

## Isolation matrix

| Control | Dev/Test | Staging | Paper production | Live production |
|---|---|---|---|---|
| Broker identity | Emulator/sandbox | Paper | Dedicated paper | Dedicated live |
| Market/evidence rights | Fixture/test contract | Non-live approved | Production permitted | Production permitted |
| Secrets | Local approved/dev store | Managed non-live | Managed paper | Separate managed live |
| Database | Disposable/shared test | Production-like isolated | Paper isolated | Live isolated |
| User identities | Synthetic/test tenant | Test accounts | Authorized paper users | Explicit live-entitled users |
| Network/egress | Limited | Production-like | Approved providers | Separate approved live allowlist |
| Mode presentation | TEST | STAGING/PAPER | PAPER persistent | LIVE persistent |
| Deployment approval | Engineering | Engineering/QA | Product/Risk/Ops | Sponsor/Risk/Security/Legal/Ops |

## Promotion checklist

1. Artifact provenance/SBOM and scans pass.
2. Unit, integration, architecture, contract, accessibility and applicable E2E tests pass.
3. Database migration and compatibility evidence exists.
4. Environment configuration contains no credential/account crossover.
5. Required feature and policy versions are approved; flags cannot bypass controls.
6. Observability, alerting and rollback/roll-forward plan are ready.
7. Gate owner approves promotion and records residual risk.

## Live safeguards

Live configuration is absent by default. Creating live secrets, linking a live account, enabling a live entitlement, deploying live configuration or issuing live orders requires explicit user authority plus the controlled-live gate. Live access is limited, time/audit controlled and tested independently from paper.
