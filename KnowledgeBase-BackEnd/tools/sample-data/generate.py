"""Generates the KnowledgeHub sample data set: 25 projects, 100 PDF, 100 XLSX, 25 DOCX and 25 MD/TXT/CSV files.
Run: python generate.py <output-folder>. Output is deterministic (fixed random seed)."""
import csv, datetime as dt, json, os, random, sys

from docx import Document as Docx
from docx.shared import Pt
from openpyxl import Workbook
from openpyxl.styles import Alignment, Font, PatternFill
from openpyxl.utils import get_column_letter
from reportlab.lib import colors
from reportlab.lib.pagesizes import A4
from reportlab.lib.styles import ParagraphStyle, getSampleStyleSheet
from reportlab.lib.units import mm
from reportlab.platypus import ListFlowable, ListItem, PageBreak, Paragraph, SimpleDocTemplate, Spacer, Table, TableStyle

from projects_data import DOMAINS, PROJECTS

OUT = sys.argv[1] if len(sys.argv) > 1 else "KnowledgeHub-SampleData"
FIRST = ["Aarav", "Priya", "Rohan", "Sneha", "Vikram", "Ananya", "Karan", "Meera", "Arjun", "Kavya", "Nikhil", "Isha", "Rahul", "Divya",
         "Sanjay", "Pooja", "Amit", "Neha", "Siddharth", "Ritu", "Daniel", "Sarah", "Michael", "Emma", "Lukas", "Anna", "Omar", "Fatima"]
LAST = ["Sharma", "Verma", "Iyer", "Nair", "Patel", "Mehta", "Joshi", "Kulkarni", "Reddy", "Gupta", "Rao", "Desai", "Bansal", "Kapoor",
        "Chatterjee", "Pillai", "Fischer", "Miller", "Schmidt", "Khan"]
ROLES = ["Project Manager", "Solution Architect", "Technical Lead", "Business Owner", "QA Lead", "Support Lead", "Data Engineer", "Developer"]
ENVS = ["DEV", "QA", "UAT", "PROD"]

ST = getSampleStyleSheet()
H1 = ParagraphStyle("H1", parent=ST["Heading1"], fontSize=17, textColor=colors.HexColor("#1F3A68"), spaceAfter=8)
H2 = ParagraphStyle("H2", parent=ST["Heading2"], fontSize=13, textColor=colors.HexColor("#1F3A68"), spaceBefore=10, spaceAfter=5)
BODY = ParagraphStyle("Body", parent=ST["BodyText"], fontSize=10, leading=14)
SMALL = ParagraphStyle("Small", parent=BODY, fontSize=8.5, leading=11)


class P:
    """One project with derived, seeded details."""

    def __init__(self, idx, row):
        (self.code, self.name, self.domain, self.summary, self.components, self.tech, self.related, self.kpis) = row
        self.idx = idx
        self.d = DOMAINS[self.domain]
        self.rng = random.Random(sum(ord(ch) * (i + 1) for i, ch in enumerate(self.code)) + idx)
        self.client = self.d["client"]
        self.site = self.d["site"]
        self.start = dt.date(2025, 1, 6) + dt.timedelta(days=21 * idx)
        self.golive = self.start + dt.timedelta(days=self.rng.choice([150, 180, 210, 240]))
        names = self.rng.sample([f"{f} {l}" for f in FIRST for l in LAST], 10)
        self.people = [(names[i], ROLES[i % len(ROLES)], self.d["teams"][i % len(self.d["teams"])]) for i in range(8)]
        self.pm, self.architect, self.lead, self.owner, self.qa, self.support = (p[0] for p in self.people[:6])
        self.slug = self.code.lower()

    def host(self, env, n=1):
        return f"{self.slug.replace('-', '')}-{env.lower()}-{n:02d}.corp.local"

    def rel_names(self):
        by = {r[0]: r[1] for r in PROJECTS}
        return [(c, by[c]) for c in self.related if c in by]


# ───────────────────────────── PDF helpers ─────────────────────────────

def para(text):
    return Paragraph(text, BODY)


def bullets(items):
    return ListFlowable([ListItem(Paragraph(i, BODY), leftIndent=10) for i in items], bulletType="bullet", start="•", leftIndent=14)


def table(rows, widths=None, font=8.5):
    hdr = ParagraphStyle("hdr", parent=SMALL, textColor=colors.white, fontName="Helvetica-Bold")
    data = [[Paragraph(str(c), hdr if i == 0 else SMALL) for c in r] for i, r in enumerate(rows)]
    t = Table(data, colWidths=widths, repeatRows=1)
    t.setStyle(TableStyle([
        ("BACKGROUND", (0, 0), (-1, 0), colors.HexColor("#1F3A68")), ("TEXTCOLOR", (0, 0), (-1, 0), colors.white),
        ("GRID", (0, 0), (-1, -1), 0.4, colors.HexColor("#B8C4D6")), ("VALIGN", (0, 0), (-1, -1), "TOP"),
        ("ROWBACKGROUNDS", (0, 1), (-1, -1), [colors.white, colors.HexColor("#F2F5FA")]), ("FONTSIZE", (0, 0), (-1, -1), font)]))
    return t


