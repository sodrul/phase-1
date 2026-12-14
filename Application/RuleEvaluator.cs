using System.Globalization;
namespace Credit;

sealed class RuleEvaluator(Rules r, DateOnly today)
{
    public readonly List<GateResult> Gates = [];
    public readonly List<CategoryResult> Categories = [];
    public readonly List<Finding> Findings = [];
    public readonly List<Award> Awards = [];
    public readonly List<Reason> Reasons = [];
    static string Text(object x) => Convert.ToString(x, CultureInfo.InvariantCulture)!;
    static decimal Round(decimal x) => decimal.Round(x, 8, MidpointRounding.AwayFromZero);
    static decimal Num(string x) => decimal.Parse(x, CultureInfo.InvariantCulture);

    bool Pass(Gate gate, Dictionary<string, object?> facts)
    {
        var x = facts[gate.FactCode]!;
        return gate.Comparison switch
        {
            "EQ" => x is decimal d ? d == Num(gate.Operand) : Text(x).Equals(gate.Operand, StringComparison.OrdinalIgnoreCase),
            "IN" => gate.Operand.Split(',', StringSplitOptions.TrimEntries).Contains(Text(x)),
            "GTE" => (decimal)x >= Num(gate.Operand),
            "LTE" => (decimal)x <= Num(gate.Operand),
            "GT" => (decimal)x > Num(gate.Operand),
            "LT" => (decimal)x < Num(gate.Operand),
            "BETWEEN" => (decimal)x >= Num(gate.Operand) && (decimal)x <= Num(gate.Second!),
            "TierLTE" => r.Tiers.Where(t => t.GateCode == gate.Code && (decimal)facts[t.SalaryFact]! >= t.FloorSalary).MaxBy(t => t.FloorSalary) is { } tier && (decimal)x <= tier.CeilingPct,
            _ => throw new ConfigurationException(gate.Code)
        };
    }

    Award Evaluate(Parameter p, int n, Dictionary<string, object?> facts)
    {
        if (p.ApplicableFlag != null && facts[p.ApplicableFlag] is false) return new(n, p.Code, null, null, 0, false);
        var input = facts[p.FactCode] ?? throw new ArithmeticException();
        object value = p.Mode switch
        {
            "Status" => input,
            "Duration" => Expressions.Duration((string)input, today, p.DurationUnit),
            "NumberRange" => input,
            _ => facts[p.Divisor!] is decimal denominator && denominator > 0 ? Round((decimal)input * p.Factor / denominator) : throw new ArithmeticException()
        };
        var band = r.Bands.Single(b => b.ParameterCode == p.Code && (value is decimal v ? b.Contains(v) : b.Symbol == Text(value)));
        return new(n, p.Code, band.BandId, Text(value), band.Award, true);
    }
    public Trial Score(int n, decimal amount, int tenor, Dictionary<string, object?> facts)
    {
        var policy = r.Policies.Single();
        var limit = policy.ProductLimit;
        bool decline = false, refer = false;
        void Fail(string action, string code, string explanation)
        {
            decline |= action == "DECLINE"; refer |= action == "REFER";
            Reasons.Add(new(n, code, explanation.Length<=500?explanation:explanation[..500]));
        }
        foreach (var g in r.Gates)
        {
            bool pass = Pass(g, facts);
            Gates.Add(new(n, g.Code, pass, Text(facts[g.FactCode]!)));
            if (!pass) Fail(g.Failure, "G_" + g.Code, g.Explanation);
        }
        if (amount < policy.Minimum) Fail("DECLINE", "MINIMUM", "Amount below the configured minimum.");
        if (decline) return new(n, amount, tenor, null, null, null, 0, "DECLINE");
        decimal raw = 0, available = 0;
        foreach (var cat in r.Categories)
        {
            decimal subtotal = 0, possible = 0;
            foreach (var p in r.Parameters.Where(x => x.CategoryCode == cat.Code))
            {
                var award = Evaluate(p, n, facts); Awards.Add(award);
                if (award.Applicable) possible += p.Points;
                subtotal += award.Earned;
            }
            Categories.Add(new(n, cat.Code, subtotal, possible));
            available += possible; raw += subtotal;
            foreach (var rule in r.Thresholds.Where(t => t.CategoryCode == cat.Code))
            {
                var min = Round(rule.Minimum * possible / cat.Points);
                var passed = subtotal >= min;
                Findings.Add(new(n, rule.Code, min, passed, rule.Effect, rule.Cap));
                if (!passed)
                {
                    Fail(rule.Effect, rule.Code, $"{cat.Title} earned {subtotal:G29} of the required {min:G29} points. {rule.Explanation}");
                    if (rule.Cap != null) limit = Math.Min(limit, rule.Cap.Value);
                }
            }
        }
        if (available == 0) throw new ArithmeticException();
        var final = Invariants.Scale(raw, available, policy.ScaleTo);
        var grade = r.Grades.Single(g => g.Lo <= final && (g.Hi > final || g.Hi == final && g.IncludeHi));
        limit = Math.Min(limit, grade.LoanLimit);
        if (grade.Decision is "DECLINE" or "REFER") Fail(grade.Decision, "GRADE_" + grade.Code, grade.Risk);
        if (!decline && !refer && amount > limit) Reasons.Add(new(n, "LIMIT", "Assessed amount exceeds the effective limit."));
        return new(n, amount, tenor, raw, final, grade.Code, decline ? 0 : limit, decline ? "DECLINE" : refer ? "REFER" : amount > limit ? "REDUCE" : grade.Decision);
    }
}
