# KnowledgeHub AI — Backend (KnowledgeBase-BackEnd)

The AI-Powered Knowledge Transfer Assistant API. It is built with ASP.NET Core on .NET 10 as a Clean Architecture modular monolith.

| Project | Responsibility |
|---|---|
| `KnowledgeBase.Domain` | Entities, aggregates, value objects, domain events, rules. Has no dependencies. |
| `KnowledgeBase.Application` | CQRS commands and queries, validators, pipeline behaviors (logging, audit, validation), RAG prompt/citation logic, and the abstractions it needs. |
| `KnowledgeBase.Persistence` | EF Core 10 on SQL Server, schemas `auth/core/kb/chat/kt/learn/ai/ops`, Dapper job store and outbox, SQL objects script, seed data. |
| `KnowledgeBase.Infrastructure` | Identity and JWT, Groq chat client, embedding providers, document extraction and chunking, vector index, AI agents and workflows, background worker, file storage, export to DOCX/MD. |
| `KnowBase.API` | REST `/api/v1`, NDJSON chat streaming, SignalR hub `/hubs/knowledge`, ProblemDetails, rate limits, health checks. |
| `KnowledgeBase.Tests` | NUnit + Moq tests for the domain, application, infrastructure and architecture rules. |

## Prerequisites

- .NET 10 SDK
- SQL Server Express **LocalDB** (it is installed with Visual Studio; check with `sqllocaldb info`)
- Node 20+ for the client app (`../KnowBase-ClientApp`)
- A **Groq API key** (free): https://console.groq.com/keys
- A **Nomic Atlas API key** for embeddings (free tier): https://atlas.nomic.ai. This is optional; see "Embeddings" below.

## First run

```powershell
cd KnowledgeBase-BackEnd
./scripts/setup.ps1 -GroqKey "gsk_..." -NomicKey "nk-..." -AdminPassword "YourStr0ng!Pass"
dotnet run --project KnowBase.API          # http://localhost:5181  (https 7181)
```

Without the script, set the secrets yourself:

```powershell
cd KnowBase.API
dotnet user-secrets set "Ai:Chat:ApiKey"       "gsk_..."
dotnet user-secrets set "Ai:Embedding:ApiKey"  "nk-..."
dotnet user-secrets set "Jwt:SigningKey"       "<random 48+ byte base64>"
dotnet user-secrets set "Seed:AdminPassword"   "YourStr0ng!Pass"
```

On the first start the API does the following:

1. Creates the `KnowledgeBase` database on `(LocalDB)\MSSQLLocalDB`. It uses `EnsureCreated`, or applies migrations if any exist.
2. Runs the embedded `Scripts/001_SqlObjects.sql`. This creates `usp_ClaimNextJob`, `usp_RecoverExpiredJobs`, `usp_PurgeExpiredAudit`, `vw_ProjectReadiness`, `vw_OnboardingProgress` and `vw_JobHealth`.
3. Seeds the global roles (Admin, Auditor, Operator, User) with their permission claims, the project roles, the default prompt versions and the active embedding profile.
4. Seeds the admin account **prabhav.admin@yash.com**. If `Seed:AdminPassword` is empty, the password is `Admin@12345!`. Change it after you sign in.

Then start the client:

```powershell
cd ../KnowBase-ClientApp
npm install
npm run dev        # http://localhost:5173 — proxies /api, /hubs, /health to :5181
```

### Registration flow in development

A new user registers, confirms their email, waits for admin approval and then signs in. No real email is sent. Confirmation, reset and approval emails are written as `.html` files to `KnowBase.API/App_Data/mail/`; open the newest file and click the link. To turn either step off, set `Auth:RequireConfirmedEmail` or `Auth:RequireAdminApproval` to `false`.

## AI configuration

| Setting | Default | Notes |
|---|---|---|
| `Ai:Chat` | Groq `llama-3.3-70b-versatile` | OpenAI-compatible endpoint, SSE streaming, JSON mode for agents, retries on 429/5xx, concurrency limiter. |
| `Ai:Embedding:Provider` | `Nomic` (`nomic-embed-text-v1.5`, 768-dim) | Other values: `OpenAICompatible` (any `/embeddings` endpoint), `HuggingFace` (Inference API), `Local` (offline hashing embedder). |

Groq does not offer an embeddings API. Embeddings therefore use a free external provider. If no embedding key is set, the API logs a warning and uses the **Local** provider, so the system still works offline, with weaker semantic recall. Retrieval is hybrid: vector score plus a lexical fallback.

When you change the provider, model or dimensions, a new `EmbeddingProfile` is created and all ready document versions are queued for re-indexing automatically.

## Background processing