def header_block(p, title, doc_id, version):
    return [Paragraph(f"{p.name}: {title}", H1),
            table([["Project", "Client", "Document ID", "Version", "Owner", "Date"],
                   [f"{p.code}", p.client, doc_id, version, p.pm, p.start.strftime("%d %b %Y")]],
                  widths=[25 * mm, 35 * mm, 32 * mm, 16 * mm, 35 * mm, 25 * mm]), Spacer(1, 8)]


def build_pdf(path, flow, p, title):
    def footer(canvas, doc):
        canvas.saveState()
        canvas.setFont("Helvetica", 7.5)
        canvas.setFillColor(colors.grey)
        canvas.drawString(18 * mm, 10 * mm, f"{p.code} · {title} · Internal")
        canvas.drawRightString(192 * mm, 10 * mm, f"Page {doc.page}")
        canvas.restoreState()
    SimpleDocTemplate(path, pagesize=A4, leftMargin=18 * mm, rightMargin=18 * mm, topMargin=16 * mm, bottomMargin=16 * mm,
                      title=f"{p.name} - {title}", author=p.pm).build(flow, onFirstPage=footer, onLaterPages=footer)


# ───────────────────────────── PDF documents ─────────────────────────────

def pdf_architecture(p):
    r = p.rng
    f = header_block(p, "Solution Architecture", f"{p.code}-ARC-001", "1.3")
    f += [Paragraph("1. Purpose", H2), para(f"This document describes the architecture of <b>{p.name}</b> for {p.client} ({p.site}). {p.summary} "
          f"It is the reference for developers, support engineers and auditors joining the project.")]
    f += [Paragraph("2. Context", H2), para(f"The solution is owned by {p.owner} ({p.people[3][2]}). The architecture was approved by {p.architect} "
          f"in the design review on {(p.start + dt.timedelta(days=30)).strftime('%d %B %Y')}. Planned go-live is {p.golive.strftime('%d %B %Y')}.")]
    if p.related:
        f.append(para("Related projects: " + "; ".join(f"<b>{n}</b> ({c})" for c, n in p.rel_names()) +
                      ". Interfaces with these projects are listed in section 5."))
    f += [Paragraph("3. Main components", H2)]
    f.append(table([["Component", "Responsibility", "Technology", "Owner"]] +
                   [[c, d, p.tech[i % len(p.tech)], p.people[(i + 2) % 8][0]] for i, (c, d) in enumerate(p.components)],
                   widths=[38 * mm, 70 * mm, 34 * mm, 30 * mm]))
    f += [Paragraph("4. Technology stack", H2), bullets([f"<b>{t}</b>: " + r.choice([
        "selected because the team already supports it in production",
        "chosen for its on-premises deployment option and active community",
        "standard component in the client's approved technology list",
        "required by the existing landscape; replacing it was out of scope"]) for t in p.tech])]
    f += [Paragraph("5. Data flow and interfaces", H2)]
    flows = []
    for i, (c, d) in enumerate(p.components):
        nxt = p.components[(i + 1) % len(p.components)][0]
        flows.append([f"IF-{i + 1:02d}", c, nxt, r.choice(["REST/JSON", "MQTT", "SQL view", "File drop (CSV)", "Message queue", "OPC UA"]),
                      r.choice(["Every 1 s", "Every 5 min", "Hourly", "Nightly 02:00", "On event"])])
    for j, (c, n) in enumerate(p.rel_names()):
        flows.append([f"IF-X{j + 1}", p.components[0][0], f"{n} ({c})", r.choice(["REST/JSON", "Shared database view", "Kafka topic"]), "On event"])
    f.append(table([["ID", "Source", "Target", "Protocol", "Frequency"]] + flows, widths=[16 * mm, 45 * mm, 50 * mm, 32 * mm, 30 * mm]))
    f += [Paragraph("6. Security", H2), bullets([
        "All user access uses single sign-on; local accounts are disabled except one break-glass account kept in the vault.",
        f"Service accounts follow the pattern svc-{p.slug}-&lt;component&gt; and have only the rights each component needs.",
        "Data in transit uses TLS 1.2 or higher. Database backups are encrypted.",
        f"Secrets are stored in the vault path kv/{p.slug}/; they are never stored in source code or configuration files.",
        "Every change to master data writes an audit record with user, time, old value and new value."])]
    f += [Paragraph("7. Environments", H2), table([["Environment", "Server", "URL", "Purpose"]] + [
        [e, p.host(e), f"https://{p.slug}-{e.lower()}.corp.local", {"DEV": "Development and unit tests", "QA": "System and integration tests",
         "UAT": "Business acceptance tests", "PROD": "Live use"}[e]] for e in ENVS], widths=[22 * mm, 55 * mm, 60 * mm, 36 * mm])]
    f += [Paragraph("8. Non-functional requirements", H2), table([["Area", "Requirement"],
        ["Availability", f"{r.choice(['99.5', '99.7', '99.9'])} % per month during production hours"],
        ["Performance", f"Pages load in under {r.choice([2, 3])} seconds for 95 % of requests"],
        ["Data retention", f"{r.choice([2, 5, 7, 10])} years online, then archived"],
        ["Backup", "Full backup daily, log backup every 15 minutes, restore tested quarterly"],
        ["Scalability", f"Designed for {r.choice([2, 3, 5])}x the current volume without redesign"]], widths=[40 * mm, 133 * mm])]
    f += [Paragraph("9. Architecture decisions", H2), table([["ID", "Decision", "Reason"],
        ["AD-01", f"Run {p.tech[0]} on-premises", "Plant and data-residency rules do not allow public cloud for this data"],
        ["AD-02", f"Use {p.tech[2] if len(p.tech) > 2 else p.tech[0]} for the core service", "Team skills and existing licences"],
        ["AD-03", "Store configuration in database tables, not code", "Business users can change thresholds without a release"],
        ["AD-04", "Asynchronous processing for heavy jobs", "Keeps the user interface responsive"]], widths=[16 * mm, 70 * mm, 87 * mm])]
    return f


