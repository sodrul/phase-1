using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
namespace Credit;

public record Credential(string Endpoint, string? TokenEndpoint, string Secret, string? ClientId);
public sealed class ApiConnectorService(HttpClient http, Func<string, string, Credential> vault, byte[] hashKey)
{
    public string Hash(string canonical) => Convert.ToHexString(HMACSHA256.HashData(hashKey, Encoding.UTF8.GetBytes(canonical)));
    static async Task<(JToken Payload, int Status)> Send(HttpClient client, HttpRequestMessage request, CancellationToken ct)
    {
        using var response = await client.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return (DynamicDataExtractor.Json(await response.Content.ReadAsStringAsync(ct)), (int)response.StatusCode);
    }
    public async Task<(SourceCall Call, JToken? Data)> Fetch(string org, Connector connector, string operation, string hash, SortedDictionary<string, JToken> inputs, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew(); int attempts = 0; int? status = null;
        while (attempts++ <= connector.Retries)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(connector.TimeoutMs);
            try
            {
                var credentials = vault(org, connector.SecretRef);
                if (credentials.Endpoint != connector.Endpoint || credentials.TokenEndpoint != connector.TokenEndpoint || new Uri(connector.Endpoint).Scheme != "https") throw new InvalidOperationException();
                var query = new List<string>(); var body = new JObject();
                using var request = new HttpRequestMessage(new HttpMethod(connector.Verb), connector.Endpoint);
                foreach (var (key, value) in inputs)
                {
                    var pair = key.Split(':', 2); var name = pair[1];
                    switch (pair[0])
                    {
                        case "BODY" when connector.Verb == "POST": body[name] = value; break;
                        case "QUERY": query.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value.ToString())); break;
                        case "HEADER" when name.StartsWith("X-", StringComparison.OrdinalIgnoreCase) && !name.Equals("X-Api-Key", StringComparison.OrdinalIgnoreCase): request.Headers.Add(name, value.ToString()); break;
                        default: throw new ConfigurationException("Unsupported placement");
                    }
                }
                if (query.Count > 0) request.RequestUri = new Uri(connector.Endpoint + (connector.Endpoint.Contains('?') ? "&" : "?") + string.Join("&", query));
                if (connector.Verb == "POST") request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");
                switch (connector.Auth)
                {
                    case "Basic": request.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credentials.Secret))); break;
                    case "Bearer": request.Headers.Authorization = new("Bearer", credentials.Secret); break;
                    case "ApiKey": request.Headers.Add("X-Api-Key", credentials.Secret); break;
                    case "OAuth2ClientCredentials":
                        if (connector.TokenEndpoint == null || new Uri(connector.TokenEndpoint).Scheme != "https") throw new ConfigurationException("HTTPS token endpoint required");
                        using (var tokenRequest = new HttpRequestMessage(HttpMethod.Post, connector.TokenEndpoint))
                        {
                            tokenRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string> { { "grant_type", "client_credentials" }, { "client_id", credentials.ClientId! }, { "client_secret", credentials.Secret } });
                            var token = await Send(http, tokenRequest, deadline.Token);
                            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (string?)token.Payload["access_token"] ?? throw new FormatException());
                        }
                        break;
                    default: throw new ConfigurationException("Unsupported authentication");
                }
                var data = await Send(http, request, deadline.Token);
                return (new(operation, hash, data.Status, (int)clock.ElapsedMilliseconds, attempts, "OK"), data.Payload);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                status = ex is HttpRequestException h ? (int?)h.StatusCode : null;
                if (attempts > connector.Retries || status is >= 400 and < 500 and not 429 || ex is not (HttpRequestException or OperationCanceledException)) break;
                await Task.Delay(100 * attempts, ct);
            }
        }
        ct.ThrowIfCancellationRequested();
        return (new(operation, hash, status, (int)clock.ElapsedMilliseconds, attempts, "FAILED"), null);
    }
}

public static class Synthetic
{
    public static JObject Responses(DateOnly today) => JObject.FromObject(new
    {
        CBS = new { data = new { credited = 85000, dateOfBirth = "1990-04-15", kycStatus = "Y", mobileRegistered = true, accountOpenDate = "2014-09-05", conductSatisfactory = true, existingJbLoanEmi = 13000, jbCreditCardLimit = 45000, classifiedOverdueFlag = false, loanHistoryFlag = true, loanLate12M = 0, loanOverdue = false, ccExists = true, ccLate12M = 0, ccOverdue = false, customerId = "TEST-J1" } },
        HRIS = new { data = new { employmentStatus = "PERMANENT", dateOfJoining = "2015-05-04", benefits = 3000 } },
        BANK_STATEMENT = new { data = new { daily = Enumerable.Range(1, 180).Select(i => new { date = today.AddDays(-i).ToString("yyyy-MM-dd"), closing = 42000 + i }) } },
        CRM = new { data = new { kycStatus = "Y", tradeLicenseValid = true, businessStartDate = "2016-01-01", avgMonthlySales = 650000 } },
        CIB = new { data = new { bureauStatus = "CLEAN" } }
    });
}
