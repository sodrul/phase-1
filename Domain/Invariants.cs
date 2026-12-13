namespace Credit;

public static class Invariants
{
    static void Require(bool valid, string code)
    {
        if (!valid) throw new InvalidDataException(code);
    }

    public static decimal Scale(decimal earned, decimal available, decimal scaleTo) =>
     available > 0 && earned >= 0 && earned <= available ? decimal.Round(earned * scaleTo / available, 2, MidpointRounding.AwayFromZero) : throw new InvalidDataException("Invalid total");

    public static bool Contains(this Band b, decimal x) =>
     (b.Lo == null || x > b.Lo || x == b.Lo && b.IncludeLo) &&
     (b.Hi == null || x < b.Hi || x == b.Hi && b.IncludeHi);

    public static void Validate(this Rules r)
    {
        var policy = r.Policies.Single();
        Require(policy.Total > 0 && policy.Total == r.Categories.Sum(c => c.Points), "Category total");
        Require(policy.Minimum > 0 && policy.Maximum >= policy.Minimum && policy.IncrementBy > 0 &&
         (policy.Maximum - policy.Minimum) % policy.IncrementBy == 0 && policy.Maximum <= policy.ProductLimit, "Search bounds");
        foreach (var c in r.Categories)
        {
            Require(c.Points > 0 && c.Points == r.Parameters.Where(p => p.CategoryCode == c.Code).Sum(p => p.Points), c.Code);
            Require(r.Thresholds.Where(t => t.CategoryCode == c.Code).All(t => t.Minimum <= c.Points), c.Code);
        }
        var facts = r.Facts.ToDictionary(x => x.Code);
        foreach (var p in r.Parameters)
        {
            var bands = r.Bands.Where(b => b.ParameterCode == p.Code).OrderBy(b => b.Lo).ThenByDescending(b => b.IncludeLo).ToArray();
            Require(bands.Length > 0 && bands.Max(b => b.Award) == p.Points && bands.All(b => b.Award >= 0), p.Code);
            string kind = facts[p.FactCode].Kind;
            if (p.ApplicableFlag != null) Require(facts[p.ApplicableFlag].Kind == "BOOLEAN", p.Code);
            if (p.Mode == "Status")
            {
                var symbols = r.Choices.Where(x => x.FactCode == p.FactCode).Select(x => x.Symbol);
                Require(kind == "ENUM" && bands.All(b => b.Lo == null && b.Hi == null) &&
                 bands.Select(b => b.Symbol).Order().SequenceEqual(symbols.Order()), p.Code);
                continue;
            }
            Require(p.Mode switch
            {
                "Duration" => kind == "DATE" && p.DurationUnit is "YEARS" or "MONTHS",
                "NumberRange" => kind == "NUMBER",
                "Ratio" or "Percentage" or "BalanceRange" => kind == "NUMBER" && p.Divisor != null && facts[p.Divisor].Kind == "NUMBER",
                _ => false
            }, p.Code);
            Require(bands[0].Lo == p.DomainMin && (p.DomainMin == null || bands[0].IncludeLo) && bands[^1].Hi == null, p.Code);
            Band? prior = null;
            foreach (var b in bands)
            {
                Require(b.Symbol == null && (b.Lo == null || b.Hi == null || b.Lo < b.Hi || b.Lo == b.Hi && b.IncludeLo && b.IncludeHi), p.Code);
                if (prior != null) Require(b.Lo != null && prior.Hi == b.Lo && prior.IncludeHi != b.IncludeLo, "Gap/overlap " + p.Code);
                prior = b;
            }
        }
        decimal edge = 0;
        foreach (var g in r.Grades.OrderBy(g => g.Lo))
        {
            Require(g.Lo == edge && g.Hi > edge && g.IncludeHi == (g.Hi == policy.ScaleTo), g.Code);
            edge = g.Hi;
        }
        Require(edge == policy.ScaleTo && r.Grades.Max(g => g.LoanLimit) == policy.Maximum, "Grade coverage");
        foreach (var g in r.Gates.Where(g => g.Comparison == "TierLTE"))
        {
            var tiers = r.Tiers.Where(t => t.GateCode == g.Code).ToArray();
            Require(tiers.Length > 0 && tiers.All(t => t.SalaryFact == tiers[0].SalaryFact && facts[t.SalaryFact].Kind == "NUMBER") &&
             r.Gates.Any(x => x.FactCode == tiers[0].SalaryFact && x.Comparison == "GTE" && decimal.Parse(x.Operand, System.Globalization.CultureInfo.InvariantCulture) == tiers.Min(t => t.FloorSalary)), g.Code);
        }
        var visiting = new HashSet<string>();
        var done = new HashSet<string>();
        void Visit(string key)
        {
            if (done.Contains(key)) return;
            Require(visiting.Add(key), "Cycle " + key);
            var bindings = r.Bindings.Where(b => b.FactCode == key).ToArray();
            Require(bindings.Length > 0, key);
            foreach (var b in bindings)
            {
                if (b.WhenFact != null) Visit(b.WhenFact);
                Require(b.Origin switch
                {
                    "ExternalApi" => b.OperationCode != null && b.JsonPath?.StartsWith('$') == true,
                    "RequestParam" => r.Fields.Any(x => x.Code == b.FieldCode && x.Kind == facts[key].Kind),
                    "SystemConfig" => r.Constants.Any(x => x.Code == b.ConstantCode && x.Kind == facts[key].Kind),
                    "Calculative" => r.Calculations.Any(x => x.FactCode == key),
                    _ => false
                }, key);
                if (b.OperationCode != null)
                    foreach (var input in r.Inputs.Where(i => i.OperationCode == b.OperationCode && i.FactCode != null)) Visit(input.FactCode!);
            }
            foreach (var dep in r.Dependencies.Where(d => d.FactCode == key)) Visit(dep.Needs);
            visiting.Remove(key);
            done.Add(key);
        }
        foreach (var fact in facts.Keys) Visit(fact);
        foreach (var calc in r.Calculations.Where(c => c.Strategy == "AvgBalance180Days"))
            Require(calc.ArrayPath?.StartsWith('$') == true && calc.DateField != null && calc.BalanceField != null &&
             r.Dependencies.Any(d => d.FactCode == calc.FactCode && facts[d.Needs].Kind == "SERIES"), calc.FactCode);
    }

