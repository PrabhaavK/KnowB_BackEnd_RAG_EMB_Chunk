<div align="center">

# KnowledgeBaseAI

### AI-Powered Knowledge Transfer Assistant (KnowledgeHub AI)

Turn project documents, KT sessions and tribal knowledge into a searchable, **cited** AI assistant, with onboarding plans, assessments and knowledge-gap tracking.

![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![React](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=black)
![Vite](https://img.shields.io/badge/Vite-8-646CFF?logo=vite&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL%20Server-LocalDB-CC2927?logo=microsoftsqlserver&logoColor=white)
![Groq](https://img.shields.io/badge/LLM-Groq%20Llama%203.3%2070B-F55036)
![Embeddings](https://img.shields.io/badge/Embeddings-Gemini%20%7C%20Nomic%20%7C%20HF%20%7C%20Local-4285F4)
![Architecture](https://img.shields.io/badge/Architecture-Clean%20%2B%20CQRS-0f766e)

</div>

---

## Table of contents

- [Why this project](#why-this-project)
- [Key features](#key-features)
- [Architecture](#architecture)
- [Tech stack](#tech-stack)
- [Repository structure](#repository-structure)
- [Getting started](#getting-started)
- [Configuration](#configuration)
- [How RAG works here](#how-rag-works-here)
- [Database](#database)
- [Screens](#screens)
- [API overview](#api-overview)
- [Testing](#testing)
- [Design decisions](#design-decisions)
- [Roadmap](#roadmap)

---

## Why this project

When people roll off a project, their knowledge usually leaves with them. Handover documents go stale, KT recordings are never rewatched, and new joiners ask the same questions again.

**KnowledgeBaseAI** collects that knowledge in one place and makes it usable:

- **Ask** questions in plain English and get answers grounded in project documents, with clickable citations to the exact source passage.
- **Generate** KT summaries, runbooks and handover documents from uploaded material.
- **Onboard** new members with AI-generated plans and evidence-based assessments.
- **Find gaps**: topics the knowledge base cannot answer yet, before they become production incidents.

---

## Key features

| Area | What it does |
|---|---|
| 🔐 **Identity & access** | JWT access tokens + rotating HttpOnly refresh cookie, email confirmation, admin approval, global roles (Admin / Auditor / Operator / User) and per-project roles (Owner / Manager / Contributor / Learner / Viewer) |
| 📁 **Projects** | Project workspaces, membership management, readiness overview |
| 📄 **Document ingestion** | Upload PDF / DOCX / TXT / MD, versioning, text extraction, heading-aware chunking, secret redaction, embedding and indexing as a durable background job with live progress |
| 💬 **Grounded chat (RAG)** | Hybrid retrieval (vector + lexical), streamed answers, `[n]` citations validated against retrieved evidence, source viewer, feedback |
| 🎙️ **KT sessions** | Record sessions and transcripts, AI-generated KT summaries |
| 🧾 **Artifacts** | AI-generated runbooks / handover docs / FAQs with review workflow and export to DOCX / Markdown |
| 🧭 **Onboarding** | AI-generated onboarding plans with tasks linked to source documents and progress tracking |
| 📝 **Assessments** | AI-generated multiple-choice questions with evidence links, builder, publish workflow, attempts and results |
| 🕳️ **Knowledge gaps** | AI gap analysis, severity, ownership and resolution tracking |
| 📊 **Reports** | Readiness, usage, grounded-answer rate, onboarding and assessment outcomes, CSV export |
| 🛠️ **Operations** | Durable SQL job queue (leases, retries, cancellation), transactional outbox, SignalR real-time updates, audit log, health checks |

---

## Architecture

```mermaid
flowchart LR
    subgraph Client["KnowBase-ClientApp (React 19 + Vite)"]
        UI[Pages & Components] --> Store[Redux Toolkit]
        Store --> HTTP[API client<br/>JWT + refresh]
        Store --> RT[SignalR client]
    end

    subgraph API["KnowBase.API (.NET 10)"]
        C[Controllers /api/v1] --> D[CQRS Dispatcher<br/>Logging → Audit → Validation]
        Hub[SignalR Hub /hubs/knowledge]
    end

    subgraph Core["Application + Domain"]
        D --> H[Handlers]
        H --> Dom[Domain entities & rules]
    end

    subgraph Infra["Infrastructure + Persistence"]
        H --> EF[(EF Core + Dapper)]
        W[Background worker<br/>Jobs · Outbox · Maintenance] --> Ing[Ingestion pipeline]
        W --> Ag[AI agent workflows]
        Ing --> Emb[Embedding service]
        Ag --> LLM[Groq chat model]
        H --> Ret[Hybrid retriever]
        Ret --> Emb
    end

    HTTP --> C
    RT --> Hub
    EF --> DB[(SQL Server<br/>KnowledgeHub)]
    Emb -.-> ExtE[Gemini / Nomic / HF<br/>or Local fallback]
    LLM -.-> Groq[Groq API]
```

**Backend layers (Clean Architecture modular monolith):**

```
KnowBase.API  →  KnowledgeBase.Infrastructure  →  KnowledgeBase.Application  →  KnowledgeBase.Domain
                 KnowledgeBase.Persistence      ↗
```

- **Domain** has no dependencies: entities, aggregates, value objects, domain events and business rules.
- **Application** contains the use cases as CQRS commands and queries, with validators and pipeline behaviors.
- **Persistence and Infrastructure** implement the Application's interfaces: database, AI providers, files, identity and workers.
- **API** is a thin HTTP / SignalR layer.

---

## Tech stack

| Layer | Technology |
|---|---|
| Frontend | React 19, Vite, Redux Toolkit, React Router 7, SignalR client, marked + DOMPurify |
| Backend | ASP.NET Core (.NET 10), custom CQRS dispatcher, ASP.NET Identity, JWT Bearer, SignalR, Serilog, OpenAPI + Swagger UI |
| Data | SQL Server (LocalDB for development), EF Core 10, Dapper |
| LLM | Groq (`llama-3.3-70b-versatile`) through its OpenAI-compatible API, with streaming and JSON mode |
| Embeddings | Pluggable: Google Gemini `gemini-embedding-001` (768-d), Nomic, Hugging Face, any OpenAI-compatible endpoint, or offline Local hashing fallback |
| Vector search | Vectors stored in SQL Server (`kb.ChunkEmbeddings`), in-memory cosine ranking + lexical hybrid |
| Documents | PdfPig (PDF), DocumentFormat.OpenXml (DOCX) |
| Tests | NUnit, Moq |

---

## Repository structure

```
KnowledgeBaseAI/
├── KnowBase-ClientApp/                # React SPA
│   ├── src/
│   │   ├── app/                       # Routes, store, theme
│   │   ├── core/                      # API client, auth token store, SignalR
│   │   ├── store/                     # Global slices (auth, app, project context)
│   │   ├── shared/                    # UI components, hooks, utils
│   │   ├── layout/                    # App shell, navigation
│   │   └── features/                  # auth, dashboard, projects, documents, chat, kt,
│   │                                  # artifacts, onboarding, assessments, gaps,
│   │                                  # reports, jobs, administration, profile, errors
│   ├── index.html
│   ├── package.json
│   └── vite.config.js
│
└── KnowledgeBase-BackEnd/             # .NET 10 solution
    ├── KnowBase.API/                  # Controllers, SignalR hub, middleware, Program.cs
    ├── KnowledgeBase.Application/     # CQRS features, abstractions, RAG logic
    ├── KnowledgeBase.Domain/          # Entities, enums, events, value objects
    ├── KnowledgeBase.Infrastructure/  # AI, agents, ingestion, identity, workers
    ├── KnowledgeBase.Persistence/     # DbContext, EF configurations, SQL scripts, job store
    ├── KnowledgeBase.Tests/           # Unit and architecture tests
    ├── scripts/                       # setup.ps1, migrate.ps1, reset-db.ps1
    └── KnowledgeBase.slnx
```

---

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js 20+](https://nodejs.org/)
- SQL Server **LocalDB** (installed with Visual Studio; check with `sqllocaldb info`)
- A free **Groq API key** from https://console.groq.com/keys
- A free **Gemini API key** from https://aistudio.google.com/apikey (optional; without it the app uses offline Local embeddings)

### 1. Clone

```bash
git clone https://github.com/PrabhaavK/KnowledgeBaseAI.git
cd KnowledgeBaseAI
```

### 2. Configure secrets (never commit keys)

```powershell
cd KnowledgeBase-BackEnd/KnowBase.API
dotnet user-secrets set "Ai:Chat:ApiKey"      "gsk_your_groq_key"
dotnet user-secrets set "Ai:Embedding:ApiKey" "your_gemini_key"
dotnet user-secrets set "Seed:AdminPassword"  "YourStr0ng!Pass"
cd ..
```

### 3. Run the API

```powershell
dotnet build
dotnet run --project KnowBase.API
```

On the first start the API:
- creates the **KnowledgeHub** database with 38 tables across 8 schemas
- applies the stored procedures and views
- seeds the roles, the prompts, the embedding profile and the admin account

| URL | Purpose |
|---|---|
| http://localhost:5181/swagger | Swagger UI (Development) |
| http://localhost:5181/health/ready | Readiness check |

### 4. Run the client

```powershell
cd ../KnowBase-ClientApp
npm install
npm run dev
```

Open **http://localhost:5173** and sign in with the seeded admin account.

> In development, emails (verification, password reset) are written as `.html` files to `KnowBase.API/App_Data/mail/` instead of being sent. Set `Email:Provider` to `Smtp` to send real mail.

---

## Configuration

Main settings live in `KnowBase.API/appsettings.json`. **Secrets belong in user-secrets or environment variables, never in this file.**

```jsonc
"ConnectionStrings": {
  "DefaultConnection": "Server=(LocalDB)\\MSSQLLocalDB;Database=KnowledgeHub;Trusted_Connection=True;MultipleActiveResultSets=true;TrustServerCertificate=True"
},
"Ai": {
  "Chat":      { "Provider": "Groq", "Model": "llama-3.3-70b-versatile", "ApiKey": "" },
  "Embedding": { "Provider": "Gemini", "Model": "gemini-embedding-001", "Dimensions": 768, "ApiKey": "" }
}
```

| Embedding provider | `Provider` value | Notes |
|---|---|---|
| Google Gemini | `Gemini` | Free tier; 768-d via Matryoshka truncation |
| Nomic Atlas | `Nomic` | `nomic-embed-text-v1.5` |
| Hugging Face | `HuggingFace` | Requires Inference Provider credits |
| OpenAI-compatible | `OpenAICompatible` | Any `/embeddings` endpoint (set `BaseUrl`) |
| Offline | `Local` | No key, no network; lexical-quality retrieval |

When you change the embedding provider or model, every document is **re-indexed automatically** on the next start.

---

## How RAG works here

```mermaid
sequenceDiagram
    participant U as User
    participant API as API
    participant R as Retriever
    participant E as Embeddings
    participant DB as SQL Server
    participant L as Groq LLM

    U->>API: Ask a question
    API->>E: Embed query
    API->>R: Hybrid search (vector + lexical)
    R->>DB: Load project chunk vectors
    R-->>API: Top evidence chunks
    API->>L: Grounded prompt with <evidence>
    L-->>API: Streamed answer with [n] markers
    API->>API: Validate and renumber citations
    API-->>U: Answer + clickable sources
```

**Safety measures:**
- **Prompt-injection hardening:** evidence is wrapped in escaped delimiters.
- **Citation validation:** markers that point to no retrieved evidence are removed.
- **Secret redaction:** API keys, passwords and connection strings are redacted before indexing.
- **No silent answers:** if the evidence is too weak, the assistant says it doesn't know.

---

## Database

**38 tables across 8 schemas**, plus stored procedures and views for the job queue and reporting.

| Schema | Purpose |
|---|---|
| `auth` | Users, roles, claims, refresh tokens (ASP.NET Identity) |
| `core` | Projects, members, project roles, user preferences |
| `kb` | Documents, versions, chunks, embeddings, embedding profiles |
| `chat` | Conversations, messages, citations |
| `kt` | KT sessions, participants, transcripts |
| `learn` | Onboarding plans and tasks, assessments, questions, attempts |
| `ai` | Workflow runs, agent executions, prompt versions, artifacts, knowledge gaps |
| `ops` | Jobs, outbox events, audit logs |

---

## Database: how it is created

The database is created automatically when the API starts (`KnowledgeBase.Persistence/DatabaseInitializer.cs`).
Nothing needs to be run by hand. Startup does three things, in this order:

1. **Tables from the C# model (code-first).**
   All tables are defined by the entity classes and their mappings in `KnowledgeBase.Persistence/Configurations`.
   On an empty database, EF Core `EnsureCreated` builds them. If EF migrations are added later, migrations are used instead.
   `EnsureCreated` does nothing on a database that already has tables, so it never adds new tables or columns to an existing database.

2. **`Scripts/000_SchemaUpgrades.sql`: tables managed by SQL script.**
   | Table | Purpose | Also in the C# model? |
   |---|---|---|
   | `core.ProjectAccessRequests` | Users request access to a project; owners approve or reject. One pending request per user and project. | Yes. The script adds it to databases created before this feature. |
   | `ops.DataProtectionKeys` | ASP.NET Core Data Protection key ring. Keeps login cookies and email/reset tokens valid across restarts and multiple API instances. Read and written by `SqlDataProtectionKeyRepository`. | No. It exists only in this script. |

   Every statement checks `IF OBJECT_ID(...) IS NULL`, so the script is safe to run on every startup and on any database.

3. **`Scripts/001_SqlObjects.sql`: stored procedures and views (hand-written SQL),** recreated on every startup with `CREATE OR ALTER`:
   - `ops.usp_ClaimNextJob`, `ops.usp_RecoverExpiredJobs`, `ops.usp_PurgeExpiredAudit`
   - `core.vw_ProjectReadiness`, `learn.vw_OnboardingProgress`, `ops.vw_JobHealth`

The scripts are embedded in the Persistence assembly (`<EmbeddedResource Include="Scripts\*.sql" />`) and run in file-name order.

### Schemas
| Schema | Contents |
|---|---|
| `auth` | Users, roles, claims, refresh tokens (ASP.NET Core Identity) |
| `core` | Projects, members, roles, access requests, user preferences |
| `kb` | Documents, versions, text chunks, embeddings (vectors) |
| `chat` | Conversations, messages, citations |
| `ai` | Prompt versions, agent runs, generated artifacts, knowledge gaps |
| `learn` | Onboarding plans and assessments |
| `ops` | Background jobs, audit log, Data Protection keys |

### Where uploaded files are stored
Uploaded files are **not** stored in the database. They are saved on disk under `Storage:RootPath`
(default `KnowBase.API/App_Data/files`, not committed to git). The database holds the document record,
the extracted text chunks (`kb.DocumentChunks`) and the embeddings (`kb.ChunkEmbeddings`).

### Changing the schema
- **New table or column used by EF:** add it to the entity and its configuration. For existing databases, also add an
  idempotent `IF ... IS NULL` block to `000_SchemaUpgrades.sql` (or switch to EF migrations, see below).
- **New view or stored procedure:** add a `CREATE OR ALTER` statement to `001_SqlObjects.sql`.
- **Starting from scratch:** point `ConnectionStrings:DefaultConnection` at a new database name and start the API.


----



## Screens

36 wireframed screens, including:

- **Authentication:** login, registration, email verification, password reset
- **Dashboard and projects:** overview, members, readiness
- **Documents:** list, upload with progress, detail with versions and chunks, source viewer
- **Chat:** streaming answers with citations and source preview
- **Knowledge transfer:** KT sessions, transcripts, AI summaries
- **Artifacts:** generate, review and export
- **Onboarding:** plans and task tracking
- **Assessments:** builder, taking an assessment, results with source-linked feedback
- **Knowledge gaps:** analysis and resolution workflow
- **Reports:** analytics with CSV export
- **Administration:** users, roles and permissions, audit logs
- **Profile and preferences:** light / dark theme

> 📸 Add screenshots to a `docs/screenshots/` folder and reference them here.

---

## API overview

All endpoints are versioned under `/api/v1`. The full interactive documentation is at `/swagger`.

| Area | Endpoints |
|---|---|
| Auth | `/auth/register`, `/auth/confirm-email`, `/auth/resend-confirmation`, `/auth/login`, `/auth/refresh`, `/auth/logout`, `/auth/forgot-password`, `/auth/reset-password` |
| Me | `/me`, `/me/profile`, `/me/preferences`, `/me/change-password` |
| Projects | `/projects`, `/projects/{id}/members`, `/projects/{id}/reports` |
| Documents | `/projects/{id}/documents` (upload, new versions, publish, source, reindex, delete), `/projects/{id}/versions/{versionId}/chunks` |
| Chat | `/projects/{id}/conversations`, `/projects/{id}/chat` (streams NDJSON) |
| Knowledge transfer | `/projects/{id}/kt-sessions`, `/projects/{id}/artifacts` |
| Learning | `/projects/{id}/onboarding`, `/projects/{id}/assessments`, `/projects/{id}/attempts`, `/projects/{id}/knowledge-gaps` |
| Operations | `/jobs`, `/admin/users`, `/admin/roles`, `/admin/audit` |
| Real-time | SignalR hub `/hubs/knowledge` (`jobUpdated`, `projectEvent`) |

---

## Testing

```powershell
cd KnowledgeBase-BackEnd
dotnet test KnowledgeBase.slnx
```

The tests cover domain rules, application validators, chunking, document extraction, embeddings, vector encoding, structured-output parsing, job error classification and architecture dependency rules.

---

## Design decisions

| Decision | Reason |
|---|---|
| **Vectors in SQL Server** instead of a separate vector DB | No extra infrastructure for development. Search sits behind `IVectorIndex`, so Qdrant or another store can be plugged in later. |
| **Groq** for the LLM | Fast, free-tier friendly, OpenAI-compatible API |
| **Pluggable embeddings** with a Local fallback | The app runs even without an API key or network access |
| **Durable SQL job queue** with leases | Survives restarts with no external broker; jobs retry with backoff |
| **Transactional outbox** | Real-time events are published only after the data is committed |
| **Custom CQRS dispatcher** | Pipeline behaviors (logging, audit, validation) without a third-party mediator |

---

## Roadmap

- [ ] Native SQL Server 2025 `VECTOR` type / Qdrant adapter for large corpora
- [ ] Re-ranking stage for retrieval
- [ ] Hosting guide for IIS / Linux systemd behind a reverse proxy
- [ ] Azure deployment (App Service + Azure SQL + Blob Storage)
- [ ] Teams / Slack integration for asking questions in chat tools
- [ ] Audio transcription for KT recordings

---

<div align="center">

Built by **Prabhav Khalya **

</div>