def pdf_runbook(p):
    r = p.rng
    f = header_block(p, "Operations Runbook", f"{p.code}-RUN-002", "2.1")
    f += [Paragraph("1. Scope", H2), para(f"This runbook is for the support team of {p.name}. It covers daily checks, start and stop procedures, "
          f"backups and escalation. The support lead is {p.support}; the technical lead is {p.lead}.")]
    f += [Paragraph("2. Daily health checks (09:00 IST)", H2), bullets([
        f"Open the monitoring dashboard and confirm all {len(p.components)} components show green.",
        f"Check that the nightly job '{p.slug}-nightly' finished with status Succeeded.",
        "Confirm disk usage on all production servers is below 80 percent.",
        "Review new errors in the application log since the previous check.",
        f"Confirm data from {p.components[0][0]} arrived in the last 15 minutes."])]
    f += [Paragraph("3. Services and start order", H2), table([["Order", "Service", "Server", "Command (CMD, run as administrator)"]] + [
        [str(i + 1), c, p.host("PROD", i + 1), f"sc start {p.slug}-{c.lower().split()[0]}"] for i, (c, _) in enumerate(p.components)],
        widths=[14 * mm, 45 * mm, 55 * mm, 59 * mm])]
    f.append(para("Stop the services in the reverse order. Wait until each service reports RUNNING before starting the next one."))
    f += [Paragraph("4. Scheduled jobs", H2), table([["Job", "Schedule", "Duration", "If it fails"]] + [
        [f"{p.slug}-nightly", "Daily 02:00", "25-40 min", "Re-run once; if it fails again, raise a P3 ticket"],
        [f"{p.slug}-backup", "Daily 01:00", "15 min", "Check backup share free space; re-run manually"],
        [f"{p.slug}-archive", "Sunday 04:00", "1-2 h", "Can wait until Monday; inform the technical lead"],
        [f"{p.slug}-report", "Daily 06:30", "5 min", "Re-run from the scheduler; users need it by 08:00"]], widths=[38 * mm, 30 * mm, 25 * mm, 80 * mm])]
    f += [Paragraph("5. Backup and restore", H2), para(
        f"The database <b>{p.slug.replace('-', '_')}_db</b> is backed up daily at 01:00 to \\\\backup01\\{p.slug}\\. Restores are tested every quarter. "
        f"To restore, stop all services, restore the latest full backup and all log backups, then start services in order. Record each restore in the change log.")]
    f += [Paragraph("6. Severity and escalation", H2), table([["Severity", "Example", "Response", "Escalate to"],
        ["P1", "System down for all users", "15 minutes", f"{p.lead}, then {p.pm}"],
        ["P2", "Main feature broken for one site", "1 hour", p.lead],
        ["P3", "Minor feature broken, workaround exists", "1 business day", p.support],
        ["P4", "Question or cosmetic issue", "3 business days", "Service desk queue"]], widths=[18 * mm, 60 * mm, 28 * mm, 67 * mm])]
    f += [Paragraph("7. Contacts", H2), table([["Name", "Role", "Team"]] + [list(x) for x in p.people[:6]], widths=[50 * mm, 55 * mm, 68 * mm])]
    return f


