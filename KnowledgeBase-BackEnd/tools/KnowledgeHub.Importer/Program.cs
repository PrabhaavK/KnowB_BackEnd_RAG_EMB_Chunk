// KnowledgeHub bulk importer: creates projects and uploads documents from a folder with manifest.json, through the public API.
// Safe to re-run: existing projects are reused and documents with the same title are skipped.
//
// Usage (CMD):
//   dotnet run --project tools\KnowledgeHub.Importer -- --folder C:\Data\KnowledgeHub-SampleData --email prabhav.admin@yash.com --password Admin@12345!
// Options:
//   --api <url>        API base address (default http://localhost:5181)
//   --folder <path>    Folder that contains manifest.json (required)
//   --email/--password Account with the projects.create permission (an Admin)
//   --only <codes>     Comma-separated project codes to import, e.g. MFG-OEE,PHA-EBMR
//   --pace <seconds>   Pause between uploads (default 5.5; the API allows 60 uploads per 5 minutes)
//   --no-wait          Do not wait for each document to finish indexing
//   --dry-run          Show what would be done, change nothing

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

var opts = Options.Parse(args);
if (opts is null) return 1;

var manifestPath = Path.Combine(opts.Folder, "manifest.json");
if (!File.Exists(manifestPath)) { Log.Error($"manifest.json not found in {opts.Folder}"); return 1; }
var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), Json.Options)!;
var projects = manifest.Projects.Where(p => opts.Only.Count == 0 || opts.Only.Contains(p.Code)).ToList();
Log.Info($"{projects.Count} project(s), {projects.Sum(p => p.Files.Count)} file(s) in manifest. API: {opts.Api}");

using var http = new HttpClient { BaseAddress = new Uri(opts.Api.TrimEnd('/') + "/api/v1/"), Timeout = TimeSpan.FromMinutes(5) };
var api = new Api(http, opts);
if (!opts.DryRun && !await api.LoginAsync()) return 1;

var report = new List<string> { "project,file,result,documentId,jobId,jobStatus,seconds,message" };
int uploaded = 0, skipped = 0, failed = 0;
var allNames = manifest.Projects.ToDictionary(p => p.Code, p => p.Name, StringComparer.OrdinalIgnoreCase);
var total = Stopwatch.StartNew();

foreach (var p in projects)
{
    Log.Head($"{p.Code}  {p.Name}");
    var related = p.Related.Where(allNames.ContainsKey).Select(c => $"{allNames[c]} ({c})").ToList();
    var description = related.Count == 0 ? p.Description : $"{p.Description} Related projects: {string.Join(", ", related)}.";
    if (description.Length > 2000) description = description[..2000];

    long projectId = 0;
    var existingTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if (!opts.DryRun)
    {
        try { projectId = await api.EnsureProjectAsync(p.Code, p.Name, description); }
        catch (Exception ex) { Log.Error($"  cannot create project {p.Code}: {ex.Message}"); }
        if (projectId == 0) { failed += p.Files.Count; continue; }
        existingTitles = await api.DocumentTitlesAsync(projectId);
    }

    foreach (var f in p.Files)
    {
        var path = Path.Combine(opts.Folder, f.File.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path)) { Log.Warn($"  missing file {f.File}"); report.Add(Row(p.Code, f.File, "missing", "", "", "", 0, "")); failed++; continue; }
        if (existingTitles.Contains(f.Title)) { Log.Info($"  skip   {f.File} (already uploaded)"); skipped++; report.Add(Row(p.Code, f.File, "skipped", "", "", "", 0, "")); continue; }
        if (opts.DryRun) { Log.Info($"  would upload {f.File} [{f.Category}]"); continue; }

        var sw = Stopwatch.StartNew();
        (long DocumentId, long JobId)? up;
        try { up = await api.UploadAsync(projectId, path, f); }
        catch (Exception ex) { Log.Error($"  FAILED {f.File}: {ex.Message}"); up = null; }
        if (up is null) { failed++; report.Add(Row(p.Code, f.File, "failed", "", "", "", sw.Elapsed.TotalSeconds, api.LastError)); continue; }

        var status = "Queued";
        if (opts.Wait)
        {
            try { status = await api.WaitForJobAsync(up.Value.JobId); }
            catch (Exception ex) { Log.Warn($"  could not check job {up.Value.JobId}: {ex.Message}"); }
        }
        var ok = status is "Queued" or "Succeeded";
        if (ok) uploaded++; else failed++;
        Log.Write(ok ? ConsoleColor.Green : ConsoleColor.Red, $"  {(ok ? "ok    " : "FAILED")} {f.File} -> document {up.Value.DocumentId}, job {up.Value.JobId}: {status} ({sw.Elapsed.TotalSeconds:0}s)");
        report.Add(Row(p.Code, f.File, ok ? "uploaded" : "failed", up.Value.DocumentId.ToString(), up.Value.JobId.ToString(), status, sw.Elapsed.TotalSeconds, ok ? "" : api.LastError));

        var wait = TimeSpan.FromSeconds(opts.PaceSeconds) - sw.Elapsed;
        if (wait > TimeSpan.Zero) await Task.Delay(wait);
    }
}

