using Credit;
using Persistence;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Newtonsoft.Json.Linq;
using System.Data;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 2_000_000);
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = null;
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    o.SerializerOptions.UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow;
});
var config = builder.Configuration;
var users = config.GetSection("Users").Get<User[]>() ?? throw new Exception("Users required");
if (users.Any(u => u.Scopes.Length==0 || u.Key.Length < 32 || string.IsNullOrWhiteSpace(u.Actor)) || users.Select(u => u.Key).Distinct().Count() != users.Length) throw new Exception("Invalid service credentials");
var demo = config.GetValue<bool>("Synthetic");
byte[] Key(string name) => Convert.FromBase64String(config[name] ?? throw new Exception("Configure " + name)) is { Length: 32 } key ? key : throw new Exception("Invalid key length");
var store = new Store(config["CREDIT_SQL"] ?? throw new Exception("Set CREDIT_SQL"), new Keys(Key("AuditKey")));
var secrets = config.GetSection("Profiles").Get<Profile[]>() ?? [];
Credential Secret(string org, string reference) => secrets.Single(x => x.Org == org && x.Reference == reference).Credential;
using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { MaxResponseContentBufferSize = 4_000_000, Timeout = Timeout.InfiniteTimeSpan };
var connector = new ApiConnectorService(http, Secret, Key("FingerprintKey"));
var scoring = new CreditScoreService(store, store, connector, TimeProvider.System, demo);
var app = builder.Build();
app.Use(async (context, next) =>
{
    context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    await next();
});
app.UseDefaultFiles(); app.UseStaticFiles();
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers.CacheControl = "no-store";
    var token = ctx.Request.Headers.Authorization.ToString();
    var user = users.SingleOrDefault(u => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes("Bearer " + u.Key), Encoding.UTF8.GetBytes(token)));
    if (user == null) { ctx.Response.StatusCode = 401; return; }
    ctx.Items["user"] = user;
    try { await next(); }
    catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
    catch (Exception ex)
    {
        var (status, error) = ex switch
        {
            UnauthorizedAccessException => (403, "Scope or role denied"),
            KeyNotFoundException => (404, "Record not found"),
            DBConcurrencyException or SqlException { Number: 51003 or 51004 or 51005 or 2627 or 2601 } => (409, "Conflict. Check the stamp, request ID and maker/checker separation."),
            SqlException { Number: 547 } => (422, "Invalid configuration reference or constraint"),
            SqlException => (503, "Database unavailable"),
            ConfigurationException or InvalidDataException => (422, ex.Message),
            _ => (400, "Invalid request. Check fields, formulas, types and references.")
        };
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(new { Error = error });
    }
});
User Auth(HttpContext ctx, Scope s, string role)
{
    var u = (User)ctx.Items["user"]!;
    if (!u.Scopes.Contains(s) || !u.Roles.Contains(role)) throw new UnauthorizedAccessException();
    return u;
}
object View(Evaluation e) => new
{
    e.EvaluationId,
    e.RequestId,
    e.CorrelationId,
    e.ParentId,
    e.Ver,
    e.Engine,
    Synthetic = demo || e.SourceCalls.Any(x=>x.Outcome=="SIMULATED"),
    e.Requested,
    e.Eligible,
    e.Approved,
    e.Decision,
    e.Trials,
    e.CategoryResults,
    e.Findings,
    e.GateResults,
    e.Awards,
    e.Reasons,
    e.SourceCalls,
    Facts = e.ResolvedFacts.Select(f => new { f.TrialNo, f.FactCode, f.StatusCode, f.Origin, Value = f.FactCode is "dbr_pct" or "proposed_emi" or "avg_balance_6m" ? f.Typed : null })
};
var api = app.MapGroup("/api/v1");
api.MapGet("/session", (HttpContext ctx) =>
{
    var u = (User)ctx.Items["user"]!; return new { u.Actor, u.Scopes, u.Roles, Synthetic = demo };
});
api.MapPost("/credit-score/evaluate", async (HttpContext ctx, ScoreRequest request, CancellationToken ct) =>
{
    Auth(ctx, new(request.OrganizationCode, request.ProductCode), "Evaluate");
    return View(await scoring.Evaluate(request, ct));
});
api.MapGet("/credit-score/{org}/{product}/{id:guid}", async (HttpContext ctx, string org, string product, Guid id, CancellationToken ct) =>
{
    Scope s = new(org, product); Auth(ctx, s, "Evaluate");
    return View(await store.ReadAsync(s, id, ct) ?? throw new KeyNotFoundException());
});
var admin = api.MapGroup("/admin/{org}/{product}");
Scope Route(HttpContext c) => new((string)c.Request.RouteValues["org"]!, (string)c.Request.RouteValues["product"]!);
admin.AddEndpointFilter(async (context, next) => { Auth(context.HttpContext, Route(context.HttpContext), "Read"); return await next(context); });
admin.MapGet("/versions", (HttpContext c, CancellationToken ct) => store.Versions(Route(c), ct));
admin.MapGet("/versions/{v:int}", async (HttpContext c, int v, CancellationToken ct) => await store.LoadAsync(Route(c), v, ct) ?? throw new KeyNotFoundException());
admin.MapGet("/history", (HttpContext c, CancellationToken ct) => store.HistoryAsync(Route(c), ct));
admin.MapGet("/sources", (HttpContext c, CancellationToken ct) => store.Sources(Route(c), ct));
admin.MapPost("/sources", async (HttpContext c, Connector source, CancellationToken ct) =>
{
    var s = Route(c); Auth(c, s, "Edit");
    static bool Allowed(string url, bool synthetic) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme=="https" &&
        uri.UserInfo=="" && uri.Query=="" && uri.Fragment=="" &&
        (!synthetic || uri.Host.EndsWith(".invalid",StringComparison.Ordinal));
    if (!Allowed(source.Endpoint,demo) || source.TokenEndpoint!=null && !Allowed(source.TokenEndpoint,demo)
        || !System.Text.RegularExpressions.Regex.IsMatch(source.SecretRef,@"^vault://[A-Za-z0-9_./-]+$"))
        throw new ArgumentException();
    if (!demo && !secrets.Any(p=>p.Org==s.OrganizationCode && p.Reference==source.SecretRef
        && p.Credential.Endpoint==source.Endpoint && p.Credential.TokenEndpoint==source.TokenEndpoint))
        throw new UnauthorizedAccessException();
    await store.AddSource(s, source, ct); return Results.NoContent();
});
admin.MapPost("/drafts", async (HttpContext c, Draft draft, CancellationToken ct) =>
{
    var s = Route(c); var actor = Auth(c, s, "Edit").Actor;
    return new { Stamp = await store.SaveDraftAsync(s, draft.Version, draft.Rules, actor, null, ct) };
});
admin.MapPut("/drafts/{v:int}", async (HttpContext c, int v, Draft draft, CancellationToken ct) =>
{
    var s = Route(c); var actor = Auth(c, s, "Edit").Actor;
    if (v != draft.Version || draft.Stamp == null) throw new ArgumentException();
    return new { Stamp = await store.SaveDraftAsync(s, v, draft.Rules, actor, draft.Stamp, ct) };
});
admin.MapDelete("/drafts/{v:int}", async (HttpContext c, int v, string stamp, CancellationToken ct) =>
{
    var s = Route(c); await store.Discard(s, v, Auth(c, s, "Edit").Actor, Convert.FromBase64String(stamp), ct); return Results.NoContent();
});
admin.MapPost("/versions/{v:int}/publish", async (HttpContext c, int v, Publish p, CancellationToken ct) =>
{
    var s = Route(c); var actor = Auth(c, s, "Publish").Actor;
    var card = await store.LoadAsync(s, v, ct) ?? throw new KeyNotFoundException();
    if (!card.Stamp.SequenceEqual(p.Stamp)) throw new DBConcurrencyException();
    _ = new Plan(card.Rules);
    if (!demo && card.Sources.Any(source=>!secrets.Any(p=>p.Org==s.OrganizationCode && p.Reference==source.SecretRef
        && p.Credential.Endpoint==source.Endpoint && p.Credential.TokenEndpoint==source.TokenEndpoint)))
        throw new ConfigurationException("Configure approved source profiles before publication.");
    await store.PublishAsync(s, v, p.Stamp, p.ExpectedLive, actor, ct); return Results.NoContent();
});
admin.MapPost("/extract", (TestPath input) =>
{
    var selected = DynamicDataExtractor.Select(DynamicDataExtractor.Json(input.Payload.GetRawText()), input.Path, input.Selection);
    return JsonSerializer.Deserialize<JsonElement>(selected.ToString(Newtonsoft.Json.Formatting.None));
});
admin.MapGet("/samples", () => Results.Text(Synthetic.Responses(scoring.Today).ToString(), "application/json"));
admin.MapPost("/validate", (Rules rules) => { _ = new Plan(rules); return Results.NoContent(); });
admin.MapPost("/simulate", async (HttpContext c, Simulation sim, CancellationToken ct) =>
{
    var s = Route(c); if (s != new Scope(sim.Request.OrganizationCode, sim.Request.ProductCode)) throw new UnauthorizedAccessException();
    var card = new Versioned(s, sim.Version, Lifecycle.Draft, [], sim.Rules, []);
    return View(await scoring.Evaluate(sim.Request, ct, card, sim.Responses == null ? null : (JObject)DynamicDataExtractor.Json(sim.Responses.Value.GetRawText())));
});
app.Run();

record Draft(int Version, Rules Rules, byte[]? Stamp);
record Publish(byte[] Stamp, int ExpectedLive);
record TestPath(JsonElement Payload, string Path, string? Selection);
record Simulation(int Version, Rules Rules, ScoreRequest Request, JsonElement? Responses);
record User(string Actor, string Key, Scope[] Scopes, string[] Roles);
record Profile(string Org, string Reference, Credential Credential);
sealed class Keys(byte[] master) : IKeys
{
    public string Current(Scope s) => "v1";
    public byte[] Resolve(Scope s, string keyRef) => HMACSHA256.HashData(master, Encoding.UTF8.GetBytes($"{keyRef}/{s.OrganizationCode}/{s.ProductCode}"));
}