    public static void Validate(this Evaluation e)
    {
        Require(e.RequestId != Guid.Empty && e.EvaluationId != Guid.Empty && e.CorrelationId != Guid.Empty && Convert.FromHexString(e.Fingerprint).Length == 32, "Identity");
        Require(e.Trials.Count(t => t.TrialNo == 0) == 1 && Enum.IsDefined(Enum.Parse<Outcome>(e.Decision)), "Summary");
        Require(e.Decision != "INCOMPLETE" || e.Reasons.Length > 0, "Missing reason");
        foreach (var trial in e.Trials)
        {
            var failures = e.Findings.Where(x => x.TrialNo == trial.TrialNo && !x.Passed).ToArray();
            if (failures.Any(x => x.Effect == "DECLINE")) Require(trial.Decision == "DECLINE", "Mandatory decline");
            foreach (var x in failures)
            {
                Require(e.Reasons.Any(y => y.TrialNo == trial.TrialNo && y.ReasonCode == x.RuleCode), x.RuleCode);
                if (x.Effect == "CAP_LIMIT" && trial.Decision != "DECLINE") Require(trial.EffectiveLimit <= x.Cap, x.RuleCode);
            }
        }
        foreach (var amount in new[] { e.Eligible, e.Approved }.Where(x => x > 0))
            Require(e.Trials.Any(t => t.TrialNo > 0 && t.Assessed == amount && t.EffectiveLimit >= amount &&
             t.Decision is "ELIGIBLE" or "AUTO_APPROVE" or "AUTO_APPROVE_CRM"), "Untested amount");
        if (e.Decision is "DECLINE" or "REFER" or "INCOMPLETE") Require(!(e.Approved > 0), "Blocked approval");
    }
}
