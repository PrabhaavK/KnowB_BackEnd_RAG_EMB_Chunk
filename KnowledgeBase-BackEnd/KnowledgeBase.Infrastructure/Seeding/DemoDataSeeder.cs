using KnowledgeBase.Application.Abstractions.Operations;
using KnowledgeBase.Application.Services;
using KnowledgeBase.Domain.Entities.Documents;
using KnowledgeBase.Domain.Entities.KnowledgeTransfer;
using KnowledgeBase.Domain.Entities.Projects;
using KnowledgeBase.Domain.Entities.Workflows;
using KnowledgeBase.Domain.Enums;
using KnowledgeBase.Infrastructure.Identity;
using KnowledgeBase.Persistence;
using KnowledgeBase.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KnowledgeBase.Infrastructure.Seeding;

/// <summary>
/// Optional demo data for testing (Seed:DemoData = true). Idempotent: skipped when the demo projects already exist.
/// Never runs in the Production environment. Documents go through the real ingestion pipeline (jobs), so chat,
/// citations and embeddings can be tested end-to-end once the worker has processed them.
/// </summary>
public sealed class DemoDataSeeder(
    ApplicationDbContext db,
    UserManager<ApplicationUser> users,
    TextDocumentWriter writer,
    JobScheduler scheduler,
    IClock clock,
    IHostEnvironment environment,
    IOptions<SeedOptions> seed,
    ILogger<DemoDataSeeder> logger)
{
    public const string MarkerProjectCode = "DEMO-PAY";

    private sealed record DemoUser(string Key, string Email, string Name, string[] GlobalRoles, bool Active = true);

    private static readonly DemoUser[] DemoUsers =
    [
        new("manager", "priya.manager@demo.knowledgehub.local", "Priya Sharma (Demo Manager)", [SystemRoles.User]),
        new("contributor", "arjun.contributor@demo.knowledgehub.local", "Arjun Mehta (Demo Contributor)", [SystemRoles.User]),
        new("learner", "neha.learner@demo.knowledgehub.local", "Neha Verma (Demo Learner)", [SystemRoles.User]),
        new("newjoiner", "rohan.newjoiner@demo.knowledgehub.local", "Rohan Gupta (Demo New Joiner)", [SystemRoles.User]),
        new("auditor", "anita.auditor@demo.knowledgehub.local", "Anita Rao (Demo Auditor)", [SystemRoles.User, SystemRoles.Auditor]),
        new("operator", "vikram.operator@demo.knowledgehub.local", "Vikram Singh (Demo Operator)", [SystemRoles.User, SystemRoles.Operator]),
        // Registered and email-confirmed, but waiting for admin approval (tests the approval screen).
        new("pending", "sara.pending@demo.knowledgehub.local", "Sara Khan (Demo Pending Approval)", [], Active: false)
    ];

    public async Task SeedAsync(CancellationToken ct)
    {
        var options = seed.Value;
        if (!options.DemoData) return;
        if (environment.IsProduction())
        {
            logger.LogWarning("Seed:DemoData is ignored in the Production environment.");
            return;
        }
        if (await db.Projects.AnyAsync(p => p.Code == MarkerProjectCode, ct))
        {
            logger.LogInformation("Demo data already present; skipping.");
            return;
        }

        var admin = await users.FindByEmailAsync(options.AdminEmail)
                    ?? throw new InvalidOperationException("Seed the admin account before demo data.");
        var password = string.IsNullOrWhiteSpace(options.DemoPassword) ? "Demo@12345!" : options.DemoPassword;

        var ids = new Dictionary<string, Guid>();
        foreach (var u in DemoUsers) ids[u.Key] = await EnsureUserAsync(u, password);

        var now = clock.UtcNow;

        // ── Projects and memberships ──
        var pay = Project.Create("DEMO-PAY", "Payments Platform (Demo)",
            "Card and UPI payment processing: gateway API, settlement batch and reconciliation. Demo data for testing.", admin.Id, now);
        pay.AddMember(ids["manager"], ProjectRoleCodes.Manager, now);
        pay.AddMember(ids["contributor"], ProjectRoleCodes.Contributor, now);
        pay.AddMember(ids["learner"], ProjectRoleCodes.Learner, now);

        var hr = Project.Create("DEMO-HR", "HR Onboarding Portal (Demo)",
            "Employee onboarding portal integrated with the HRMS and Active Directory. Demo data for testing.", admin.Id, now);
        hr.AddMember(ids["manager"], ProjectRoleCodes.Owner, now);

        var iot = Project.Create("DEMO-IOT", "Smart Factory Line Monitoring (Demo)",
            "Machine data collection from PLCs, OEE calculation and dashboards. Demo data for testing.", admin.Id, now);
        iot.AddMember(ids["contributor"], ProjectRoleCodes.Manager, now);
        iot.AddMember(ids["auditor"], ProjectRoleCodes.Viewer, now);

        db.Projects.AddRange(pay, hr, iot);
        await db.SaveChangesAsync(ct);

        // ── Knowledge documents (processed by the ingestion worker) ──
        await AddDocumentAsync(pay.Id, ids["manager"], "Payments Platform – Architecture Overview", Document.Categories.General, "payments-architecture.md", PaymentsArchitecture, now, ct);
        await AddDocumentAsync(pay.Id, ids["contributor"], "Runbook – Failed and Stuck Payments", Document.Categories.General, "payments-runbook.md", PaymentsRunbook, now, ct);
        await AddDocumentAsync(hr.Id, ids["manager"], "HR Portal – System Overview and Integrations", Document.Categories.General, "hr-portal-overview.md", HrOverview, now, ct);
        await AddDocumentAsync(hr.Id, ids["manager"], "HR Portal – Release and Deployment Guide", Document.Categories.General, "hr-release-guide.md", HrRelease, now, ct);
        await AddDocumentAsync(iot.Id, ids["contributor"], "OEE Data Pipeline", Document.Categories.General, "oee-pipeline.md", IotPipeline, now, ct);
        await AddDocumentAsync(iot.Id, ids["contributor"], "Troubleshooting PLC Connectivity", Document.Categories.General, "plc-troubleshooting.md", IotTroubleshooting, now, ct);

        // ── KT sessions: one completed with an approved transcript, one scheduled ──
        await AddKtSessionAsync(pay.Id, ids["manager"], [ids["contributor"], ids["learner"]], "KT: Settlement batch and reconciliation",
            "Walk-through of the nightly settlement batch, reconciliation mismatches and on-call escalation.",
            now.AddDays(-3), PaymentsTranscript, approve: true, ct);
        await AddKtSessionAsync(pay.Id, ids["manager"], [ids["learner"]], "KT: Refund flows and chargebacks",
            "Refund API, partial refunds, chargeback evidence upload.", now.AddDays(4), transcript: null, approve: false, ct);
        await AddKtSessionAsync(iot.Id, ids["contributor"], [ids["auditor"]], "KT: PLC gateway and OEE calculation",
            "How the edge gateway polls PLC tags and how OEE is calculated per shift.", now.AddDays(-1), IotTranscript, approve: true, ct);

        // ── Knowledge gaps and access requests ──
        db.KnowledgeGaps.Add(KnowledgeGap.Create(pay.Id, null, "Disaster recovery for the settlement database",
            "No document explains how to fail over the settlement database or how long recovery takes.", GapSeverity.High, now));
        db.KnowledgeGaps.Add(KnowledgeGap.Create(pay.Id, null, "Chargeback evidence process",
            "The steps and deadlines for uploading chargeback evidence to the acquirer are not documented.", GapSeverity.Medium, now));
        db.KnowledgeGaps.Add(KnowledgeGap.Create(iot.Id, null, "Adding a new machine to the line",
            "Onboarding a new PLC (tag mapping, OEE targets) is only known by one engineer.", GapSeverity.High, now));

        db.ProjectAccessRequests.Add(ProjectAccessRequest.Create(hr.Id, ids["learner"], ProjectRoleCodes.Learner,
            "I am joining the HR portal support rotation next sprint and need the KT material.", now));
        db.ProjectAccessRequests.Add(ProjectAccessRequest.Create(pay.Id, ids["newjoiner"], ProjectRoleCodes.Learner,
            "New joiner on the payments team – please grant access to the knowledge base.", now));
        await db.SaveChangesAsync(ct);

        logger.LogWarning("Demo data seeded: 3 projects, {Users} demo users (password '{Password}'), 6 documents and 3 KT sessions queued for ingestion.",
            DemoUsers.Length, string.IsNullOrWhiteSpace(options.DemoPassword) ? "Demo@12345!" : "<Seed:DemoPassword>");
    }

    private async Task<Guid> EnsureUserAsync(DemoUser u, string password)
    {
        var existing = await users.FindByEmailAsync(u.Email);
        if (existing is not null) return existing.Id;
        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(), UserName = u.Email, Email = u.Email, DisplayName = u.Name,
            EmailConfirmed = true, IsActive = u.Active, CreatedUtc = DateTime.UtcNow, LockoutEnabled = true
        };
        var result = await users.CreateAsync(user, password);
        if (!result.Succeeded)
            throw new InvalidOperationException($"Demo user {u.Email} could not be created: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        if (u.GlobalRoles.Length > 0) await users.AddToRolesAsync(user, u.GlobalRoles);
        return user.Id;
    }

    private async Task AddDocumentAsync(long projectId, Guid userId, string title, string category, string fileName, string text,
        DateTime now, CancellationToken ct)
    {
        var (_, version) = await writer.CreateAsync(projectId, title, category, fileName, text.Trim(), userId, now, ct);
        await db.SaveChangesAsync(ct);
        await scheduler.EnqueueDocumentJobAsync(projectId, userId, JobKind.Ingest, version.Id, now, ct);
        await db.SaveChangesAsync(ct);
    }

    private async Task AddKtSessionAsync(long projectId, Guid hostId, Guid[] participants, string title, string agenda, DateTime start,
        string? transcript, bool approve, CancellationToken ct)
    {
        var session = KtSession.Create(projectId, hostId, title, agenda, start, start.AddHours(1), schedule: true);
        session.SetParticipants(participants);
        db.KtSessions.Add(session);
        await db.SaveChangesAsync(ct);
        if (transcript is null) return;

        session.Complete();
        var (_, version) = await writer.CreateAsync(projectId, $"KT transcript – {title} (r1)", Document.Categories.Transcript,
            $"kt-session-{session.Id}-transcript-r1.txt", transcript.Trim(), hostId, clock.UtcNow, ct);
        await db.SaveChangesAsync(ct);
        var t = session.AddTranscript(version.Id);
        await db.SaveChangesAsync(ct);
        if (!approve) return;
        t.Approve(hostId, clock.UtcNow);
        await scheduler.EnqueueDocumentJobAsync(projectId, hostId, JobKind.Ingest, version.Id, clock.UtcNow, ct);
        await db.SaveChangesAsync(ct);
    }

    // ───────────── Demo content ─────────────

    private const string PaymentsArchitecture = """
        # Payments Platform – Architecture Overview

        ## Components
        The platform has four services. The **Gateway API** (.NET 8, Kubernetes namespace `pay-gw`) accepts card and UPI
        payment requests from merchant apps and validates the merchant API key and idempotency key. The **Router** picks an
        acquirer (HDFC for cards, NPCI switch for UPI) based on BIN range, amount and acquirer health. The **Ledger service**
        writes double-entry records to the `ledger` SQL Server database. The **Settlement batch** runs nightly at 01:30 IST and
        produces settlement files for each acquirer.

        ## Data stores
        - `ledger` (SQL Server, Always On availability group, primary in Mumbai, secondary in Pune).
        - Redis cache for idempotency keys with a 24-hour TTL.
        - Kafka topic `payments.events` carries PaymentAuthorized, PaymentCaptured, RefundCreated and SettlementCompleted events.

        ## Idempotency
        Every POST to `/v2/payments` must include the `Idempotency-Key` header. The gateway stores the key and the first
        response in Redis; a retry with the same key returns the stored response instead of charging twice.

        ## Timeouts and retries
        The router waits 25 seconds for an acquirer response. After a timeout the payment is marked `PENDING_ACQUIRER` and the
        status poller checks the acquirer every 2 minutes for up to 30 minutes before marking it `FAILED`.

        ## Monitoring
        Grafana dashboard "Payments – Golden Signals" shows success rate per acquirer. The on-call alert fires when the card
        success rate drops below 92% for 5 minutes.
        """;

    private const string PaymentsRunbook = """
        # Runbook – Failed and Stuck Payments

        ## Payment stuck in PENDING_ACQUIRER
        1. Check the acquirer health panel in Grafana. If the acquirer is degraded, the router automatically shifts new
           traffic after 3 consecutive timeouts.
        2. Run the status poller manually: `kubectl -n pay-gw exec deploy/poller -- poller check --payment-id <id>`.
        3. If the acquirer confirms success, the poller marks the payment `CAPTURED` and publishes PaymentCaptured.
        4. Never update the payment status directly in SQL. Use the admin endpoint `POST /internal/payments/{id}/resolve`
           so that the ledger and Kafka stay consistent.

        ## Duplicate charge complaints
        Search the ledger by merchant order id. Two captures with the same idempotency key indicate a Redis outage; raise a
        P1 and refund the second capture with the refund API (reason code `DUPLICATE`).

        ## Settlement mismatch
        The reconciliation job compares acquirer files with the ledger at 06:00 IST. Mismatches appear in the
        `recon_exceptions` table. Amount mismatches under ₹1 are rounding issues and are auto-closed. Anything else must be
        assigned to the finance operations queue in ServiceNow.

        ## Escalation
        L1: on-call engineer (PagerDuty schedule "payments-primary"). L2: Payments tech lead. For acquirer-side outages,
        open a ticket with the acquirer NOC and post updates in the #payments-incidents channel every 30 minutes.
        """;

    private const string PaymentsTranscript = """
        Priya: Today we cover the nightly settlement batch. It starts at 01:30 IST from the Hangfire scheduler in the
        settlement service. It reads all CAPTURED payments from the previous business day.
        Arjun: What happens if the batch fails halfway?
        Priya: Each acquirer file is generated in its own transaction, so a failure only affects one acquirer. The batch is
        safe to re-run; it skips files that already have status GENERATED in the settlement_files table.
        Neha: Where do the files go?
        Priya: They are uploaded over SFTP to the acquirer. The SFTP credentials are in the key vault entry
        pay-settlement-sftp. After upload, the acquirer sends an acknowledgement file within two hours.
        Arjun: And reconciliation?
        Priya: Reconciliation runs at 06:00 IST. It matches acquirer settlement reports with our ledger. Unmatched rows go to
        recon_exceptions. Rounding differences under one rupee are auto-closed. Everything else goes to finance operations.
        Neha: Who do we call if the acquirer does not acknowledge?
        Priya: First check the SFTP logs. If the file was delivered, raise a ticket with the acquirer NOC. If it is still not
        acknowledged by 09:00 IST, escalate to the payments tech lead because merchant payouts will be delayed.
        """;

    private const string HrOverview = """
        # HR Onboarding Portal – System Overview

        The portal is a React front end with an ASP.NET Core API, hosted on two IIS servers behind an F5 load balancer.
        New-hire records arrive from the HRMS (SAP SuccessFactors) every 15 minutes through the integration job
        `HrmsSyncJob`. When a new hire is created, the portal:
        1. Creates the Active Directory account through the provisioning service (OU `Employees/NewJoiners`).
        2. Sends the welcome email with the first-day checklist.
        3. Creates laptop and access requests in ServiceNow.

        ## Common issues
        - **New hire missing in the portal**: check the last successful run of HrmsSyncJob in the `sync_runs` table. A
          record is skipped when the employee has no manager id in the HRMS.
        - **AD account not created**: the provisioning service logs to `C:\Logs\Provisioning`. Error 0x8007052E means the
          service account password expired; rotate it in the PAM vault and restart the "HR Provisioning" Windows service.

        ## Contacts
        HRMS integration: HR IT team. Active Directory: Identity team. Portal application: Digital Workplace team.
        """;

    private const string HrRelease = """
        # HR Portal – Release and Deployment Guide

        Releases happen every second Thursday after 19:00 IST. Steps:
        1. Create a release branch `release/<yyyy.mm.dd>` and run the Azure DevOps pipeline "hr-portal-release".
        2. The pipeline builds the API and UI, runs unit tests and produces a deployment package.
        3. Deploy to UAT first. HR business users sign off in the change ticket.
        4. Production deployment removes one IIS server from the F5 pool, deploys, smoke-tests `/health`, then repeats
           for the second server (zero downtime).
        5. Database changes are applied with DbUp scripts before the API deployment. Scripts must be backward compatible.

        ## Rollback
        Re-deploy the previous package from the pipeline artifacts. DbUp scripts are additive, so no database rollback is
        normally required. If a script must be reverted, the DBA team restores from the pre-release snapshot.
        """;

    private const string IotPipeline = """
        # OEE Data Pipeline

        Each line has an edge gateway that polls PLC tags over OPC UA every 5 seconds: machine state (running, idle,
        fault), good count, reject count and cycle time. The gateway publishes JSON messages to the MQTT broker topic
        `factory/<line>/<machine>/telemetry`.

        A stream job aggregates the messages into 1-minute buckets and writes them to the `machine_minutes` table.

        ## OEE calculation
        OEE = Availability × Performance × Quality.
        - Availability = run time / planned production time (planned downtime such as breaks is excluded).
        - Performance = (ideal cycle time × total count) / run time.
        - Quality = good count / total count.
        OEE is calculated per machine and per shift (A: 06:00–14:00, B: 14:00–22:00, C: 22:00–06:00) and shown on the
        Power BI "Line OEE" dashboard, refreshed every 15 minutes.

        ## Targets
        The world-class target is 85%. Line 2 currently averages 71%, mainly due to availability losses from tool changes.
        """;

    private const string IotTroubleshooting = """
        # Troubleshooting PLC Connectivity

        ## Machine shows "No data" on the dashboard
        1. Ping the PLC IP from the edge gateway. PLC addresses are listed in the asset register (sheet "Line IPs").
        2. Check the gateway service status: `systemctl status edge-collector`.
        3. In the gateway UI (port 8443) check the OPC UA session. Status BadSecureChannelClosed usually means the PLC
           certificate expired; re-trust it under Certificates → Rejected.
        4. If the session is fine but values are frozen, the tag mapping may be wrong after a PLC program change. Compare
           the tag list with the PLC programmer's export and update `tags.yaml`.

        ## Counts look doubled
        Two gateways are polling the same PLC. Only the gateway listed in the asset register should have the PLC enabled.

        ## Escalation
        Controls engineer on shift first, then the IIoT platform team. Do not restart PLCs during production without the
        shift supervisor's approval.
        """;

    private const string IotTranscript = """
        Arjun: The edge gateway polls each PLC over OPC UA every five seconds. We read state, good count, reject count and
        cycle time.
        Anita: How is planned downtime handled in OEE?
        Arjun: Breaks and planned maintenance come from the shift calendar table. Those minutes are removed from planned
        production time, so they do not reduce availability.
        Anita: What is the most common failure?
        Arjun: Expired PLC certificates. The OPC UA session drops with BadSecureChannelClosed. You re-trust the certificate in
        the gateway UI and the data comes back within a minute.
        Anita: And if we add a new machine?
        Arjun: That is not documented yet. You need the tag export from the PLC programmer, an entry in tags.yaml, the ideal
        cycle time from process engineering, and a row in the asset register. I will write it up.
        """;
}