def pdf_requirements(p):
    r = p.rng
    f = header_block(p, "Business Requirements Specification", f"{p.code}-BRS-001", "1.0")
    f += [Paragraph("1. Background", H2), para(f"{p.client} requested {p.name} because current processes are manual and slow. {p.summary}")]
    f += [Paragraph("2. Objectives and success measures", H2), table([["KPI", "Unit", "Baseline", "Target"]] +
          [[k, u, str(b), str(t)] for k, u, b, t in p.kpis], widths=[75 * mm, 30 * mm, 34 * mm, 34 * mm])]
    f += [Paragraph("3. Users", H2), bullets([f"<b>{t}</b>: " + r.choice(["daily users of the main screens", "approve and review records",
          "receive reports and alerts", "configure master data and thresholds", "support and administer the system"]) for t in p.d["teams"]])]
    f += [Paragraph("4. Functional requirements", H2)]
    reqs, n = [], 1
    for c, d in p.components:
        for verb in r.sample(["shall display", "shall store", "shall export", "shall notify users about", "shall allow authorised users to edit",
                              "shall validate", "shall log every change to"], 3):
            reqs.append([f"FR-{n:03d}", f"The {c} {verb} {r.choice(['the main records', 'threshold settings', 'status changes', 'daily totals', 'exceptions'])}. ({d.lower()})",
                         r.choice(["Must", "Must", "Should", "Could"]), c])
            n += 1
    f.append(table([["ID", "Requirement", "Priority", "Component"]] + reqs, widths=[18 * mm, 105 * mm, 18 * mm, 32 * mm]))
    f += [Paragraph("5. Out of scope", H2), bullets([r.choice(["Mobile app for external users", "Migration of data older than 3 years",
          "Integration with the legacy fax system"]), "Changes to the ERP core processes", "Hardware procurement beyond the approved list"])]
    f += [Paragraph("6. Assumptions and constraints", H2), bullets([f"Business users are available for UAT in the four weeks before {p.golive.strftime('%B %Y')}.",
          "Test data is anonymised copies of production data.", f"The project uses the approved stack: {', '.join(p.tech)}."])]
    f += [Paragraph("7. Sign-off", H2), table([["Name", "Role", "Decision"], [p.owner, "Business Owner", "Approved"], [p.pm, "Project Manager", "Approved"],
          [p.architect, "Solution Architect", "Approved with comments"]], widths=[55 * mm, 55 * mm, 63 * mm])]
    return f


def pdf_kt(p):
    r = p.rng
    newbie = r.choice([f"{f} {l}" for f in FIRST for l in LAST])
    f = header_block(p, "Knowledge Transfer Handover", f"{p.code}-KT-003", "1.1")
    f += [Paragraph("1. Handover summary", H2), para(f"{p.lead} is moving to another assignment. This document hands over {p.name} to {newbie}. "
          f"It lists what the new owner must know in the first 30 days. KT sessions were recorded and uploaded to the knowledge base.")]
    f += [Paragraph("2. What the system does", H2), para(p.summary), bullets([f"<b>{c}</b>: {d}." for c, d in p.components])]
    f += [Paragraph("3. Things that are not obvious", H2), bullets([
        f"The {p.components[1][0]} depends on {p.components[0][0]}; if the first stops, the second shows old data without an error.",
        f"Thresholds are stored in the table cfg_{p.slug.replace('-', '_')}_settings, not in appsettings files.",
        "The QA environment shares the integration user with UAT; never change its password without telling the UAT testers.",
        f"Month-end has double the normal load; avoid deployments in the last three working days of the month.",
        "Some old records have empty owner fields; reports handle them as 'Unassigned'."])]
    f += [Paragraph("4. Known issues", H2), table([["Symptom", "Cause", "Fix"]] + [list(x) for x in r.sample(p.d["issues"], 3)],
          widths=[45 * mm, 60 * mm, 68 * mm])]
    f += [Paragraph("5. KT sessions", H2), table([["Session", "Topic", "Presenter", "Duration"]] + [
        [f"KT-{i + 1}", t, p.lead if i % 2 == 0 else p.architect, f"{r.choice([45, 60, 90])} min"] for i, t in enumerate(
            ["Business process walkthrough", "Architecture and code structure", "Deployment and environments", "Support cases and fixes", "Open items and roadmap"])],
        widths=[22 * mm, 75 * mm, 48 * mm, 28 * mm])]
    f += [Paragraph("6. Open items", H2), bullets([f"Upgrade {p.tech[0]} to the latest supported version.", "Close the pending performance test report.",
          f"Agree the support model after hypercare with {p.owner}."])]
    f += [Paragraph("7. Glossary", H2), table([["Term", "Meaning"]] + [list(g) for g in p.d["glossary"]], widths=[35 * mm, 138 * mm])]
    return f


