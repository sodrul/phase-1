using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Credit;
using Microsoft.Data.SqlClient;
using Persistence;

static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}
static bool Invalid(Rules r)
{
    try { r.Validate(); return false; } catch (InvalidDataException) { return true; }
}
static async Task<bool> Fails(Task action, int number)
{
    try { await action; return false; } catch (SqlException ex) when (ex.Number == number) { return true; }
}
static Rules Fixture(string name) => JsonSerializer.Deserialize<Rules>(File.ReadAllText($"fixtures/{name}.json"))!;
var rules = Fixture("E_LOAN");
rules.Validate();
Fixture("SME_WC").Validate();
Check(rules.Categories.Select(x => x.Points).SequenceEqual(new decimal[] { 45, 15, 10, 20, 10 }), "weights and valid fixtures");
Check(Invalid(rules with { Parameters = rules.Parameters[1..] }), "invalid weight");
foreach (bool overlap in new[] { true, false })
    Check(Invalid(rules with { Bands = rules.Bands.Select(b => b.BandId == 2 ? b with { Hi = overlap ? 100000.01m : 99999.99m } : b).ToArray() }), "overlap or gap rejected");
Check(Invalid(rules with { Dependencies = [.. rules.Dependencies, new("existing_debt", "dbr_pct")] }), "calculation cycle");
Check(Invalid(rules with { Inputs = [.. rules.Inputs, new("CBS", "loop", "BODY", null, "customer_id", null)] }), "operation cycle");
decimal Points(string code, decimal x) => rules.Bands.Single(b => b.ParameterCode == code && b.Contains(x)).Award;
Check(Points("AVG_BALANCE", .75m) == 3 && Points("AVG_BALANCE", .75000001m) == 4 &&
 Points("OTHER_CARD_RATIO", 0) == 4 && Points("OTHER_CARD_RATIO", .00000001m) == 3 &&
 Points("DBR", 20) == 20 && Points("DBR", 20.00000001m) == 17 && Points("TAKE_HOME_SALARY", 50000.01m) == 12, "decimal bands");
