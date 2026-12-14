using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Credit;

public record ScoreRequest(string OrganizationCode, string ProductCode, Guid RequestId, Guid? CorrelationId,
 Dictionary<string, System.Text.Json.JsonElement> Fields, decimal? RequestedAmount = null, int? TenorMonths = null, Guid? ParentId = null);

public sealed class CreditScoreService(IScorecards cards, IEvaluations audits, ApiConnectorService api, TimeProvider clock, bool demo)
{
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(clock.GetUtcNow(), "Asia/Dhaka").DateTime);
    public async Task<Evaluation> Evaluate(ScoreRequest request, CancellationToken ct, Versioned? simulation = null, JObject? responses = null)
    {
        var scope = new Scope(request.OrganizationCode, request.ProductCode);
        var today = Today;
        var requested = request.RequestedAmount;
        var fields = (JObject)DynamicDataExtractor.Json(System.Text.Json.JsonSerializer.Serialize(request.Fields));
        if (request.RequestId == Guid.Empty || request.CorrelationId == Guid.Empty || requested <= 0 || requested > 999999999999m || requested is decimal m && decimal.Round(m, 2) != m || request.TenorMonths is <= 0 or > 600 || fields.ContainsKey("requested_amount") || fields.ContainsKey("tenor_months")) throw new ArgumentException();
        var hash = api.Hash(JsonConvert.SerializeObject(new { scope, request.ParentId, requested, request.TenorMonths, Inputs = fields.Properties().OrderBy(p => p.Name, StringComparer.Ordinal).Select(p => new { p.Name, p.Value }) }));
        if (simulation == null && await audits.ByRequestAsync(scope, request.RequestId, ct) is { } existing)
            return existing.Fingerprint == hash ? existing : throw new System.Data.DBConcurrencyException();
        int? pinned = null;
        if (request.ParentId is Guid parent)
        {
            if (simulation != null || requested == null || fields.Count > 0) throw new ArgumentException();
            var prior = await audits.ReadAsync(scope, parent, ct) ?? throw new KeyNotFoundException();
            if (prior.Requested != null || prior.Decision != "ELIGIBLE") throw new ArgumentException();
            fields = (JObject)DynamicDataExtractor.Json(prior.RequestJson);
            pinned = prior.Ver;
        }
        if (requested != null) fields["requested_amount"] = requested;
        var card = simulation ?? await cards.LoadAsync(scope, pinned, ct) ?? throw new KeyNotFoundException();
        var r = card.Rules; var plan = new Plan(r); var policy = r.Policies.Single();
        if (fields.Properties().Any(x => !r.Fields.Any(f => f.Code == x.Name) || x.Value is not JValue)) throw new ArgumentException();
        if (request.TenorMonths != null && !r.Fields.Any(x=>x.Code=="tenor_months")) throw new ArgumentException();
        if (request.TenorMonths != null) fields["tenor_months"] = request.TenorMonths;
        int tenor = (int?)fields["tenor_months"] ?? int.Parse(r.Facts.FirstOrDefault(f => f.Code == "tenor_months")?.Fallback ?? "12");
        if (tenor is <1 or >600) throw new ConfigurationException("Invalid tenor");
        var resolver = new FactResolver(card, plan, fields, today, api, simulation != null || demo ? responses ?? Synthetic.Responses(today) : null, ct);
        List<Trial> trials = []; var engine = new RuleEvaluator(r, today);
        var missing = r.Fields.Where(f => (f.Mandatory || f.RequiredFor != null && f.RequiredFor == (string?)fields["segment"]) && string.IsNullOrWhiteSpace((string?)fields[f.Code])).Select(f => f.Code).ToHashSet();
        Trial? winner = null, offer = null;
        bool incomplete = missing.Count > 0;
        var probes = new List<decimal>();
        for (var a = policy.Maximum; a >= policy.Minimum; a -= policy.IncrementBy) probes.Add(a);
        if (requested is decimal selected && !probes.Contains(selected)) probes.Add(selected);
        // Include a selected off-grid amount. Never infer affordability by clamping.
        foreach (var amount in probes.OrderDescending())
        {
            if (incomplete) break;
            ct.ThrowIfCancellationRequested();
            var n = trials.Count + 1;
            var values = await Task.WhenAll(r.Facts.Select(f => resolver.Get(f.Code, n, amount)));
            var map = r.Facts.Select((f, i) => (f.Code, values[i])).ToDictionary(x => x.Code, x => x.Item2);
            foreach (var row in resolver.Audit.Where(x => x.StatusCode == "MISSING" && r.Facts.Any(f => f.Code == x.FactCode && f.Missing == "REQUIRED"))) missing.Add(row.FactCode);
            var trial = new Trial(n, amount, tenor, null, null, null, null, "INCOMPLETE");
            var local = new RuleEvaluator(r, today);
            if (missing.Count == 0)
            {
                try
                {
                    trial = local.Score(n, amount, tenor, map);
                    engine.Gates.AddRange(local.Gates); engine.Awards.AddRange(local.Awards);
                    engine.Categories.AddRange(local.Categories); engine.Findings.AddRange(local.Findings); engine.Reasons.AddRange(local.Reasons);
                }
                catch (Exception ex) when (ex is ArithmeticException or InvalidOperationException or FormatException or NullReferenceException)
                {
                    engine.Reasons.Add(new(n, "INVALID_INPUT", "A scoring input is invalid or outside its domain."));
                }
            }
            trials.Add(trial);
            incomplete = trial.Decision == "INCOMPLETE";
            if (trial.Decision is "AUTO_APPROVE" or "AUTO_APPROVE_CRM" or "ELIGIBLE" && amount >= policy.Minimum)
            {
                winner ??= trial;
                if (requested == null) break;
                if (amount <= requested) { offer = trial; break; }
            }
        }
        foreach (var code in missing) engine.Reasons.Add(new(0, "MISSING_" + code, "Required data unavailable for " + code));
        var chosen = incomplete ? trials.LastOrDefault() : offer ?? (requested == null ? winner : null) ?? trials.LastOrDefault(t => t.Decision == "REFER") ?? trials.LastOrDefault();
        string decision = incomplete ? "INCOMPLETE" : requested != null && offer != null ? offer.Decision : requested == null && winner != null ? "ELIGIBLE" : trials.Any(t => t.Decision == "REFER") ? "REFER" : "DECLINE";
        if (requested < policy.Minimum) engine.Reasons.Add(new(0, "BELOW_MINIMUM", "Requested amount is below the product minimum."));
        trials.Insert(0, new(0, chosen?.Assessed, tenor, chosen?.RawScore, chosen?.FinalScore, chosen?.GradeCode, chosen?.EffectiveLimit, decision));
        var audit = new Evaluation(Guid.NewGuid(), request.RequestId, request.CorrelationId ?? Guid.NewGuid(), hash, card.Version, "2.0", request.ParentId, requested, incomplete ? null : winner?.Assessed, offer?.Assessed, decision, fields.ToString(Formatting.None), [.. trials], [.. resolver.Calls], [.. resolver.Audit], [.. engine.Gates], [.. engine.Categories], [.. engine.Findings], [.. engine.Awards], [.. engine.Reasons]);
        audit.Validate(); audit.CheckAgainst(r);
        if (simulation != null) return audit;
        var id = await audits.SaveAsync(scope, audit, ct);
        return id == audit.EvaluationId ? audit : (await audits.ReadAsync(scope, id, ct))!;
    }
}
