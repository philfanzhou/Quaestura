# Deployment and Operation

## 1. Quick start

### 1.1 Requirements

1. **Database**: PostgreSQL (injected through the Consul shared configuration)
2. **Object storage**: SeaweedFS (S3 port 8333)
3. **Authentication service**: SignaCore (issues JWTs and distributes public keys; must be reachable for OIDC discovery)
4. **Network port**: HTTP 5007 (fixed inside the container; the host port mapping is controlled by the `Port` variable in `start.sh`)

### 1.2 How to start

#### Option 1: local .NET

```bash
dotnet run --project src/Host --configuration Release
```

#### Option 2: Docker

```bash
# 1. Build the image (the build context is the repository root)
docker build -t quaestura:latest .

# 2. Start the container
./start.sh
```

`start.sh` injects the configuration needed for containerized deployment through environment variables (the database connection is overridden by the Consul shared configuration).

### 1.3 Verify startup

```bash
# Liveness probe (always 200 while the process serves requests; never touches the database)
curl http://localhost:5007/health/live
# Expected: {"status":"live"}

# Readiness probe (200 only after startup initialization succeeded and the database
# answered this request's read-only probe; 503 otherwise)
curl http://localhost:5007/health/ready
# Expected: {"status":"ready","phase":"completed","migrationStatus":"succeeded","databaseStatus":"reachable","errorCode":null}

# Swagger UI
open http://localhost:5007/swagger
```

