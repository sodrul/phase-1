using System.Globalization;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using System.Text.RegularExpressions;
namespace Credit;

public static class DynamicDataExtractor
{
    public static JToken Json(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Decimal, MaxDepth = 64 };
        return JToken.ReadFrom(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
    }
    public static void Validate(string path)
    {
        if (path.Length > 300 || !Regex.IsMatch(path, @"^\$(?:\.[\w-]+|\[(?:\d+|\*)\])*$", RegexOptions.NonBacktracking))
            throw new ConfigurationException("Use $.property, [index] or [*]");
    }
    public static JToken Select(JToken source, string path, string? selection)
    {
        Validate(path);
        var items = source.SelectTokens(path);
        return selection switch { "All" when path != "$" => new JArray(items), "First" => items.First(), "Last" => items.Last(), _ => items.Single() };
    }
    public static object ConvertValue(Rules r, Fact f, JToken token, string? conversion = null)
    {
        if (token.Type is JTokenType.Null or JTokenType.Undefined) throw new FormatException();
        if (conversion?.StartsWith('{') == true) token = Json(conversion)[token.ToString()] ?? throw new FormatException();
        var s = token is JValue v ? Convert.ToString(v.Value, CultureInfo.InvariantCulture)! : "";
        return f.Kind switch
        {
            "NUMBER" => decimal.Round(decimal.Parse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), 8, MidpointRounding.AwayFromZero),
            "BOOLEAN" => bool.Parse(s),
            "DATE" => DateOnly.ParseExact(s, conversion ?? "yyyy-MM-dd", CultureInfo.InvariantCulture).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "ENUM" when r.Choices.Any(x => x.FactCode == f.Code && x.Symbol == s) => s,
            "TEXT" when !string.IsNullOrWhiteSpace(s) => s,
            "SERIES" when token is JArray or JObject => (object)token,
            _ => throw new FormatException()
        };
    }
    public static decimal AvgBalance180Days(JToken statement, Calculation c, DateOnly today)
    {
        var days = new HashSet<DateOnly>(); decimal total = 0;
        foreach (var row in (JArray)Select(statement, c.ArrayPath!, null))
        {
            var date = DateOnly.ParseExact((string)row[c.DateField!]!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            var balance = row[c.BalanceField!];
            if (!days.Add(date) || date >= today || date < today.AddDays(-180) || balance?.Type is not (JTokenType.Float or JTokenType.Integer)) throw new FormatException();
            total += (decimal)balance;
        }
        return days.Count == 180 ? decimal.Round(total / 180, 8, MidpointRounding.AwayFromZero) : throw new FormatException();
    }
}
