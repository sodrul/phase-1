using System.Text.RegularExpressions;
using System.Text.Json;
using System.Globalization;
namespace Credit;

// Pratt-style parser for the small, closed formula language in the SQL snapshots.
sealed class Parser(string formula)
{
    static readonly Regex Token = new(@"\G\s*([A-Za-z_]\w*|\d+(?:\.\d+)?|'[^']*'|==|>=|<=|[!<>+*/(),-])", RegexOptions.CultureInvariant);
    static readonly Dictionary<string, (int Prec, string Op)> Ops = new()
    {
        ["=="] = (1, "EQ"),
        [">="] = (1, "GTE"),
        ["<="] = (1, "LTE"),
        [">"] = (1, "GT"),
        ["<"] = (1, "LT"),
        ["+"] = (2, "ADD"),
        ["-"] = (2, "SUB"),
        ["*"] = (3, "MUL"),
        ["/"] = (3, "DIV")
    };
    int pos;
    string Peek()
    {
        if (pos == formula.Length) return "";
        var m = Token.Match(formula, pos);
        return m.Success ? m.Groups[1].Value : throw new ConfigurationException("Unexpected token");
    }
    string Take() { var t = Peek(); if (t == "") throw new ConfigurationException("Incomplete formula"); pos = Token.Match(formula, pos).Index + Token.Match(formula, pos).Length; return t; }
    Expr Read(int precedence = 0)
    {
        var t = Take(); Expr x;
        if (t == "!") x = new("NOT", [Read(4)]);
        else if (t == "(") { x = Read(); Close(); }
        else if (t[0] == '\'') x = new("VALUE", Value: JsonSerializer.SerializeToElement(t[1..^1]));
        else if (char.IsDigit(t[0])) x = new("VALUE", Value: JsonSerializer.SerializeToElement(decimal.Parse(t, CultureInfo.InvariantCulture)));
        else if (Peek() == "(")
        {
            Take(); List<Expr> args = [Read()]; while (Peek() == ",") { Take(); args.Add(Read()); }
            Close(); x = new(t, args.ToArray());
        }
        else x = new("FACT", Fact: t);
        while (Ops.TryGetValue(Peek(), out var op) && op.Prec > precedence) { Take(); x = new(op.Op, [x, Read(op.Prec)]); }
        return x;
    }
    void Close() { if (Take() != ")") throw new ConfigurationException("Expected closing parenthesis"); }
    public Expr Parse() { if (formula.Length > 500) throw new ConfigurationException("Formula too long"); var e = Read(); return Peek() == "" ? e : throw new ConfigurationException("Trailing token"); }
}
public sealed class Plan
{
    public readonly Dictionary<string, Expr> Formulas = [];
    public readonly HashSet<string> Variable = [];
    public Plan(Rules r)
    {
        if (r.Facts.Length>512 || r.Bindings.Length>2048) throw new ConfigurationException("Too many facts or bindings");
        r.Validate();
        var reasons = r.Gates.Select(g=>"G_"+g.Code).Concat(r.Grades.Select(g=>"GRADE_"+g.Code))
          .Concat(r.Thresholds.Select(t=>t.Code)).Concat(["LIMIT","MINIMUM","INVALID_INPUT"]);
        if (reasons.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=reasons.Count()) throw new ConfigurationException("Duplicate decision reason");
        if (r.Thresholds.Any(t=>!r.Categories.Any(c=>c.Code==t.CategoryCode) || t.Minimum<0 ||
             (t.Effect=="CAP_LIMIT" ? t.Cap is null or <=0 : t.Cap!=null || t.Effect is not ("REFER" or "DECLINE"))))
            throw new ConfigurationException("Invalid threshold or cap");
        if (r.Parameters.Any(x=>!r.Categories.Any(c=>c.Code==x.CategoryCode)) ||
            r.Bands.Any(x=>!r.Parameters.Any(p=>p.Code==x.ParameterCode)))throw new ConfigurationException("Orphan parameter or band");
        var p = r.Policies.Single();
        if (p.ScaleTo <= 0 || p.PolicyId != 1) throw new ConfigurationException("Invalid score scale or policy ID");
        var facts = r.Facts.ToDictionary(f => f.Code);
        foreach (var fact in r.Facts)
        {
            if (fact.Code.Length > 56) throw new ConfigurationException("Fact codes must fit missing-data reason codes");
            if (fact.Missing == "DEFAULT_VALUE")
            {
                if (fact.Fallback == null) throw new ConfigurationException("Default value required");
                _ = DynamicDataExtractor.ConvertValue(r, fact, new Newtonsoft.Json.Linq.JValue(fact.Fallback));
            }
        }
        foreach (var g in r.Gates)
        {
            if (g.Code.Length > 62 || !facts.TryGetValue(g.FactCode, out var f)) throw new ConfigurationException("Unknown gate input");
            if (g.Comparison is "GTE" or "GT" or "LTE" or "LT" or "BETWEEN" or "TierLTE" && f.Kind != "NUMBER") throw new ConfigurationException(g.Code + " needs a numeric input");
            if (f.Kind == "NUMBER" && g.Comparison is not ("TierLTE" or "IN"))
            {
                var lo = decimal.Parse(g.Operand, CultureInfo.InvariantCulture);
                if (g.Comparison == "BETWEEN" && (g.Second == null || decimal.Parse(g.Second, CultureInfo.InvariantCulture) < lo)) throw new ConfigurationException(g.Code + " invalid range");
            }
            if (g.Failure is not ("DECLINE" or "REFER")) throw new ConfigurationException(g.Code + " invalid failure action");
        }
        foreach (var grade in r.Grades)
            if (grade.Code.Length > 58 || grade.Decision is not ("DECLINE" or "REFER" or "AUTO_APPROVE" or "AUTO_APPROVE_CRM")) throw new ConfigurationException("Unsupported grade");
        foreach (var op in r.Operations) if (op.OnError != "TREAT_AS_MISSING") throw new ConfigurationException("Unsupported operation error policy");
        foreach (var input in r.Inputs)
        {
            if (input.Placement is not ("BODY" or "HEADER" or "QUERY") || new[] { input.ConstantCode, input.FactCode, input.FieldCode }.Count(x => x != null) != 1)
                throw new ConfigurationException("Specify one source for " + input.Arg);
        }
        foreach (var b in r.Bindings)
        {
            if (b.WhenFact != null && (!facts.ContainsKey(b.WhenFact) || b.WhenValue == null)) throw new ConfigurationException("Invalid binding condition");
            if (b.Selection is not (null or "Single" or "All" or "First" or "Last")) throw new ConfigurationException("Invalid list selection");
            if (b.Conversion?.StartsWith('{') == true) _ = DynamicDataExtractor.Json(b.Conversion);
            if (b.OperationCode != null && !r.Operations.Any(o => o.Code == b.OperationCode)) throw new ConfigurationException("Missing operation " + b.OperationCode);
        }

        if ((p.Maximum - p.Minimum) / p.IncrementBy > 499) throw new ConfigurationException("Limit search to 500 probes");
        foreach (var g in r.Gates)
            if (g.Comparison is not ("LTE" or "GTE" or "GT" or "LT" or "EQ" or "BETWEEN" or "IN" or "TierLTE")) throw new ConfigurationException(g.Code);
        foreach (var b in r.Bindings.Where(b => b.Origin == "ExternalApi")) DynamicDataExtractor.Validate(b.JsonPath!);
        foreach (var c in r.Calculations)
        {
            var deps = r.Dependencies.Where(d => d.FactCode == c.FactCode).Select(d => d.Needs).ToHashSet();
            switch (c.Strategy)
            {
                case "TrialAmount": Variable.Add(c.FactCode); break;
                case "AvgBalance180Days": DynamicDataExtractor.Validate(c.ArrayPath!); if (deps.Count != 1) throw new ConfigurationException(c.FactCode); break;
                case "VerifiedSalary":
                case "Expression":
                    var expr = new Parser(c.Formula!.Trim()).Parse();
                    if (!deps.SetEquals(Expressions.Dependencies(expr)) || !Expressions.Compatible(Expressions.ResultType(expr, k => r.Facts.Single(f => f.Code == k).Kind), r.Facts.Single(f => f.Code == c.FactCode).Kind)) throw new ConfigurationException("Type or dependency mismatch for " + c.FactCode);
                    Formulas.Add(c.FactCode, expr); break;
                default: throw new ConfigurationException("Unknown strategy");
            }
        }
        int before;
        do
        {
            before = Variable.Count;
            foreach (var d in r.Dependencies) if (Variable.Contains(d.Needs)) Variable.Add(d.FactCode);
            foreach (var b in r.Bindings) if (b.WhenFact != null && Variable.Contains(b.WhenFact) || r.Inputs.Any(i => i.OperationCode == b.OperationCode && i.FactCode != null && Variable.Contains(i.FactCode))) Variable.Add(b.FactCode);
        } while (before != Variable.Count);
    }
}