`GET /health` is an alias of `/health/ready`. The probe contract — anonymous access, the JSON envelope, and the fail-closed 503 classifications (`health.startup_incomplete`, `health.startup_failed`, `health.database_unreachable`, `health.schema_unavailable`, `health.probe_failed`, `health.probe_timeout`) — is specified in [`docs/overview/ApiSpec.md` §2.7](../overview/ApiSpec.md#27-health-probes-healthlive-healthready-health). Orchestration liveness checks should use `/health/live`; readiness/load-balancer checks should use `/health/ready` or `/health`. The former fixed `200 {"status":"Healthy"}` body no longer exists.

## 2. Configuration

### 2.1 Database connection

The database connection string is built by `SharedPostgreSqlConnectionStringFactory.BuildOrFallback`: it first composes the production connection string from the Consul shared configuration (`PostgreSql:Host`/`Port`/`Username`/`Password` + `Database:Name`), and falls back to the local `ConnectionStrings:Default` when that is not possible.

`appsettings.json` only keeps a local dev-friendly connection string (no password) and the database name:

```json
{
  "Database": {
    "Name": "quaestura"
  },
  "ConnectionStrings": {
    "Default": "Host=localhost;Port=5432;Database=quaestura;Username=phil"
  }
}
```

The connection string is built by `SharedPostgreSqlConnectionStringFactory.BuildOrFallback`: it first composes the production connection string from the Consul shared configuration (`PostgreSql:Host`/`Port`/`Username`/`Password` + `Database:Name`), and falls back to the local `ConnectionStrings:Default` when that is not possible. In production, the PostgreSQL host/port/username/password are overridden by the Consul `PostgreSql:*` keys and do not need to be written to `appsettings.json`.

Database startup directly invokes the shared ServiceMantle 0.3.1 `StartupDatabaseGate` before the OSS check and before listening; no hosted gate runner is registered. Deployment support is independently declared as `SingleAndMultiInstance`, and the gate explicitly selects `MultiInstance` (never a lock-free fallback). It records the process-local `StartupDatabaseReceipt` only after the full gate completes. **Stage 1 — target preparation** (the shared PostgreSQL provider): the target database is observed first, and a connectable target is used as-is — no maintenance-database connection, no `CREATE`, and no `CREATEDB` or `postgres`-database privilege is required for existing databases. Only a verifiably missing target may be created, only when `Database:AllowCreate` permits it, and only through the shared provider with a fixed 30-second preparation budget (there is deliberately no timeout setting). The maintenance connection is a copy of the original configuration with just the database changed to `postgres`; no additional administrative secret is introduced or persisted. After a successful preparation the target must observe as connectable again with its own identity before stage 2 starts. Unreachable servers, authentication or permission failures, and owner or server-identity conflicts refuse startup without any creation fallback. Cancellation or timeout stops startup before any table initialization; an already created empty database is kept and reused on the next start — it is never dropped as compensation. Preparation and migration are not one atomic transaction; committed effects survive subsequent failure. To roll back this package consumption, stop the upgraded instances and restart the previous image; keep legitimate databases and history, never run `Down` or `DROP DATABASE`.

**Shared startup composition in 0.3.1**: PostgreSQL deployment capability and the startup option preset come from `ServiceMantle.Database.PostgreSql`. `AddServiceMantleStartupDatabaseGateServices` registers the direct gate without a hosted runner or registration-time database I/O. Product configuration validation and the default `Database:AllowCreate=true` remain local. Multi-instance deployment, both 30-second budgets, the existing executor, and the Testing `EnsureCreated` bypass are unchanged. The shared single-instance target identity is a credential-free SHA-256 digest of the TCP target, replacing the local host/port/database string; this service always selects multi-instance deployment and coordinates through the actual advisory-lock lease, so that identity change does not affect its execution path. Revert the application and its same-version package references to roll back this composition; no schema or data migration is required and committed effects are retained.

**Safe configuration and failure diagnostics**: a missing/blank `Database:AllowCreate` still means `true`, and valid booleans retain their case-insensitive parsing. Invalid booleans or missing/invalid connection configuration fail before database I/O with `database_target_preparation.invalid_target`, without echoing submitted values. `database_target_preparation.creation_not_allowed` keeps its spelling and uses the shared allowlisted constant. The former `database_target_preparation.invalid_configuration` and `database_target_preparation.post_preparation_unreachable` classifications are replaced by `database_target_preparation.invalid_target` and `database_target_preparation.not_connectable_after_preparation`. Failed gates never start the listener; cancellation never claims success. No new configuration, credential, or schema migration is required.

**Health evidence change in 0.3.0**: production uses the shared scoped `EfCoreHealthSnapshotSource<QuaesturaDbContext>` in explicit `MappedSchema` mode with the PostgreSQL failure classifier and the `health` code prefix. Before startup succeeds it performs zero database I/O and reports `pendingSetup` plus `health.startup_incomplete` or `health.startup_failed`. After success, each request uses an independent context to issue zero-row SELECTs over every EF-mapped table and column; it tracks no entities and writes nothing. Connection failures return `health.database_unreachable`; missing tables/columns and revoked read permissions return `health.schema_unavailable` (`completed` / `failed` / `reachable`) without changing the process receipt. Unclassified errors, including authentication-class failures, become `health.probe_failed` with null state fields at the HTTP endpoint. The five-second endpoint budget, routes, JSON fields and 200/503 decision remain unchanged. This is stronger evidence and a deliberate diagnostic change from the old tag-only probe, not complete behavioral equivalence. It does not validate constraints, indexes, data correctness, S3, or future availability. Monitoring should recognize the new classifications; rollback restores the previous probe and codes.

**Stage 2 — migration orchestration under the advisory lock**: the database schema is created and verified automatically on startup. The shared ServiceMantle `DatabaseMigrationOrchestrator` first acquires a real PostgreSQL **session advisory lock** derived from the service id `quaestura`, then runs a strict flow entirely under that single authority: a **read-only inspection** classifies the target database, migrations execute **only** for the verified `Empty`/`PendingMigration` states (the consuming executor `QuaesturaMigrationExecutor` owns the inspection/execution contract), and a **final inspection** must report `CurrentVersionCompatible` before success is reported and the host may start listening. Unknown or corrupt databases are never silently stamped or auto-repaired. The lock-acquire budget is fixed at **30 seconds** (there is deliberately no configuration for it); it bounds only waiting for the lock, never the execution itself. A second instance starting concurrently waits for the lock, then re-reads the state, sees `CurrentVersionCompatible`, and starts without executing anything, so concurrently starting containers converge to exactly one migration execution. A failed inspection, execution, or final check, a lost lock lease, or a lock-acquire timeout refuses startup through stable `migration.*` error classifications, and the lock is always released for the next session. The non-relational `Testing` path skips target preparation and the lock entirely and keeps using `EnsureCreated`.

| Observed state | Classification | Startup behavior |
|------|------|------|
| No business tables and no migration history (or the target database does not exist yet) | `Empty` | EF Core runs all migrations in order |
| Applied history is a known ordered prefix and the schema verifiably matches that version | `PendingMigration` | EF Core runs the remaining migrations and the result is re-verified |
| Full known history and the complete current schema verify | `CurrentVersionCompatible` | Nothing is written |
| History contains migration ids this application does not know | `VersionTooNew` | Startup is refused; deploy a version that knows the history or restore a supported backup |
| Missing/extra columns, wrong types or nullability, missing/renamed PK/FK/indexes, partial table sets, or history that contradicts the schema | `InspectionFailed` | Startup is refused with zero writes; repair the structure from a backup and restart |

For `20261220010000_PicturePrintWidths`, stop older instances and back up the database before starting Quaestura. It upgrades ordered pictures in place. Upgrade Exercita and the portals to use these widths. Existing published PDFs stay unchanged. To return to the preceding catalog binary, stop writers and downgrade to `20261218090000_AddAnswerSpace` using the new migrations. Review the [downgrade data loss and restore procedure](../database/README.md#picture-size-migration) first.

The `RemoveQuestionMistakeId` migration drops only `question.mistake_id`. Stop older application instances before upgrading because they read that column. Rolling the migration back restores an empty nullable column. Recovering its former values requires a pre-upgrade backup.

`AddQuestionPresentation` adds three nullable columns to `question_content`. Existing questions need no backfill. To return to the preceding binary, stop writers, back up rich content, and use the new migrations to downgrade to `20261129015852_AddKnowledgeChanges`. Downgrading drops the options, source names and format marker. Remaining rich stems will display their literal markup in the older UI.

`AddKnowledgeChanges` adds the `knowledge_change` table and its queue index. Existing catalog rows and question bindings require no backfill. Before restoring an older image, stop writers, back up any review history you need, and migrate back to `20261128081711_RemoveQuestionMistakeId` with the newer application's migrations. This drops the requests and retains the approved name and description on each knowledge point.

**Limited legacy takeover**: a database created by the historical `EnsureCreated` path (no migration history) is taken over only when its four initial tables (`knowledge`, `question`, `question_content`, `question_knowledge`) match the `InitialCreate` version exactly and the two tag tables (`tag`, `question_tag`) are either both absent or both match `AddTags` exactly. The takeover registers only the verified `InitialCreate` baseline in an independent parameterized transaction and then executes `AddTags` and the remaining migrations, preserving tag usage counts and question rows. Constraint and index names are compared case-insensitively, but their semantics must match exactly; unrelated non-business tables may coexist.

The executor uses ServiceMantle's EF expected-schema derivation, structural comparer, and baseline writer. Catalog reads remain limited to the seven `public` business tables, so unrelated tables (including zero-column tables or unusual names) cannot prevent inspection. Consumer checks retain case-insensitive constraint/index names tied to their exact columns, references, delete rules, and uniqueness, plus the complete non-constraint index inventory, including expression indexes. Both sides of shared comparison use `public` schema identifiers; identity generation and stored defaults remain outside the existing inspection contract. Structural mismatch reasons use shared difference kinds with table/column identifiers, never SQL or connection values. This changes neither schema nor migration history; rollback uses the previous image and preserves legitimate data and history without `Down` or `DROP`.

**Cancellation and recovery**: every database operation observes the host shutdown token, and caller cancellation leaves the shared receipt `Running`, propagates on the original token without recording a business failure or success, and outranks any lock-timeout or lease-loss classification. The baseline commit and the remaining EF migrations use separate transactions, so a cancellation between phases leaves only the real committed baseline; the next startup re-acquires the lock, re-verifies the legitimate pending state, and completes the recovery. An already-committed migration is never rolled back by cancelling startup.

**Multi-instance and mixed-version rollout**: the advisory lock serializes migration only among instances that use it. When upgrading from a pre-lock version, stop the old instances before the new ones start (the old unlock orchestration is not covered by the lock); running old and new versions concurrently during a migration is not a supported state. Normal multi-instance starts of the current version are safe: the lock holder executes, every other instance waits, re-inspects, and skips.

**Rollback**: rolling the application back never deletes legitimate migration history and never executes `Down` migrations. Rolling back the orchestration itself means deploying the previous single-instance startup order — stop the upgraded instances first, then start the previous version; mixed old/new operation during a migration is not lock-protected. If the previous lenient behavior is truly required, stop writes and restore a full database backup first; the old version must not be used as a schema repair tool.

#### Database:AllowCreate

| Configuration key | Environment variable | Default | Purpose |
|--------|---------|------|------|
| `Database:AllowCreate` | `Database__AllowCreate` | `true` | Whether startup may create the target database when it is verifiably missing. `false` refuses startup on a missing target with zero writes; an unparsable boolean fails startup. When creation is needed, the configured user requires the `CREATEDB` attribute and permission to connect to the `postgres` maintenance database; existing databases only need their own access privileges. |

#### Overriding through the Consul shared configuration

In production, the following keys are injected through Consul KV (prefix `config/ruoyu`), and `SharedPostgreSqlConnectionStringFactory` composes the connection string from them:

| Consul key | Purpose |
|-----------|------|
| `PostgreSql:Host` | PostgreSQL host |
| `PostgreSql:Port` | PostgreSQL port |
| `PostgreSql:Username` | PostgreSQL username |
| `PostgreSql:Password` | PostgreSQL password |
| `Database:Name` | Database name (default `quaestura`) |

Set a private pool budget per replica. For instance, `Database__Pool__MaximumSize=6`,
`Database__Pool__MinimumSize=0` and `Database__ApplicationName=Quaestura` cap one
pooled data source at six connections and identify it in pg_stat_activity. Include
replicas, rollout overlap and other services before choosing the limit. Verify
pooling is enabled in startup diagnostics. Disabling it bypasses this cap.
Other optional integer settings under `Database:Pool` are `IdleLifetimeSeconds`,
`PruningIntervalSeconds`, `ConnectionLifetimeSeconds`, `ConnectionTimeoutSeconds`
and `CommandTimeoutSeconds`. Explicit settings override connection string values.
With shared PostgreSQL settings, only pool, timeout and application name settings
carry over from the fallback. Invalid pool settings fail startup.

Each service process can retain up to eight idle EF Core contexts for reuse.
This limit controls cached context instances only. In-flight requests can use
additional contexts. Physical sessions remain subject to the Npgsql budget above.
The context contains no per-user state. If adding tenant or request-specific fields,
reset them between leases or remove pooling before rollout.

### 2.2 Object storage

The upload writer streams signed requests to the internal endpoint using the AWS S3
SDK with path-style addressing. The writer signs the payload hash and requests
extra checksums only when required by S3. Set `Oss:Region` if the signing region differs from
`us-east-1`. Provision the bucket first. A missing bucket triggers one creation check
and retry for seekable streams. The MinIO client still signs public reads and removes
objects. An interrupted batch attempts to remove completed private question uploads
before returning the error. Cleanup is best effort and cannot recover a process crash.
Check a multi-picture create, read and delete after rollout. Revert the image to
restore the prior writer. No schema or object conversion is required.


After multipart parsing, each instance admits at most half of its configured database pool
(rounded down, minimum one and maximum four) to picture validation and persistence at once.
One question can occupy two slots when at least three are available. Smaller pools
keep a single writer per question. Admission uses fixed stripes, so unrelated IDs may
occasionally share this limit. Each question upload form part above 32 KiB can spill
to the ASP.NET temporary directory. Provision writable disk and monitor free space.
Requests waiting for admission have already parsed their forms.

With overlapping uploads enabled, fresh PostgreSQL edits that keep the subject and grade
validate the proposed picture references before writing new private keys outside a database
transaction. Persistence takes the question row lock and validates the latest state again.
A concurrent delete or conflict before the keys reach persistence triggers best-effort
cleanup of this request's staged files. A crash or uncertain commit can leave unused
objects. Never delete a key based on a timeout alone. Classification changes, tracked
entities and caller-owned transactions retain the locked upload path. Budget PostgreSQL
sessions across all pools and replicas.

Use the `Quaestura.Pictures` .NET meter to distinguish contention from object writes.
The `quaestura.picture.wait` histogram measures time to admission for successful
acquisitions, including waits for a same-question slot. The
`quaestura.picture.storage_write` histogram measures the storage call for a whole
batch, including failures. Both use milliseconds without key or user labels.
Compare them with connection checkout latency and host CPU before changing pool
size. Monitor unsuccessful staging cleanup and verify concurrent replacements,
classification conflicts and deletion during an upload. A slow storage call can
still extend the locked fallback path. Roll back the service image to restore
single-writer admission and the previous multipart buffer threshold. No database
migration is needed.

New question uploads use unique `qv2_` filenames under `questions/`. After a replacement commits,
the API attempts to delete superseded objects created by this convention. It leaves historical
keys and keys retained in the new list untouched. Cleanup failures are logged without rolling back
the saved question. Monitor bucket growth and failed cleanup logs. Deleting an object does not
immediately reclaim the bytes of its SeaweedFS volume. Account for compaction and free writable
volumes when sizing the store. No historical sweep is part of this change.

```json
{
  "Oss": {
    "InternalEndpoint": "ruoyu-seaweedfs:8333",
    "InternalSecure": false,
    "AccessKey": "seaweedfs_admin",
    "SecretKey": "seaweedfs_admin",
    "BucketName": "ruoyu-study",
    "PublicBaseUrl": "https://ry.zhoufan.asia/oss"
  }
}
```

- `InternalEndpoint`: the address the backend actually connects to, in `host:port` format; containers on the same host can use `ruoyu-seaweedfs:8333`, a standalone server uses its IP and published port
- `InternalSecure`: whether the internal connection uses HTTPS
- `PublicBaseUrl`: the public pre-signed base URL used by browsers; the `/oss` entry point is currently proxied by the User Web Nginx
- `AccessKey` / `SecretKey`: S3 credentials

OSS connectivity is checked automatically on startup (`OssService.CheckConnectivityAsync` in `Program.cs`); a failure logs a Warning but does not block startup.

### 2.3 Authentication service (JWT)

The service authenticates with JWT Bearer tokens and trusts JWTs issued by SignaCore. See [Authentication.md](./Authentication.md) for details.

```json
{
  "IdentityService": {
    "Authority": "https://identity.test.ruoyu.study",
    "Issuer": "https://identity.test.ruoyu.study",
    "AdditionalValidIssuers": ["QuantumZhou.Identity"],
    "Audience": "QuantumZhou.microservices",
    "RequireHttpsMetadata": true,
    "ClockSkewSeconds": 30
  }
}
```

- `Authority`: base URL of the Identity service, used for OIDC discovery (fetches `/.well-known/openid-configuration` and `/.well-known/jwks`)
- `Issuer`: exact issuer of new tokens; during a migration the old value only goes into `AdditionalValidIssuers`
- `Audience`: expected audience; must be configured explicitly
- `RequireHttpsMetadata`: defaults to `true`; set to `false` only when the SignaCore database settings also explicitly allow HTTP, never inferred from the environment name or address
- `ClockSkewSeconds`: tolerance for token time validation

**Required**: Authority, Issuer, Audience, RequireHttpsMetadata, and ClockSkewSeconds must together form a complete trust snapshot; missing configuration, or HTTP without an explicit opt-in, makes the service fail to start.

Signing public keys are fetched automatically through OIDC discovery; no keys need to be configured manually.

### 2.4 Hosted administrator login and role callback

The SPA signs in only through a Confidential SignaCore Code+PKCE application; complete setup
before deploying the new image. Configure `AdminOidc:Authority/ClientId/ClientSecret/RedirectUri`,
PerApplication audience, exact callback/PostLogout URIs, and `PostLogoutReturnPath=/login?reason=signed_out`
as described in [Authentication §7](./Authentication.md#7-hosted-administrator-login).
Inject the secret through environment or Consul, never the image or committed files.

The independent role callback remains `<Quaestura address reachable from SignaCore>/admin/auth/callback`.
Its address must satisfy SignaCore's `Callback:AllowedDomains`, `Callback:RequireHttps`, and
`Callback:AllowPrivateAddresses` policy. It receives `user_id`; the case-insensitive whitelist
in PostgreSQL issues the admin role. Use `AdminPortal:AdminUserIds` (`AdminPortal__AdminUserIds__0`,
`__1`, etc.) only for bootstrap. See [roster recovery](#administrator-roster-recovery).
It is separate from GET `/admin/auth/oidc/callback` and does not return tokens.

For a persistent role callback, set `ttlSeconds` to `-1` when creating the
Confidential application with SignaCore's authenticated `POST /api/admin/apps`.
With a callback URL, `0` selects the default lifetime (one hour in SignaCore
0.1.24-rc.8). If your deployment uses a finite lifetime, renew the registration
before it expires.

If hosted sign-in fails, check the SignaCore log for the configured client ID.
`client_inactive` at authorization means the application is disabled.
`App registration has expired` during token exchange means the callback
registration expired; the user can reach the password page and still get a 400
on return to Quaestura.

To restore an application intended to stay active with a persistent callback,
use the SignaCore management API's `PUT /api/admin/apps/{appId}/callback`.
Supply the application's existing role callback URL and the following fields:

```json
{
  "callbackUrl": "https://quaestura.example/admin/auth/callback",
  "ttlSeconds": -1,
  "isActive": true
}
```

Replace the example origin with the one registered for this deployment. Start
a fresh sign-in from Quaestura and verify that the question management page loads.

**Breaking changes:** `POST /admin/auth/login` always returns safe 410 without reading/forwarding
its body; the password AppId/AppSecret consumer and `IDENTITY_APP_ID/IDENTITY_APP_SECRET` shell
mapping are removed. `AdminOidc:Enabled` is ignored. Any missing/blank required hosted field permits
startup but makes all hosted entries return fixed 503, without package state; one startup Error
lists missing key names only. This classification precedes optional-value validation. Complete
but invalid hosted settings still fail safely during startup. SPA/health and independently
configured Bearer APIs keep their original contracts. See [Authentication §6](./Authentication.md#6-retired-password-login-and-role-callback)
for error codes and [§7.1](./Authentication.md#71-upgrade-and-rollback) for upgrade/rollback.

## 3. Docker deployment

### 3.1 Image build (3-stage multi-stage build)

The root [Dockerfile](../../Dockerfile) defines the base images and their tags. **A single image contains both the backend (ASP.NET Core) and the frontend (Vue 3 build output)**:

| Stage | Base image | Purpose |
|------|--------|------|
| 1. `frontend-build` | `node:20-alpine` | Builds the Vue 3 frontend and outputs `dist/` |
| 2. `build` | .NET SDK image defined in `Dockerfile` | Restores and publishes the .NET Host, **copying `dist/` from stage 1 into `Host/wwwroot/`** |
| 3. `final` | ASP.NET Core runtime image defined in `Dockerfile` | Runtime image containing only the .NET runtime and the published output |

**Key points**:
- The build context is the repository root (aligned with the 3-stage build of the `Identity` service)
- The root `.dockerignore` excludes repository metadata, documentation, `src/Tests`, local build output (`**/bin`, `**/obj`), frontend dependencies, build and browser-test artifacts, and test results, so changes to tests or docs do not invalidate the frontend and backend build cache
- Stage 1 is independent: a frontend build failure does not pollute the backend image
- `COPY --from=frontend-build /app/dist .../Host/wwwroot` in stage 2 is the key line that injects the Vite output into the ASP.NET Core default web root
- The backend stage restores the Host project after copying only the project files, then copies the sources and runs `dotnet publish --no-restore` against the restored assets

### 3.2 Start

```bash
./start.sh
```

The container uses the `quaestura-net` network to reach services on the same host; SeaweedFS can also be reached through a standalone server IP and port configured in Consul.

### 3.3 Environment variables

`start.sh` injects the following environment variables:

| Variable | Value |
|------|-----|
| `TZ` | `Asia/Shanghai` |
| `CONSUL_HTTP_ADDR` | Consul address; the OSS configuration is loaded from `config/ruoyu/shared.json` |
| `CONSUL_TOKEN` | Consul ACL token |
| `IdentityService__Authority` | Usually not injected by `start.sh`; the stable HTTPS Authority is read from Consul |

> The HTTP listen port is fixed at 5007 (hardcoded in `Program.cs`) and is no longer controlled by the `ASPNETCORE_URLS` environment variable. The host port mapping is controlled by the `Port` variable in `start.sh` (`-p ${Port}:5007`).
>
> The database connection is no longer injected through the `ConnectionStrings__Default` environment variable; it is composed at runtime from the Consul shared configuration (`PostgreSql:Host`/`Port`/`Username`/`Password` + `Database:Name`).

`start.sh` runs the locally built `quaestura:latest` by default; to use a published image, set `IMAGE_REPO` and `IMAGE_TAG`:

```bash
docker pull ghcr.io/philfanzhou/quaestura:0.1.0
IMAGE_REPO=ghcr.io/philfanzhou/quaestura IMAGE_TAG=0.1.0 ./start.sh
```

### 3.4 Prebuilt images and releases

Newly published release images contain both `linux/amd64` and `linux/arm64` under the same
tag. Docker selects the matching platform automatically, including ARM64 when Colima
runs an `aarch64` VM on Apple Silicon. Existing version tags are unchanged; use a
version published after multi-platform support was added. `docker buildx imagetools
inspect <image>:<tag>` lists the platforms included in a published tag.

The Node and .NET SDK stages run on the build host and produce static web assets and
framework-dependent assemblies. The runtime base image and OS packages follow the
target architecture. On release tags the publishing job builds both target platforms itself;
an ARM64-only failure fails the release before an image manifest is pushed.


GitHub Actions (`.github/workflows/ci.yml`) runs the build, tests, and image build on PRs, pushes to `main`, and release tags; only release tags publish images to `ghcr.io/philfanzhou/quaestura` or create GitHub Releases.

| Trigger | Published image tags | GitHub Release |
|------|---------------|----------------|
| Merge to `main` | None (CI only) | None |
| `vMAJOR.MINOR.PATCH` tag | `MAJOR.MINOR.PATCH`, `MAJOR.MINOR`, `latest` | Final release, marked as latest |
| `vMAJOR.MINOR.PATCH-rc.NUMBER` tag | Only `MAJOR.MINOR.PATCH-rc.NUMBER` | Pre-release; does not move `MAJOR.MINOR` or `latest` |

Releases are driven entirely by pushing tags; do not create Releases or push images manually. Git
tags carry the `v` prefix like the other repositories of this owner, while the published image tags
drop it; tags are placed on commits already merged into `main`:

```bash
git switch main && git pull
git tag -a v0.1.0 -m "Quaestura v0.1.0"
git push origin v0.1.0
```

Release candidates use the `-rc.NUMBER` suffix, for example
`git tag -a v0.1.0-rc.1 -m "Quaestura v0.1.0-rc.1"`. Tags in any other format are rejected by CI.
The unprefixed `0.1.0-rc.1` pre-release was published before this convention and keeps its tag; use
the `v` prefix for every later release.

After a tag is pushed, the full `Build & Test` must pass; then the following run in order. The
publishing job builds both target platforms and reuses a shared BuildKit cache at
`ghcr.io/philfanzhou/quaestura:buildcache`; an Actions cache is scoped to one ref and cannot carry
layers from one tag to the next.

1. **Publish GHCR Image**: builds and pushes the image with provenance and SBOM, then signs a build provenance attestation for the pushed digest.
2. **Publish GitHub Release**: creates a Release for the tag, records the digest of the image actually published, and attaches the changelog generated by GitHub.

A Release is only created for tags whose tests passed and whose image can already be pulled. If the pipeline fails for a tag, neither the image nor the Release is published; fix the cause and tag a new version instead of moving the failed tag. Re-running the pipeline for a tag that already has a Release does not overwrite manually edited Release notes.

Images published after attestation was added can be checked before deployment against the repository and workflow that built them (earlier tags carry no attestation and fail this check):

```bash
gh attestation verify oci://ghcr.io/philfanzhou/quaestura:<version> -R philfanzhou/Quaestura
```

#### Registry cleanup

`.github/workflows/registry-cleanup.yml` runs weekly (Monday 03:17 UTC) and on demand, and deletes package versions that no tag can reach and that are older than the retention window (7 days by default). Every version tag, the platform manifests and attestations under it, and the `sha256-<digest>` referrer tags of images that are still kept are always retained. The retired `edge` tag, which tracked `main` before publishing was limited to version tags, no longer keeps its image alive. Run it manually with `dry-run` checked to list what would be deleted; deletion cannot be undone.

#### Dependency review

`.github/workflows/dependency-review.yml` runs on every pull request to `main` and fails when the change adds or upgrades to a NuGet, npm or GitHub Actions dependency with a known high or critical advisory.

## 4. Port allocation

| Port | Protocol | Purpose |
|------|------|------|
| 5007 (fixed inside the container) | HTTP | WebAPI entry point + Swagger UI (Development only) + health probes `/health/live`, `/health/ready`, `/health` + admin frontend SPA |
| Host-mapped port | — | Port mapped on the host to reach the container (`Port` variable in `start.sh`, `-p ${Port}:5007`) |

## 5. Logging

Logging runs through the shared ServiceMantle pipeline (`ServiceMantle.Logging`, pinned to `0.3.1`), registered by `AddQuaesturaLogging` in `src/Host/ServiceMantleComposition.cs`. It is the single logging entry point: a mandatory-sanitizing Serilog Console pipeline plus the opt-in Grafana Loki remote sink behind the same sanitizer. There is no second, unsanitized provider, and sanitization cannot be disabled through configuration. The former local `AddRuoyuLokiSink`/`UseRuoyuSerilog` wiring and the `Serilog` configuration section are gone.

Levels keep the previous contract: `Information` by default, with `Warning` overrides for `Microsoft.AspNetCore` and `Microsoft.EntityFrameworkCore.Database.Command`. Console and Loki observe the same filtered, sanitized events.

Startup log format:

```
Quaestura Service starting
Listening: http://+:5007
Database: PostgreSQL <Host>:<Port>/<Database>
Effective configuration diagnostics: PostgreSqlHost=..., PostgreSqlPort=..., PostgreSqlUsername=..., PostgreSqlPassword=..., DatabaseName=...
OSS: <InternalEndpoint>/<Bucket>
```

The database is always PostgreSQL, and the connection string is built by `SharedPostgreSqlConnectionStringFactory.BuildOrFallback`. The startup log also prints the Effective configuration diagnostics, reflecting the actual `PostgreSql:*` and `Database:Name` values injected by Consul (with the password redacted).

### 5.1 Structured identity

Startup logs run inside an explicit `ServiceLogContext` scope; request logs receive the same identity fields plus `CorrelationId` from the correlation middleware's request scope (§6.1). Compared with the former local pipeline, the structured `ServiceName` field is now the lowercase service id `quaestura` (was `Quaestura`), `ServiceVersion` resolves from the entry assembly informational version (was a fixed `1.0.0`), and `InstanceId` is the per-host `quaestura-{32-hex}` value (was the machine name). The old global `MachineName`/`ThreadId` enrichers are removed. The Loki **stream label** `service=Quaestura` is unchanged and is deliberately distinct from the lowercase structured field.

### 5.2 Grafana Loki export

- `Loki:Uri` (appsettings, environment, or Consul KV) stays the only remote-sink input. An empty or whitespace value disables the remote sink entirely: Console only, zero remote requests. The sink is never re-enabled from any legacy `Serilog:WriteTo` configuration.
- Every stream carries exactly the fixed non-secret labels `service=Quaestura` and the sink-owned `level`. Request, user, and instance values are structured log fields, never stream labels.
- `Loki:AllowInsecureHttp` defaults to `true` as the explicit continuation of the existing trusted-network HTTP deployment contract; set it to `false` to require HTTPS. Network trust is never inferred from the host name. Plain HTTP provides no TLS confidentiality for log content.
- Invalid endpoint shapes (relative URI, userinfo, query, fragment, or HTTP when not allowed) fail host startup with a stable error code (`loki.invalid_endpoint`) and never echo the submitted value.
- Delivery is best effort: a bounded in-memory queue with asynchronous batch retries. A Loki outage never blocks business requests, shutdown draining is bounded (`ShutdownDrainTimeout`, 5 s by default), and delivery is neither lossless nor exactly-once; a SIGKILL loses unflushed events.

### 5.3 Sanitization boundary

Structured field values are sanitized before reaching either sink: fields whose names contain sensitive fragments (`password`, `secret`, `token`, `apikey`, `connectionstring`, `credential`, `authorization`, `cookie`, and friends) are replaced with `[REDACTED]`; database connection and builder objects, HTTP message/content/header objects, and certificates are never deconstructed; exceptions keep only their type structure (messages, stack traces, and `Data` are not emitted). Free-text sanitization (secret assignments, credential URIs, connection strings, bearer/JWT-like values, PEM key blocks) is best effort: never interpolate secrets into message text. `Console.WriteLine` calls made before the logging registration are not protected by the shared sink.

### 5.4 Rollback

Reverting the code and restoring the previous Serilog configuration section is sufficient; existing Loki data needs no migration and no database or API surface is involved.

## 6. Request correlation and telemetry

The host registers the ServiceMantle composition (`src/Host/ServiceMantleComposition.cs`): a fixed service identity, the request correlation middleware as the first HTTP middleware, and the base OpenTelemetry instrumentation with **no exporter**.

### 6.1 Correlation ID

Every HTTP response — API success and error envelopes (400/401/403/500 included), the SPA and static assets, dev Swagger, and `/health` — carries an `x-correlation-id` response header:

- An inbound `x-correlation-id` request header is reused verbatim only when it is the **single** header value, is 1–64 characters long, starts with an ASCII letter or digit, and contains only ASCII letters, digits, `.`, `_`, or `-`.
- Missing, empty, whitespace, illegal, comma-joined, repeated, or overlong inputs are discarded as a whole (never trimmed or partially reused) and replaced by a generated 32-character lowercase hexadecimal id. Rejected values are not logged.
- The same resolved id is published to the response header and to the request log scope (`CorrelationId` field), so log lines emitted while handling the request can be joined with the caller's value.
- The id is a log-correlation value only: it is not unique, unguessable, or authenticated, and must never be used for authorization, idempotency, or replay protection.

The hosted-login slice's `QuaesturaAdminOidc` named client (the OpenID Connect backchannel)
explicitly opts into `AddServiceMantleCorrelationIdPropagation` for the configured internal SignaCore
authority. It preserves the hardened transport: no redirects, no cookies, a 30-second timeout with
timeout normalization, the sensitive-request marker, HTTP logger removal and span filtering.
Request-bound sends carry the middleware-resolved ID; an explicit outgoing header is preserved once, concurrent pooled sends read their own context, and background sends without HttpContext do not invent an ID. Consul, S3 and the independent JWT discovery backchannel do not opt in. This is not a global header policy; destination and redirect trust remain the caller’s responsibility. All direct ServiceMantle packages use official `0.3.1`, with no configuration/data migration; rollback deploys the previous code with its matching package set.

### 6.2 Service identity and log scope

The ServiceMantle service id is `quaestura` (lowercase, deliberately distinct from the fixed Loki stream label `Quaestura`). `InstanceId.CreateRandom` creates the instance id `quaestura-{32-hex}` and is regenerated on every host start; it is not a persistent identity. The service version resolves from the entry assembly informational version. Request scopes carry `ServiceName`, `ServiceVersion`, `InstanceId`, and `CorrelationId`. These scopes flow through the shared ServiceMantle logging pipeline (§5): startup logs receive the identity fields from an explicit `ServiceLogContext` scope, and request logs from the correlation middleware's request scope.

### 6.3 Telemetry and sensitive headers

The base instrumentation (ASP.NET Core incoming requests, outgoing `HttpClient` calls, .NET runtime metrics) is registered without any exporter, so telemetry stays in-process and no external collector endpoint is contacted. No bootstrap file is written (`quaestura.bootstrap.json` never appears), and no installation state is tracked. The safe request-header projector denies `X-Admin-AppSecret` in addition to the built-in authentication, cookie, and API-key header names; no automatic request-header logging is enabled.

Reverting this wiring removes the response header and the observability registrations; there is no schema, migration, or persisted state to roll back.

## 7. Dependencies

| Dependency | Required | Behavior on startup failure |
|------|----------|--------------|
| PostgreSQL | Required | The service fails to start if the connection fails (`SharedPostgreSqlConnectionStringFactory` cannot build a connection string or the database is unreachable) |
| SeaweedFS | Yes (image features) | Starts successfully; image features are unavailable and a Warning is logged |
| SignaCore | Yes (JWT validation) | Starts successfully, but every endpoint that requires authentication returns 401 (OIDC discovery fails, so the signing keys cannot be fetched) |

## Hosted-login rollout

The admin sign-in runs on the framework's own OpenID Connect handler
(`Microsoft.AspNetCore.Authentication.OpenIdConnect`); the former
`SignaCore.Client.AspNetCore` client package is removed. Follow
[Authentication §7](./Authentication.md#7-hosted-administrator-login) for Confidential/Code/PKCE
registration, PerApplication audience, exact callback/PostLogout URIs, and every `AdminOidc` key.
Nonblank Authority, ClientId, ClientSecret and RedirectUri always register the slice; the old
Enabled key has no effect. Inject `AdminOidc__ClientSecret` through environment or Consul, never
image layers or committed settings. `start.sh` does not map hosted keys: use the existing Consul
configuration source or explicit container environment injection. Remove obsolete password keys.

Upstream sign-out is the standard RP-initiated logout: the SignaCore server must run **0.1.23 or
later** so its Discovery document publishes `end_session_endpoint` (older authorities leave every
logout local-only). Browsers must return the framework's one-time correlation/nonce cookies on the
callback; do not strip `Set-Cookie` headers or rewrite the callback path at the proxy. The handler
keeps an explicit 30-second clock tolerance. The swap carries no database, configuration, or
object-storage migration; browsers sign in once more after it (existing tickets are not
compatible across the change).

Use one replica (or share one ASP.NET Core Data Protection key ring across replicas: the session
cookie carries a data-protected ticket reference) and HTTPS termination; the container still
listens on **5007**. The real request
boundary must provide HTTPS semantics for the secure session/antiforgery cookies; keep public
URIs and trusted forwarding consistent with the registered origin. Do not log raw OIDC query URLs
at reverse proxies. Session/logout-return storage is process-local and is lost on restart.
Keep the default `X-SignaCore-CSRF` header and set
`AdminOidc__PostLogoutReturnPath=/login?reason=signed_out`. Validate both public URIs and the role
callback before deployment. Missing configuration displays fixed UI unavailability; it cannot
fall back to passwords. Complete illegal settings refuse startup, even with old Enabled=false.

No database or object-storage migration is needed. Rollback restores a previous whole image
**and its matching configuration**; restoring the password UI requires a pre-#57 image and its
password credentials/switch strategy. Altering the now-ignored Enabled key alone does nothing.
Process-local sessions are lost and users sign in again; never run Down or remove legitimate data.
Existing explicit Bearer API clients and issued tokens remain compatible through original expiry.
Playwright is a dev-only dependency; no Chromium or test fixture ships in the runtime image.
Fake-provider browser tests do not substitute for actual SignaCore image acceptance.

## Pool budget in the launch script

Export `Database__Pool__MaximumSize`, `Database__Pool__MinimumSize` and
`Database__ApplicationName` per service before calling `start.sh`.
For example, a maximum of 6 and minimum of 0 allow one pooled data source per
replica to use up to six physical sessions. Include all replicas and rollout
overlap in the server budget. The script accepts positive maxima and nonnegative
minima in decimal without leading zeros (up to nine digits). Set both together.
Confirm pooling is enabled and inspect the effective settings at startup and in
`pg_stat_activity`. Unset these variables and recreate the container with its
previous configuration to roll back.

The script also passes through the optional `Database__Pool__IdleLifetimeSeconds`
and `Database__Pool__PruningIntervalSeconds`. Use positive decimal integers up
to nine digits. Configure them together, for example 60 and 5. The idle lifetime
must cover the pruning interval. Verify session counts and connection checkout
latency after a burst. Restore the previous settings to roll back.

## Administrator roster recovery

Back up the entire PostgreSQL database and question object bucket before upgrading.
Allow the application to create the separate `quaestura_control` schema. Keep the previous
environment or Consul list for the first startup. After the catalog migration gate, one
transaction seeds the effective list if empty. Check the administrator page against the old
list and remove obsolete bootstrap entries. The menu requires a verified hosted admin session.
An independently authorized hosted administrator can register their own subject in an empty
roster. Editing a populated roster also requires current membership.

Restore all schemas, question objects and the original identity subjects in isolation.
Keep the issuer, audience and application registration. Provision new database and object
credentials, a replacement OIDC client secret and fresh cookie protection. Remove old
sessions and require fresh sign-in. The roster and audit survive without the old configuration
file or keys. Verify a permitted and denied callback, hosted sign-in and an authenticated image
read before reopening. Reconcile grants and revocations after the snapshot. Already issued
tokens and sessions may retain their role until expiry. To roll back, copy the current list
into the old deployment inputs before running the previous image. Leave the control schema intact.