- **Jobs:** durable jobs are stored in `ops.Jobs`. Each job has a lease, a fencing token, retries with exponential backoff and cooperative cancellation. They run inside the API when `Jobs:RunInApi=true`; the API uses `JobProcessorService`.
- **Pipelines:** document ingestion runs extract → normalize → redact secrets → chunk (heading-aware, 500 tokens with 75 overlap) → embed → index. KT summaries, artifact generation, onboarding plans, assessments and gap analysis run as multi-step agent workflows.
- **Outbox:** domain events are written in the same transaction as the change, then published by `OutboxDispatcherService` to SignalR (`jobUpdated`, `projectEvent`).
- **Maintenance:** recovers expired leases, purges expired audit and refresh tokens, and removes orphaned files.

## Tests

```powershell
dotnet test KnowledgeBase.slnx
```

## Optional: EF migrations instead of EnsureCreated

```powershell
./scripts/migrate.ps1 -Name Initial -DropFirst
```

After this the API runs `Migrate()` on startup. `scripts/reset-db.ps1` drops the database so it can be recreated.

## Endpoints (summary)

All endpoints are versioned in the URL: `/api/v1/...`. Each response carries an `api-supported-versions` header. To add v2, add `"v2"` to `ApiDocs.Versions` in `Program.cs` and mark the new controllers or actions `[ApiVersion("2.0")]`. Swagger then shows a version picker.

## Swagger (with login)

- In Development Swagger is on: `https://localhost:<port>/swagger`. Outside Development, set `Swagger:Enabled=true` to turn it on.
- Click **Authorize** and use the **oauth2 (password)** section: enter email and password, leave client id/secret empty, then **Authorize**. Swagger calls `POST /api/v1/auth/token` and attaches the bearer token to every request. The token is kept across page reloads.
- Alternatively, call `POST /api/v1/auth/login`, copy `accessToken`, and paste it into the **Bearer** section.
- Every endpoint is documented with summaries, parameters, request/response schemas, status codes and `application/problem+json` errors.

## Lists: paging, sorting, filtering

Every list endpoint returns `{ items, page, pageSize, total, totalPages }` and takes the same query parameters:

| Parameter | Example | Notes |
|---|---|---|
| `page` | `page=2` | 1-based |
| `pageSize` | `pageSize=50` | 1–200 (audit: up to 500) |
| `sort` | `sort=-updatedUtc,name` | comma-separated; `-` = descending |
| `search` | `search=deploy` | free text across the endpoint's searchable columns |
| `filter` | `filter=status:eq:Ready&filter=updatedUtc:gte:2026-12-01` | repeatable; `field:op:value` |

Filter operators are `eq`, `neq`, `contains`, `startswith`, `gt`, `gte`, `lt`, `lte`, `in` (values separated by `|`, e.g. `status:in:Open|InProgress`), `isnull` and `notnull`. Unknown fields or operators return `400` with `code=validation_failed` and a message that lists the allowed columns.

The React `DataTable` component (`src/shared/table`) uses exactly this contract, so every table has header sorting, per-column filters, a global search and server-side paging.

## Project access (request → approve)

1. After sign-in the dashboard shows how many projects the user can access and how many more can be requested (`GET /me/access-summary`).
2. **Explore projects** (`GET /project-catalog`) lists every active project with only its name, description and counts. Documents, KT sessions and chat stay hidden until the user is a member.
3. The user clicks **Request access** (`POST /projects/{id}/access-requests`) with a role (Learner, Viewer or Contributor) and an optional message. Project owners and managers are emailed.
4. An owner, manager or administrator opens **Access requests** (`GET /access-requests?scope=decide`) and approves (optionally changing the role) or rejects with a note (`POST /access-requests/{id}/decision`). The requester is emailed and, if approved, becomes a member right away.
5. The requester can cancel a pending request (`DELETE /access-requests/{id}`). Each user can have only one pending request per project; the database enforces this with a filtered unique index.

Global account approval (an administrator approving a newly registered user) still applies before any of this.

## One identity across hosts and instances

- ASP.NET Core Identity on EF Core (`auth.*` tables) is the single user store.
- Data Protection keys are stored in SQL (`ops.DataProtectionKeys`). Every API instance, and every restart, can therefore read the same cookies and tokens. There are no per-machine key files.
- Access tokens carry a security-stamp fingerprint (`sstamp`). Changing a password, deactivating a user or changing their roles invalidates their old tokens within 30 seconds on every instance.
- Refresh tokens rotate on each use and are scoped to `/api/v1/auth`. `GET /auth/sessions` lists a user's sessions and `POST /auth/sessions/revoke-others` signs out all their other devices.
- Behind a reverse proxy, set `ReverseProxy:Enabled=true` and list the proxy IPs in `ReverseProxy:KnownProxies` so client IPs, rate limits and HTTPS detection work.

## Sample data

In Development `Seed:DemoData=true` creates the following, once and idempotently:

- Three projects: DEMO-PAY, DEMO-HR and DEMO-IOT.
- Six indexed markdown documents.
- Three KT sessions, two of them with approved transcripts.
- Knowledge gaps and two pending access requests.

These demo accounts are created, all with password `Demo@12345!` (override it with `Seed:DemoPassword`):