Check(Invariants.Scale(84.995m, 100, 100) == 85 && Invalid(rules with { Grades = rules.Grades[1..] }), "grade and rounding");
decimal TierAt(decimal salary) => rules.Tiers.Where(x => x.FloorSalary <= salary).MaxBy(x => x.FloorSalary)!.CeilingPct;
Check(TierAt(49999.99m) == 35 && TierAt(50000) == 40 && TierAt(99999.99m) == 40 && TierAt(100000) == 50, "salary tiers");
using var statement = JsonDocument.Parse(File.ReadAllText("fixtures/statement.json"));
var daily = statement.RootElement.GetProperty("data").GetProperty("daily").EnumerateArray().ToArray();
Check(daily.Length == 180 && daily.Select((x, i) => x.GetProperty("date").GetString() == new DateOnly(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd")).All(x => x)
 && daily.Sum(x => x.GetProperty("closing").GetDecimal()) / 180 == 1089.5m, "daily fixture");
await ConnectorChecks.Run();
if (!args.Contains("--sql")) { Console.WriteLine("SQL omitted. Supply --sql for disposable seeded database."); return; }
var cs = Environment.GetEnvironmentVariable("CREDIT_SQL") ?? throw new Exception("Set CREDIT_SQL");
var db = new Store(cs, new TestKeys());
var s = new Scope("JBPLC", "E_LOAN");
var other = new Scope("DEMO", "E_LOAN");
var sme = new Scope("JBPLC", "SME_WC");
var ct = CancellationToken.None;
var pin = (await db.LoadAsync(s, null, ct))!;
pin.Rules.Validate();
var live = pin.Version;
Check(pin.Sources.Length == 3 && (await db.LoadAsync(sme, null, ct))!.Rules.Policies.Single().Maximum == 500000, "connectors and independent products");
var updated = pin.Rules with { Policies = [pin.Rules.Policies.Single() with { IncrementBy = pin.Rules.Policies.Single().IncrementBy == 5000 ? 2500 : 5000 }] };
int v = live + 3;
var first = await db.SaveDraftAsync(s, v, updated, "maker", null, ct);
var stamp = await db.SaveDraftAsync(s, v, updated, "maker", first, ct);
Check(await Fails(db.SaveDraftAsync(s, v, rules, "other", first, ct), 51004), "stale draft");
Check(await Fails(db.PublishAsync(s, v, stamp, live, "maker", ct), 51003), "maker cannot publish");
var second = await db.SaveDraftAsync(s, v + 1, updated, "maker", null, ct);
var race = await Task.WhenAll(Fails(db.PublishAsync(s, v, stamp, live, "checker", ct), 51003), Fails(db.PublishAsync(s, v + 1, second, live, "checker", ct), 51003));
Check(race.Count(x => x) == 1, "one winning publication");
Check((await db.LoadAsync(s, live, ct))!.State == Lifecycle.Retired &&
 (await db.LoadAsync(s, live, ct))!.Rules.Policies.Single() == pin.Rules.Policies.Single() &&
 (await db.LoadAsync(s, null, ct))!.Rules.Policies.Single() == updated.Policies.Single() &&
 (await db.LoadAsync(sme, null, ct))!.Version == 1 && (await db.LoadAsync(other, null, ct))!.Version == 1, "replay and product isolation");
Check((await db.HistoryAsync(s, ct)).Last().Event == "Publish", "configuration history");
var e = new Evaluation(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), live, "test-1", null, null, 20000, null, "ELIGIBLE", "{\"account_no\":\"FICTION-001\"}",
 [new(0, null, null, 72, 72, "B", 20000, "ELIGIBLE"), new(1, 50000, 12, 48, 48, "D", 0, "DECLINE"), new(2, 20000, 12, 72, 72, "B", 20000, "ELIGIBLE")],
 [new("CBS", new string('A', 64), 200, 80, 1, "OK")],
 [new(0, "credited", "NUMBER", "ExternalApi", "CBS", "OK", DateTimeOffset.UtcNow, "85000", "85000"), new(2, "proposed_emi", "NUMBER", "Calculative", "PMT", "OK", DateTimeOffset.UtcNow, "1795", "1795")],
 [new(2, "KYC", true, "Y")],
 [new(1, "REPAYMENT_CAPACITY", 20, 45), new(2, "REPAYMENT_HISTORY", 10, 20)],
 [new(1, "R1", 22, false, "DECLINE", null), new(1, "R2", 30, false, "CAP_LIMIT", 30000), new(2, "R3", 12, false, "CAP_LIMIT", 20000)],
 [new(2, "DBR", 6, "25.56", 17, true)],
 [new(1, "R1", "Repayment Capacity below 22"), new(1, "R2", "Repayment Capacity below 30"), new(2, "R3", "Internal Repayment History below 12")]);
bool Rejected(Evaluation candidate)
{
    try { candidate.Validate(); candidate.CheckAgainst(pin.Rules); return false; }
    catch (InvalidDataException) { return true; }
}
Check(Rejected(e with { Trials = [e.Trials[0], e.Trials[1] with { Decision = "REFER" }, e.Trials[2]] }), "decline overrides referral");
Check(Rejected(e with { GateResults = [new(2, "ADVERSE_LIABILITY", false, "true")] }), "referral blocks approval");
Check(Rejected(e with { ResolvedFacts = [e.ResolvedFacts[0] with { Typed = "true" }] }), "typed audit guard");
Check(Rejected(e with { Eligible = 15000 }), "untested lower amount rejected");
Check(Rejected(e with { Trials = [.. e.Trials.Take(2), e.Trials[2] with { EffectiveLimit = 30000 }] }), "lowest cap enforced");
Check(await Fails(db.SaveAsync(s, e with { Awards = [new(2, "DBR", 999, "", 0, true)] }, ct), 547) && await db.ReadAsync(s, e.EvaluationId, ct) == null, "late child FK rollback");
var ids = await Task.WhenAll(db.SaveAsync(s, e, ct), db.SaveAsync(s, e, ct));
Check(ids.All(id => id == e.EvaluationId) && await db.SaveAsync(s, e with { EvaluationId = Guid.NewGuid() }, ct) == e.EvaluationId, "concurrent and sequential retry");
Check(await Fails(db.SaveAsync(s, e with { Fingerprint = new string('B', 64) }, ct), 51005), "different payload conflict");
Check(JsonSerializer.Serialize(await db.ReadAsync(s, e.EvaluationId, ct)) == JsonSerializer.Serialize(e), "sealed aggregate, decline, caps and trials");
Check(await db.ReadAsync(other, e.EvaluationId, ct) == null && await db.ReadAsync(sme, e.EvaluationId, ct) == null && await db.ByRequestAsync(other, e.RequestId, ct) == null, "wrong scopes cannot read");
var child = e with
{
    EvaluationId = Guid.NewGuid(),
    RequestId = Guid.NewGuid(),
    ParentId = e.EvaluationId,
    Requested = 25000,
    Approved = 20000,
    Decision = "AUTO_APPROVE",
    Trials = [new(0, null, null, 72, 72, "B", 20000, "AUTO_APPROVE"), .. e.Trials.Skip(1), new(3, 25000, 12, 72, 72, "B", 20000, "REDUCE")],
    CategoryResults = [.. e.CategoryResults, new(3, "REPAYMENT_HISTORY", 10, 20)],
    Findings = [.. e.Findings, new(3, "R3", 12, false, "CAP_LIMIT", 20000)],
    Reasons = [.. e.Reasons, new(3, "R3", "Internal Repayment History below 12")]
};
Check(await Fails(db.SaveAsync(s, child with { Ver = (await db.LoadAsync(s, null, ct))!.Version }, ct), 547), "assessment must keep parent version");
Check(await db.SaveAsync(s, child, ct) == child.EvaluationId, "assessment on old version");
await using var conn = new SqlConnection(cs);
await conn.OpenAsync();
using var cmd = new SqlCommand("""
 SELECT COUNT(*) FROM dbo.cs_evaluation_threshold WHERE EvaluationId=@id AND Passed=0
 AND NOT EXISTS(SELECT 1 FROM dbo.cs_evaluation_fact WHERE EvaluationId=@id AND (Raw IS NOT NULL OR Typed IS NOT NULL))
 """, conn);
cmd.Parameters.AddWithValue("@id", e.EvaluationId);
Check((int)(await cmd.ExecuteScalarAsync())! == 3, "relational findings and redaction");
cmd.CommandText = "UPDATE dbo.cs_grade SET LoanLimit=1 WHERE Org='JBPLC' AND Product='E_LOAN' AND Ver=1";
Check(await Fails(cmd.ExecuteNonQueryAsync(), 51002), "immutable grades");
sealed class TestKeys : IKeys
{
    readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    public string Current(Scope scope) => "test-only";
    public byte[] Resolve(Scope scope, string keyRef) => key;
}