var reportPath = Path.Combine(opts.Folder, $"import-report-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
if (!opts.DryRun) File.WriteAllLines(reportPath, report, Encoding.UTF8);
Log.Head($"Done in {total.Elapsed:hh\\:mm\\:ss}. Uploaded {uploaded}, skipped {skipped}, failed {failed}.");
if (!opts.DryRun) Log.Info($"Report: {reportPath}");
if (failed > 0) Log.Warn("Re-run the same command to retry failed files; uploaded ones are skipped. Failed indexing jobs can also be retried on the Jobs page.");
return failed > 0 ? 2 : 0;

static string Row(string code, string file, string result, string doc, string job, string status, double secs, string msg) =>
    string.Join(",", new[] { code, file, result, doc, job, status, secs.ToString("0", CultureInfo.InvariantCulture), msg }.Select(Csv));

static string Csv(string s) => s.Contains(',') || s.Contains('"') || s.Contains('\n') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

// ───────────────────────────── API client ─────────────────────────────

sealed class Api(HttpClient http, Options opts)
{
    private DateTime _tokenTime;
    public string LastError { get; private set; } = "";

    public async Task<bool> LoginAsync()
    {
        try
        {
            var res = await http.PostAsync("auth/login", JsonBody(new { email = opts.Email, password = opts.Password }));
            var body = await res.Content.ReadAsStringAsync();
            if (!res.IsSuccessStatusCode) { Log.Error($"Login failed ({(int)res.StatusCode}): {Problem(body)}"); return false; }
            var token = JsonNode.Parse(body)?["accessToken"]?.GetValue<string>();
            if (string.IsNullOrEmpty(token)) { Log.Error("Login response had no accessToken."); return false; }
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            _tokenTime = DateTime.UtcNow;
            Log.Info($"Signed in as {opts.Email}");
            return true;
        }
        catch (HttpRequestException ex)
        {
            Log.Error($"Cannot reach the API at {opts.Api}: {ex.Message}. Is 'dotnet run' running in KnowBase.API?");
            return false;
        }
    }

    /// <summary>Sends a request; signs in again on 401 or when the token is old, waits and retries on 429/5xx.</summary>
    private async Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> build)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (DateTime.UtcNow - _tokenTime > TimeSpan.FromMinutes(8)) await LoginAsync();
            HttpResponseMessage res;
            try { res = await http.SendAsync(build()); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && attempt < 4)
            {
                Log.Warn($"  network error ({ex.Message}); retrying in 10 s");
                await Task.Delay(10_000);
                continue;
            }
            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt < 3) { await LoginAsync(); continue; }
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < 8)
            {
                var delay = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
                Log.Warn($"  rate limit reached; waiting {delay.TotalSeconds:0} s");
                await Task.Delay(delay);
                continue;
            }
            if ((int)res.StatusCode >= 500 && attempt < 3) { await Task.Delay(5_000 * attempt); continue; }
            return res;
        }
    }

    public async Task<long> EnsureProjectAsync(string code, string name, string description)
    {
        var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, "projects") { Content = JsonBody(new { code, name, description }) });
        var body = await res.Content.ReadAsStringAsync();
        if (res.IsSuccessStatusCode)
        {
            var id = JsonNode.Parse(body)?["id"]?.GetValue<long>() ?? 0;
            Log.Write(ConsoleColor.Green, $"  created project {code} (id {id})");
            return id;
        }
        if (res.StatusCode != HttpStatusCode.Conflict) { Log.Error($"  cannot create project {code} ({(int)res.StatusCode}): {Problem(body)}"); return 0; }

        // Already exists: find it among my projects.
        var list = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"projects?pageSize=200&includeArchived=true&search={Uri.EscapeDataString(code)}"));
        var items = JsonNode.Parse(await list.Content.ReadAsStringAsync())?["items"]?.AsArray();
        var match = items?.FirstOrDefault(i => string.Equals(i?["code"]?.GetValue<string>(), code, StringComparison.OrdinalIgnoreCase));
        if (match is null) { Log.Error($"  project code {code} exists but this account is not a member of it"); return 0; }
        var existing = match["id"]!.GetValue<long>();
        Log.Info($"  using existing project {code} (id {existing})");
        return existing;
    }

    public async Task<HashSet<string>> DocumentTitlesAsync(long projectId)
    {
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var page = 1; page <= 20; page++)
        {
            var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"projects/{projectId}/documents?page={page}&pageSize=200"));
            if (!res.IsSuccessStatusCode) break;
            var node = JsonNode.Parse(await res.Content.ReadAsStringAsync());
            var items = node?["items"]?.AsArray();
            if (items is null || items.Count == 0) break;
            foreach (var i in items)
            {
                var status = i?["status"]?.GetValue<string>();
                if (status is "Failed") continue; // failed documents are uploaded again
                if (i?["title"]?.GetValue<string>() is { } t) titles.Add(t);
            }
            if (page * 200 >= (node?["total"]?.GetValue<int>() ?? 0)) break;
        }
        return titles;
    }

    public async Task<(long DocumentId, long JobId)?> UploadAsync(long projectId, string path, ManifestFile f)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        var res = await SendAsync(() =>
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "file", Path.GetFileName(path));
            form.Add(new StringContent(f.Title), "title");
            form.Add(new StringContent(f.Category), "category");
            if (!string.IsNullOrWhiteSpace(f.Description)) form.Add(new StringContent(f.Description), "description");
            return new HttpRequestMessage(HttpMethod.Post, $"projects/{projectId}/documents") { Content = form };
        });
        var body = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            LastError = $"{(int)res.StatusCode}: {Problem(body)}";
            Log.Write(ConsoleColor.Red, $"  FAILED {Path.GetFileName(path)}: {LastError}");
            return null;
        }
        var n = JsonNode.Parse(body);
        return (n?["documentId"]?.GetValue<long>() ?? 0, n?["jobId"]?.GetValue<long>() ?? 0);
    }

    public async Task<string> WaitForJobAsync(long jobId)
    {
        var until = DateTime.UtcNow.AddMinutes(15);
        var last = "";
        while (DateTime.UtcNow < until)
        {
            await Task.Delay(3_000);
            var res = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"jobs/{jobId}"));
            if (!res.IsSuccessStatusCode) continue;
            var job = JsonNode.Parse(await res.Content.ReadAsStringAsync())?["job"];
            var status = job?["status"]?.GetValue<string>() ?? "";
            if (status != last && status is "RetryScheduled") Log.Warn($"  job {jobId} will retry: {job?["errorCode"]?.GetValue<string>()}");
            last = status;
            if (status is "Succeeded") return status;
            if (status is "Failed" or "Cancelled") { LastError = job?["errorCode"]?.GetValue<string>() ?? status; return status; }
        }
        LastError = "Timed out waiting for indexing; it continues in the background.";
        return "Queued";
    }

    private static StringContent JsonBody(object value) => new(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static string Problem(string body)
    {
        try
        {
            var n = JsonNode.Parse(body);
            var detail = n?["detail"]?.GetValue<string>() ?? n?["title"]?.GetValue<string>();
            var errors = n?["errors"]?.ToJsonString();
            return string.Join(" ", new[] { detail, errors }.Where(s => !string.IsNullOrEmpty(s)));
        }
        catch { return body.Length > 300 ? body[..300] : body; }
    }
}

