using System.Text.Json;
namespace Credit;

// Structural checks on already evaluated outcomes. No band or gate evaluation here.
public static class AuditPolicy
{
    public static void CheckAgainst(this Evaluation e, Rules rules)
    {
        static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
        Assert(e.Trials.Single(t => t.TrialNo == 0).Decision == e.Decision, "Summary decision");
        if (e.Requested == null) Assert(e.Approved == null, "Eligibility only");
        if (e.ParentId != null) Assert(e.Requested > 0, "Selected amount");
        foreach (var f in e.ResolvedFacts)
        {
            var definition = rules.Facts.Single(x => x.Code == f.FactCode);
            Assert(f.Kind == definition.Kind && Enum.TryParse<Origin>(f.Origin, out var origin) && Enum.IsDefined(origin), "Invalid fact metadata");
            if (f.Typed == null)
            {
                if (definition.Missing == "REQUIRED") Assert(e.Decision == "INCOMPLETE" &&
                 e.Reasons.Any(x => x.ReasonCode == "MISSING_" + f.FactCode), "Missing required fact");
                continue;
            }
            using var value = JsonDocument.Parse(f.Typed);
            var v = value.RootElement;
            Assert(f.Kind switch
            {
                "NUMBER" => v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out _),
                "DATE" => v.ValueKind == JsonValueKind.String && DateOnly.TryParseExact(v.GetString(), "yyyy-MM-dd", out _),
                "TEXT" => v.ValueKind == JsonValueKind.String,
                "BOOLEAN" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "SERIES" => v.ValueKind is JsonValueKind.Array or JsonValueKind.Object,
                "ENUM" => v.ValueKind == JsonValueKind.String && rules.Choices.Any(c => c.FactCode == f.FactCode && c.Symbol == v.GetString()),
                _ => false
            }, "Wrong JSON fact type");
        }
        foreach (var t in e.Trials)
        {
            var findings = e.Findings.Where(x => x.TrialNo == t.TrialNo).ToArray();
            var categories = e.CategoryResults.Where(x => x.TrialNo == t.TrialNo).ToDictionary(x => x.CategoryCode);
            foreach (var rule in rules.Thresholds.Where(x => categories.ContainsKey(x.CategoryCode)))
            {
                var result = findings.Single(x => x.RuleCode == rule.Code);
                var category = categories[rule.CategoryCode];
                var maximum = rules.Categories.Single(c => c.Code == rule.CategoryCode).Points;
                Assert(category.Available <= maximum && result.AppliedMinimum == decimal.Round(rule.Minimum * category.Available / maximum, 8, MidpointRounding.AwayFromZero)
                 && result.Passed == (category.Earned >= result.AppliedMinimum) && result.Effect == rule.Effect && result.Cap == rule.Cap, "Threshold mismatch");
            }
            foreach (var f in findings)
                Assert(categories.ContainsKey(rules.Thresholds.Single(x => x.Code == f.RuleCode).CategoryCode), "Missing category");
            var grade = t.GradeCode == null ? null : rules.Grades.Single(x => x.Code == t.GradeCode);
            var actions = e.GateResults.Where(x => x.TrialNo == t.TrialNo && !x.Passed)
             .Select(x => rules.Gates.Single(g => g.Code == x.GateCode).Failure)
             .Concat(findings.Where(x => !x.Passed).Select(x => x.Effect)).Append(grade?.Decision).ToArray();
            if (actions.Contains("DECLINE")) Assert(t.Decision == "DECLINE", "Decline takes precedence");
            else if (actions.Contains("REFER")) Assert(t.Decision == "REFER", "Referral required");
            else if (t.TrialNo > 0 && grade != null)
            {
                var limit = findings.Where(x => !x.Passed && x.Effect == "CAP_LIMIT").Select(x => x.Cap!.Value)
                 .Append(grade.LoanLimit).Append(rules.Policies.Single().ProductLimit).Min();
                Assert(limit == t.EffectiveLimit, "Lowest applicable limit required");
            }
        }
    }
}