| Email | Purpose |
|---|---|
| priya.manager@demo.knowledgehub.local | Owner/manager of projects; approves access requests |
| arjun.contributor@demo.knowledgehub.local | Contributor |
| neha.learner@demo.knowledgehub.local | Learner; has a pending request for DEMO-HR |
| rohan.newjoiner@demo.knowledgehub.local | New joiner; only sees the catalog; pending request for DEMO-PAY |
| anita.auditor@demo.knowledgehub.local | Global Auditor role |
| vikram.operator@demo.knowledgehub.local | Global Operator role (jobs) |
| sara.pending@demo.knowledgehub.local | Registered but not yet approved by an admin |

The demo seeder never runs in Production.

## AI troubleshooting ("AI is not responding")

1. Sign in as admin in Swagger and call `GET /api/v1/admin/ai/diagnostics`. It sends one tiny request to the chat model and one to the embedding provider, then returns `ok`, latency, and the provider's exact error (HTTP status and body).
2. Common results:
   - `ai_auth`: the key is wrong or revoked. Re-set it with `dotnet user-secrets set "Ai:Chat:ApiKey" "..."`.
   - `ai_model_not_found`: the model name in `Ai:Chat:Model` has been retired by Groq. Pick a current model from the Groq console.
   - `ai_rate_limited`: wait, or use a smaller or faster model.
   - Embeddings failing: documents stay "Processing/Failed" and chat has no context. Fix the embedding key, then use **Reindex**.
3. The chat UI now shows the reason instead of a silent stop, and the API log includes the provider's response body.

## Production configuration (no cloud dependency)

The API runs on plain Windows/IIS or Linux (systemd + Nginx/Apache) with any SQL Server 2019+ instance. There is no Azure or Docker dependency. Secrets come from environment variables (or user-secrets in development), never from `appsettings*.json`:

```
ASPNETCORE_ENVIRONMENT=Production
ConnectionStrings__DefaultConnection=Server=...;Database=KnowledgeHub;User Id=...;Password=...;Encrypt=True;TrustServerCertificate=False
Jwt__SigningKey=<64+ random characters>
Ai__Chat__ApiKey=<groq key>
Ai__Embedding__ApiKey=<gemini key>
Seed__AdminPassword=<first admin password>
Email__Provider=Smtp
Email__Host=smtp.yourcompany.com
Email__Password=<smtp password>
Client__BaseUrl=https://kt.yourcompany.com   # used for CORS and the links in emails
```

Startup fails fast if the signing key is the development key, or if no admin password is set on an empty database. Production defaults:

- HSTS and HTTPS redirect.
- Strict security headers.
- Swagger off.
- Rate limiting.
- `problem+json` errors with correlation ids and no stack traces.
- Graceful 30-second shutdown so background jobs can finish.

Build the frontend with `npm run build` and serve `dist/` from the same origin through the reverse proxy, with `/api` and `/hubs` routed to the API.

### Route list

`/api/v1/auth/*`, `/me`, `/projects`, `/projects/{id}/members`, `/documents` (upload, versions, chunks, source, revoke), `/chat` (conversations, NDJSON `POST …/chat/stream`, feedback), `/kt-sessions` (transcripts, summarize), `/artifacts` (generate, review, export), `/onboarding`, `/assessments` and `/attempts`, `/knowledge-gaps`, `/reports` (+ CSV), `/jobs` (retry, cancel), `/admin/users|roles|audit`, `/health/live`, `/health/ready`, and the SignalR hub `/hubs/knowledge`. New in this version: `/project-catalog`, `/access-requests`, `/me/access-summary`, `/auth/token`, `/auth/change-password`, `/auth/sessions` and `/admin/ai/diagnostics`. The OpenAPI document is at `/openapi/v1.json`.

## Where this differs from the design documents

| Document says | Implemented | Why |
|---|---|---|
| Angular frontend | React 19 + Redux Toolkit + React Router 7 (Vite) | Your requested stack. It keeps the same feature/facade structure. |
| Ollama / local LLM | Groq API | Your requested stack. The chat model sits behind `IChatModel`, so the provider can be swapped. |
| Qdrant vector DB | Vectors stored in `kb.ChunkEmbeddings.Vector` (varbinary) and ranked in memory by `SqlVectorIndex` | Avoids an extra server on LocalDB. `IVectorIndex` keeps Qdrant pluggable later. Suitable for tens of thousands of chunks per project. |
| Microsoft Agent Framework | In-house sequential agent runner (step budgets, token budgets, JSON repair, validation agent) | No preview dependency. Every step is recorded in `ai.AgentExecutions`. |
| Schema | Extra columns: `ChunkEmbeddings.Vector`, `WorkflowRuns.InputJson/ResultJson`, `Jobs.Stage`, `GeneratedArtifacts.ReviewComment`, `KnowledgeGaps.ResolutionNote`, `Questions.Explanation` | Needed by the features above. |
| Application has no EF dependency | Application references EF Core abstractions through `IApplicationDbContext` | A pragmatic CQRS choice that avoids a repository per aggregate. Architecture tests still block Infrastructure/API references. |