// ───────────────────────────── Models and helpers ─────────────────────────────

sealed record Manifest(List<ManifestProject> Projects);
sealed record ManifestProject(string Code, string Name, string Description, List<string> Related, List<ManifestFile> Files);
sealed record ManifestFile(string File, string Title, string Category, string? Description);

static class Json
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
}

sealed class Options
{
    public string Api { get; private set; } = "http://localhost:5181";
    public string Folder { get; private set; } = "";
    public string Email { get; private set; } = "";
    public string Password { get; private set; } = "";
    public HashSet<string> Only { get; } = new(StringComparer.OrdinalIgnoreCase);
    public double PaceSeconds { get; private set; } = 5.5;
    public bool Wait { get; private set; } = true;
    public bool DryRun { get; private set; }

    public static Options? Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {args[i]}");
            switch (args[i].ToLowerInvariant())
            {
                case "--api": o.Api = Next(); break;
                case "--folder": o.Folder = Next(); break;
                case "--email": o.Email = Next(); break;
                case "--password": o.Password = Next(); break;
                case "--only": foreach (var c in Next().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) o.Only.Add(c); break;
                case "--pace": o.PaceSeconds = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--no-wait": o.Wait = false; break;
                case "--dry-run": o.DryRun = true; break;
                default: Log.Error($"Unknown option {args[i]}"); return null;
            }
        }
        if (string.IsNullOrWhiteSpace(o.Folder)) { Log.Error("--folder is required (the folder that contains manifest.json)."); return null; }
        o.Email = string.IsNullOrWhiteSpace(o.Email) ? Environment.GetEnvironmentVariable("KH_EMAIL") ?? "" : o.Email;
        o.Password = string.IsNullOrWhiteSpace(o.Password) ? Environment.GetEnvironmentVariable("KH_PASSWORD") ?? "" : o.Password;
        if (!o.DryRun && (o.Email.Length == 0 || o.Password.Length == 0)) { Log.Error("--email and --password are required (or set KH_EMAIL and KH_PASSWORD)."); return null; }
        o.Folder = Path.GetFullPath(o.Folder);
        return o;
    }
}

static class Log
{
    public static void Write(ConsoleColor color, string msg) { var c = Console.ForegroundColor; Console.ForegroundColor = color; Console.WriteLine($"{DateTime.Now:HH:mm:ss} {msg}"); Console.ForegroundColor = c; }
    public static void Info(string msg) => Write(ConsoleColor.Gray, msg);
    public static void Warn(string msg) => Write(ConsoleColor.Yellow, msg);
    public static void Error(string msg) => Write(ConsoleColor.Red, msg);
    public static void Head(string msg) => Write(ConsoleColor.Cyan, msg);
}