def pdf_troubleshooting(p):
    f = header_block(p, "Troubleshooting Guide", f"{p.code}-TSG-004", "3.0")
    f += [Paragraph("1. How to use this guide", H2), para("Find the symptom the user reports, follow the checks in order and apply the fix. "
          "If the fix does not work, escalate with the log extract and the time of the problem.")]
    for i, (s, c, fx) in enumerate(p.d["issues"], 1):
        f += [Paragraph(f"2.{i} {s}", H2), para(f"<b>Likely cause:</b> {c}."), para(f"<b>Fix:</b> {fx}."),
              para(f"<b>Check in logs:</b> search for '{p.slug.upper()}-E{100 + i * 7}' in the {p.components[i % len(p.components)][0]} log.")]
    f += [Paragraph("3. Error code reference", H2), table([["Code", "Meaning", "Action"]] + [
        [f"{p.slug.upper()}-E{100 + i * 7}", s, "See section 2." + str(i)] for i, (s, _, _) in enumerate(p.d["issues"], 1)] + [
        [f"{p.slug.upper()}-E900", "Unexpected error", f"Collect logs and raise a P3 ticket for {p.lead}"]], widths=[38 * mm, 90 * mm, 45 * mm])]
    f += [Paragraph("4. Log locations", H2), table([["Component", "Log path"]] + [
        [c, f"D:\\Logs\\{p.slug}\\{c.replace(' ', '')}\\log-yyyyMMdd.txt"] for c, _ in p.components], widths=[55 * mm, 118 * mm])]
    return f


def pdf_release(p):
    r = p.rng
    f = header_block(p, "Release Notes and Deployment Guide", f"{p.code}-REL-005", f"{r.randint(1, 3)}.{r.randint(0, 9)}.0")
    f += [Paragraph("1. Release summary", H2), para(f"This release of {p.name} was deployed to production on {p.golive.strftime('%d %B %Y')}. "
          f"Release manager: {p.pm}. Change ticket CHG{r.randint(100000, 999999)}.")]
    f += [Paragraph("2. New features", H2), bullets([f"{c}: {d.lower()}." for c, d in r.sample(p.components, 3)])]
    f += [Paragraph("3. Fixed defects", H2), table([["Defect", "Title", "Severity"]] + [
        [f"BUG-{r.randint(1000, 9999)}", s, r.choice(["High", "Medium", "Low"])] for s, _, _ in r.sample(p.d["issues"], 4)], widths=[25 * mm, 118 * mm, 30 * mm])]
    f += [Paragraph("4. Deployment steps", H2), bullets([
        "Announce the maintenance window to users 48 hours before.", "Take a full database backup and note the backup file name.",
        "Stop services in reverse start order (see the Operations Runbook).", f"Run the database scripts from the release folder in order (V{r.randint(20, 60)}__*.sql).",
        "Deploy the application package to each server.", "Start services and run the smoke tests.", "Confirm with the business owner and close the change."])]
    f += [Paragraph("5. Rollback plan", H2), para("If smoke tests fail and the fix takes more than 30 minutes, restore the database backup and redeploy the "
          "previous package. Rollback must be decided by the release manager and the business owner together.")]
    f += [Paragraph("6. Smoke tests", H2), table([["Test", "Expected result"]] + [[f"Open {c}", "Page loads with today's data"] for c, _ in p.components]
          + [["Sign in as a read-only user", "Edit buttons are hidden"]], widths=[70 * mm, 103 * mm])]
    return f


PDF_TYPES = [("Solution Architecture", "Architecture", pdf_architecture), ("Operations Runbook", "Runbook", pdf_runbook),
             ("Business Requirements", "Requirements", pdf_requirements), ("KT Handover", "Knowledge Transfer", pdf_kt),
             ("Troubleshooting Guide", "Runbook", pdf_troubleshooting), ("Release Notes", "Release", pdf_release)]

# ───────────────────────────── Excel ─────────────────────────────

HDR_FILL = PatternFill("solid", fgColor="1F3A68")


def save_xlsx(path, sheets):
    wb = Workbook()
    wb.remove(wb.active)
    for name, headers, rows in sheets:
        ws = wb.create_sheet(name[:31])
        ws.append(headers)
        for c in ws[1]:
            c.font, c.fill, c.alignment = Font(bold=True, color="FFFFFF"), HDR_FILL, Alignment(vertical="center")
        for row in rows:
            ws.append(row)
        for i, h in enumerate(headers, 1):
            width = max([len(str(h))] + [len(str(r[i - 1])) for r in rows if i - 1 < len(r)])
            ws.column_dimensions[get_column_letter(i)].width = min(60, max(10, width + 2))
            for cell in ws.iter_cols(min_col=i, max_col=i, min_row=2):
                for c in cell:
                    if isinstance(c.value, dt.datetime):
                        c.number_format = "dd-mmm-yyyy hh:mm"
                    elif isinstance(c.value, dt.date):
                        c.number_format = "dd-mmm-yyyy"
        ws.freeze_panes = "A2"
        ws.auto_filter.ref = ws.dimensions
    wb.save(path)


