using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;
using static Credit.DynamicDataExtractor;
namespace Credit;

sealed class FactResolver(Versioned card, Plan plan, JObject fields, DateOnly today, ApiConnectorService api, JObject? mocks, CancellationToken ct)
{
    readonly Rules r = card.Rules;
    readonly ConcurrentDictionary<(int, string), Lazy<Task<object?>>> facts = new();
    readonly ConcurrentDictionary<(string, string), Lazy<Task<JToken?>>> calls = new();
    public ConcurrentBag<Resolved> Audit = new();
    public ConcurrentBag<SourceCall> Calls = new();
    public Task<object?> Get(string key, int trial, decimal amount)
    {
        var n = plan.Variable.Contains(key) ? trial : 0;
        return facts.GetOrAdd((n, key), _ => new Lazy<Task<object?>>(() => Resolve(key, n, amount))).Value;
    }
    JToken Constant(string code)
    {
        var c = r.Constants.Single(c => c.Code == code);
        return c.Kind is "NUMBER" or "BOOLEAN" ? Json(c.Literal.ToLowerInvariant()) : new JValue(c.Literal);
    }
    async Task<JToken?> External(string code, int n, decimal amount)
    {
        var op = r.Operations.Single(x => x.Code == code);
        SortedDictionary<string, JToken> inputs = new(StringComparer.Ordinal);
        foreach (var input in r.Inputs.Where(i => i.OperationCode == code))
        {
            var v = input.FieldCode != null ? fields[input.FieldCode] : input.ConstantCode != null ? Constant(input.ConstantCode) : JToken.FromObject(await Get(input.FactCode!, n, amount) ?? throw new FormatException());
            if (v == null || v.Type == JTokenType.Null) throw new FormatException();
            inputs.Add(input.Placement + ":" + input.Arg, v);
        }
        var hash = api.Hash(JsonConvert.SerializeObject(new { card.Scope, op, inputs }));
        async Task<JToken?> Execute()
        {
            if (mocks != null)
            {
                var simulated = mocks[code]; Calls.Add(new(code, hash, simulated == null ? 404 : 200, 0, 1, "SIMULATED")); return simulated;
            }
            var connector = card.Sources.Single(x => x.Api == op.Api && x.Revision == op.Revision);
            var result = await api.Fetch(card.Scope.OrganizationCode, connector, code, hash, inputs, ct);
            Calls.Add(result.Call); return result.Data;
        }
        return await calls.GetOrAdd((code, hash), _ => new Lazy<Task<JToken?>>(Execute)).Value;
    }
    async Task<object> Compute(string key, int n, decimal amount)
    {
        var c = r.Calculations.Single(x => x.FactCode == key);
        if (c.Strategy == "TrialAmount") return amount;
        var deps = r.Dependencies.Where(d => d.FactCode == key).Select(d => d.Needs).ToArray();
        var values = await Task.WhenAll(deps.Select(k => Get(k, n, amount)));
        if (c.Strategy == "AvgBalance180Days") return AvgBalance180Days((JToken)values.Single()!, c, today);
        return Expressions.Run(plan.Formulas[key], k => values[Array.IndexOf(deps, k)] ?? throw new FormatException(), today);
    }
    async Task<object?> Resolve(string key, int n, decimal amount)
    {
        ct.ThrowIfCancellationRequested();
        var f = r.Facts.Single(f => f.Code == key);
        Binding? active = null; JToken? raw = null;
        object? Record(object? value, string status)
        {
            var typed = value is null ? null : JsonConvert.SerializeObject(value);
            Audit.Add(new(n, key, f.Kind, active!.Origin, active.OperationCode ?? active.FieldCode ?? active.ConstantCode ?? key, status, DateTimeOffset.UtcNow, raw?.ToString(Formatting.None), typed));
            return value;
        }
        foreach (var b in r.Bindings.Where(x => x.FactCode == key).OrderBy(x => x.Priority))
        {
            if (b.WhenFact != null && (await Get(b.WhenFact, n, amount))?.ToString() != b.WhenValue) continue;
            active = b;
            try
            {
                raw = b.Origin switch
                {
                    "Calculative" => JToken.FromObject(await Compute(key, n, amount)),
                    "ExternalApi" => Select(await External(b.OperationCode!, n, amount) ?? throw new FormatException(), b.JsonPath!, b.Selection),
                    "SystemConfig" => Constant(b.ConstantCode!),
                    _ => fields[b.FieldCode!]
                };
                if (raw != null)
                {
                    var v = ConvertValue(r, f, raw, b.Conversion);
                    if (v is decimal num && num < 0 && key is "other_bank_emi_total" or "other_bank_cc_limit_total" or "collateral_value" or "existing_jb_loan_emi" or "jb_credit_card_limit" or "loan_late_12m" or "cc_late_12m") throw new FormatException();
                    if (f.Kind == "DATE" && key is "account_open_date" or "date_of_birth" or "date_of_joining" or "business_start_date" && DateOnly.ParseExact((string)v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) > today) throw new FormatException();
                    return Record(v, "OK");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { ct.ThrowIfCancellationRequested(); }
        }
        if (active == null) return null;
        if (f.Missing == "DEFAULT_VALUE" && f.Fallback != null) return Record(ConvertValue(r, f, new JValue(f.Fallback)), "DEFAULTED");
        return Record(null, "MISSING");
    }
}