def xl_risks(p):
    r = p.rng
    rows = []
    for i, (risk, cat, imp, prob, mit) in enumerate(p.d["risks"] + [(f"{c} delivered late by vendor", "Schedule", 3, 3, "Weekly vendor call and penalty clause") for c, _ in p.components[:2]], 1):
        rows.append([f"R-{i:03d}", risk, cat, imp, prob, imp * prob, "High" if imp * prob >= 12 else "Medium" if imp * prob >= 6 else "Low",
                     mit, r.choice(p.people)[0], r.choice(["Open", "Open", "Mitigating", "Closed"]), p.start + dt.timedelta(days=r.randint(5, 120))])
    return [("Risk Register", ["Risk ID", "Risk", "Category", "Impact (1-5)", "Probability (1-5)", "Score", "Rating", "Mitigation", "Owner", "Status", "Raised On"], rows)]


def xl_tests(p):
    r = p.rng
    rows, n = [], 1
    for c, d in p.components:
        for case in ["Happy path", "Invalid input is rejected", "Permission check for read-only user", "Performance under expected load", "Audit record is written"]:
            res = r.choices(["Passed", "Failed", "Blocked", "Not run"], [70, 12, 5, 13])[0]
            rows.append([f"TC-{n:03d}", c, f"{case}: {d.lower()}", f"1. Open {c}  2. Perform '{case.lower()}'  3. Check result",
                         "System behaves as specified" if case != "Invalid input is rejected" else "Clear error message, nothing saved",
                         r.choice(["QA", "UAT"]), res, f"BUG-{r.randint(1000, 9999)}" if res == "Failed" else "", r.choice(p.people)[0],
                         p.golive - dt.timedelta(days=r.randint(10, 60))])
            n += 1
    summary = [[s, sum(1 for x in rows if x[6] == s)] for s in ["Passed", "Failed", "Blocked", "Not run"]]
    return [("Test Cases", ["Test ID", "Component", "Scenario", "Steps", "Expected Result", "Phase", "Result", "Defect", "Tester", "Executed On"], rows),
            ("Summary", ["Result", "Count"], summary)]


def xl_backlog(p):
    r = p.rng
    rows, n = [], 1
    for s in range(1, 9):
        for _ in range(r.randint(4, 7)):
            c = r.choice(p.components)[0]
            rows.append([f"{p.code}-{100 + n}", s, f"As a {r.choice(p.d['teams']).lower()} user I want the {c} to {r.choice(['show trends', 'export to Excel', 'send alerts', 'support bulk edit', 'filter by date', 'show audit history'])}",
                         r.choice(["Story", "Story", "Bug", "Task"]), r.choice([1, 2, 3, 5, 8, 13]), r.choice(p.people[:6])[0],
                         "Done" if s <= 6 else r.choice(["In Progress", "To Do", "Done"]), c])
            n += 1
    return [("Backlog", ["Key", "Sprint", "Summary", "Type", "Story Points", "Assignee", "Status", "Component"], rows)]


def xl_inventory(p):
    r = p.rng
    rows = []
    for e in ENVS:
        for i, (c, _) in enumerate(p.components, 1):
            rows.append([e, p.host(e, i), c, r.choice(["Windows Server 2022", "Ubuntu 22.04", "RHEL 9"]), r.choice([4, 8, 16]), r.choice([16, 32, 64]),
                         r.choice([200, 500, 1000]), f"10.{20 + p.idx}.{ENVS.index(e) + 1}.{10 + i}", p.support if e == "PROD" else p.lead,
                         r.choice(["Patched Nov 2026", "Patched Oct 2026", "Patch pending"])])
    accounts = [[f"svc-{p.slug}-{c.lower().split()[0]}", c, "Service account", "Vault: kv/" + p.slug, "Every 90 days"] for c, _ in p.components]
    return [("Servers", ["Environment", "Host", "Component", "OS", "vCPU", "RAM GB", "Disk GB", "IP Address", "Responsible", "Patch Status"], rows),
            ("Service Accounts", ["Account", "Used By", "Type", "Secret Location", "Rotation"], accounts)]


def xl_kpis(p):
    r = p.rng
    rows = []
    for k, u, base, target in p.kpis:
        for m in range(12):
            month = dt.date(2026, 1, 1) + dt.timedelta(days=31 * m)
            progress = min(1, max(0, (m - 2) / 8 + r.uniform(-0.08, 0.08)))
            val = round(base + (target - base) * progress, 1)
            rows.append([month.replace(day=1), k, u, val, target, "On track" if abs(val - target) <= abs(target - base) * 0.25 else "Behind"])
    return [("KPI Monthly", ["Month", "KPI", "Unit", "Actual", "Target", "Status"], rows)]


def xl_incidents(p):
    r = p.rng
    rows = []
    for i in range(r.randint(28, 45)):
        s, cause, fix = r.choice(p.d["issues"])
        opened = dt.datetime(2026, 1, 1, 8) + dt.timedelta(hours=r.randint(0, 24 * 330))
        sev = r.choices(["P1", "P2", "P3", "P4"], [3, 15, 55, 27])[0]
        rows.append([f"INC{r.randint(1000000, 9999999)}", opened, sev, s, r.choice(p.components)[0], cause, fix,
                     opened + dt.timedelta(hours={"P1": 3, "P2": 10, "P3": 40, "P4": 90}[sev] * r.uniform(0.3, 1.4)), r.choice(p.people)[0]])
    rows.sort(key=lambda x: x[1])
    return [("Incidents", ["Incident", "Opened", "Severity", "Symptom", "Component", "Root Cause", "Resolution", "Resolved", "Resolved By"], rows)]


def xl_raci(p):
    acts = ["Requirement sign-off", "Architecture approval", "Code review", "Test execution", "UAT sign-off", "Production deployment",
            "Incident handling", "Access approval", "Budget tracking", "Vendor management"]
    r = p.rng
    rows = [[a] + [r.choice(["R", "A", "C", "I", ""]) for _ in p.people[:6]] for a in acts]
    contacts = [[n, role, team, f"{n.lower().replace(' ', '.')}@example.com", f"+91 9{r.randint(100000000, 999999999)}"] for n, role, team in p.people]
    return [("RACI", ["Activity"] + [f"{n} ({role})" for n, role, _ in p.people[:6]], rows),
            ("Contacts", ["Name", "Role", "Team", "E-mail", "Phone"], contacts)]


XL_TYPES = [("Risk Register", "Project Management", xl_risks), ("Test Cases", "Testing", xl_tests), ("Sprint Backlog", "Project Management", xl_backlog),
            ("Environment Inventory", "Infrastructure", xl_inventory), ("KPI Tracker", "Reporting", xl_kpis), ("Incident Log", "Support", xl_incidents),
            ("RACI and Contacts", "Project Management", xl_raci)]

# ───────────────────────────── Word, Markdown, Text, CSV ─────────────────────────────


def docx_charter(p, path):
    d = Docx()
    d.styles["Normal"].font.size = Pt(10.5)
    d.add_heading(f"{p.name}: Project Charter", 0)
    d.add_paragraph(f"Project code {p.code} · Client {p.client} · Sponsor {p.owner} · Project manager {p.pm}")
    d.add_heading("Purpose", 1); d.add_paragraph(p.summary)
    d.add_heading("Scope", 1)
    for c, desc in p.components:
        d.add_paragraph(f"{c}: {desc}.", style="List Bullet")
    d.add_heading("Success measures", 1)
    t = d.add_table(rows=1, cols=4); t.style = "Light Grid Accent 1"
    for i, h in enumerate(["KPI", "Unit", "Baseline", "Target"]):
        t.rows[0].cells[i].text = h
    for k, u, b, tg in p.kpis:
        cells = t.add_row().cells
        for i, v in enumerate([k, u, b, tg]):
            cells[i].text = str(v)
    d.add_heading("Timeline", 1)
    for label, days in [("Kick-off", 0), ("Design sign-off", 30), ("Build complete", 100), ("UAT start", 120)]:
        d.add_paragraph(f"{label}: {(p.start + dt.timedelta(days=days)).strftime('%d %B %Y')}", style="List Bullet")
    d.add_paragraph(f"Go-live: {p.golive.strftime('%d %B %Y')}", style="List Bullet")
    d.add_heading("Team", 1)
    for n, role, team in p.people:
        d.add_paragraph(f"{n}, {role} ({team})", style="List Bullet")
    d.add_heading("Related projects", 1)
    for c, n in p.rel_names() or [("-", "None")]:
        d.add_paragraph(f"{n} ({c})", style="List Bullet")
    d.add_heading("Top risks", 1)
    for risk, cat, *_ in p.d["risks"][:3]:
        d.add_paragraph(f"{risk} ({cat})", style="List Bullet")
    d.save(path)


def md_readme(p):
    lines = [f"# {p.name}: Developer Onboarding", "", f"Welcome to **{p.code}**. {p.summary}", "", "## First day",
             "1. Request access to the repository and the DEV environment through the service desk.",
             f"2. Ask {p.lead} to add you to the team channel.", "3. Read the Solution Architecture and the KT Handover documents.", "",
             "## Repository layout", "", "| Folder | Contents |", "|---|---|"]
    lines += [f"| src/{c.replace(' ', '')} | {d} |" for c, d in p.components]
    lines += ["| db/migrations | Versioned database scripts |", "| docs | Architecture and runbooks |", "", "## Run locally", "",
              "```", "git clone https://git.corp.local/" + p.slug + ".git", "cd " + p.slug, "build.cmd", "run-local.cmd", "```", "",
              "## Coding rules", "- Every pull request needs one reviewer and green pipeline checks.",
              "- No secrets in code; read them from the vault.", "- Write a unit test for every bug fix.", "", "## Who to ask"]
    lines += [f"- {n}: {role}" for n, role, _ in p.people[:5]]
    return "\n".join(lines) + "\n"


def txt_transcript(p):
    r = p.rng
    day = p.start + dt.timedelta(days=r.randint(40, 140))
    s1, c1, f1 = r.choice(p.d["issues"])
    lines = [f"Meeting: {p.name} weekly status", f"Date: {day.strftime('%d %B %Y')}, 11:00-11:45 IST",
             f"Attendees: {', '.join(n for n, _, _ in p.people[:6])}", "",
             f"[00:01] {p.pm}: Good morning. Agenda is status, the open incident and next week's UAT plan.",
             f"[00:03] {p.lead}: Build is about {r.randint(60, 95)} percent complete. {p.components[2][0]} is done; {p.components[3][0]} still needs two days.",
             f"[00:09] {p.support}: We had a ticket this week: users reported '{s1.lower()}'.",
             f"[00:11] {p.lead}: Root cause was that {c1[0].lower() + c1[1:]}. Fix: {f1[0].lower() + f1[1:]}.",
             f"[00:15] {p.owner}: Can we make sure this goes into the troubleshooting guide?",
             f"[00:16] {p.support}: Yes, I will add it today.",
             f"[00:20] {p.qa}: UAT starts on {(day + dt.timedelta(days=14)).strftime('%d %B')}. We need {r.randint(4, 8)} business testers.",
             f"[00:27] {p.architect}: Reminder that the interface to {p.rel_names()[0][1] if p.related else 'the ERP'} changes next month; we need a regression test.",
             f"[00:35] {p.pm}: Risk review: '{p.d['risks'][0][0]}' stays High.", "",
             "Action items:", f"- {p.support}: update troubleshooting guide (by Friday)", f"- {p.qa}: confirm UAT testers with {p.owner}",
             f"- {p.architect}: share interface change notes", ""]
    return "\n".join(lines)


def csv_rows(p):
    r = p.rng
    rows = [["date", "component", "metric", "value", "unit"]]
    for day in range(30):
        d0 = dt.date(2026, 11, 1) + dt.timedelta(days=day)
        for c, _ in p.components:
            rows.append([d0.isoformat(), c, "availability", round(r.uniform(97.5, 100), 2), "%"])
            rows.append([d0.isoformat(), c, "errors", r.randint(0, 25), "count"])
    return rows

# ───────────────────────────── main ─────────────────────────────


def main():
    os.makedirs(OUT, exist_ok=True)
    manifest, counts = [], {"pdf": 0, "xlsx": 0, "docx": 0, "md": 0, "txt": 0, "csv": 0}
    for idx, row in enumerate(PROJECTS):
        p = P(idx, row)
        folder = os.path.join(OUT, p.code)
        os.makedirs(folder, exist_ok=True)
        files = []

        def add(fname, title, category, desc):
            files.append({"file": f"{p.code}/{fname}", "title": title, "category": category, "description": desc})
            counts[fname.rsplit(".", 1)[1]] += 1

        for k in range(4):
            title, cat, fn = PDF_TYPES[(idx + k) % len(PDF_TYPES)]
            fname = f"{p.code}_{title.replace(' ', '_')}.pdf"
            build_pdf(os.path.join(folder, fname), fn(p), p, title)
            add(fname, f"{p.name} - {title}", cat, f"{title} for {p.name}")
        for k in range(4):
            title, cat, fn = XL_TYPES[(idx * 2 + k) % len(XL_TYPES)]
            fname = f"{p.code}_{title.replace(' ', '_')}.xlsx"
            save_xlsx(os.path.join(folder, fname), fn(p))
            add(fname, f"{p.name} - {title}", cat, f"{title} workbook for {p.name}")
        fname = f"{p.code}_Project_Charter.docx"
        docx_charter(p, os.path.join(folder, fname))
        add(fname, f"{p.name} - Project Charter", "General", "Scope, timeline, team and success measures")
        kind = idx % 3
        if kind == 0:
            fname = f"{p.code}_Developer_Onboarding.md"
            open(os.path.join(folder, fname), "w", encoding="utf-8").write(md_readme(p))
            add(fname, f"{p.name} - Developer Onboarding", "General", "How a new developer gets started")
        elif kind == 1:
            fname = f"{p.code}_Weekly_Status_Meeting.txt"
            open(os.path.join(folder, fname), "w", encoding="utf-8").write(txt_transcript(p))
            add(fname, f"{p.name} - Weekly Status Meeting", "Transcript", "Meeting transcript with decisions and actions")
        else:
            fname = f"{p.code}_Availability_Nov2026.csv"
            with open(os.path.join(folder, fname), "w", newline="", encoding="utf-8") as fh:
                csv.writer(fh).writerows(csv_rows(p))
            add(fname, f"{p.name} - Availability November 2026", "Reporting", "Daily availability and error counts per component")
        manifest.append({"code": p.code, "name": p.name, "description": p.summary[:1900], "domain": p.domain, "related": p.related, "files": files})
        print(f"{p.code}: {len(files)} files")

    with open(os.path.join(OUT, "manifest.json"), "w", encoding="utf-8") as fh:
        json.dump({"projects": manifest}, fh, indent=2)
    print("Totals:", counts, "projects:", len(manifest))


if __name__ == "__main__":
    main()
