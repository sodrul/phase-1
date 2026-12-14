using Credit;
using System.Net;
using Newtonsoft.Json.Linq;
internal static class ConnectorChecks
{
    public static async Task Run()
    {
        foreach (var auth in new[] { "Bearer", "Basic", "ApiKey", "OAuth2ClientCredentials" })
        {
            var handler = new Fake(auth);
            using var client = new HttpClient(handler);
            var profile = new Credential("https://demo.invalid/feed", "https://demo.invalid/token", "fake-value", "demo");
            var service = new ApiConnectorService(client, (_, _) => profile, new byte[32]);
            var config = new Connector("CBS", 1, profile.Endpoint, "POST", auth, "vault://demo", profile.TokenEndpoint, 2000, 1);
            var (call, data) = await service.Fetch("JBPLC", config, "CBS", "test", new() { ["BODY:account"] = new JValue("fake"), ["QUERY:days"] = new JValue(180) }, CancellationToken.None);
            if (call.Attempts != 2 || call.HttpStatus != 201 || data?["result"]?.ToString() != "ok" || handler.Error) throw new Exception("Connector " + auth);
            Console.WriteLine("PASS " + auth + " authentication, body/query mapping and retry");
        }
    }
    sealed class Fake(string auth) : HttpMessageHandler
    {
        int count;
        public bool Error;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var content = await r.Content!.ReadAsStringAsync(ct);
            if (r.RequestUri!.AbsolutePath == "/token")
            {
                Error |= !content.Contains("grant_type=client_credentials") || !content.Contains("client_secret=fake-value");
                return new(HttpStatusCode.OK) { Content = new StringContent("{\"access_token\":\"mock\"}") };
            }
            Error |= r.RequestUri.Query != "?days=180" || JObject.Parse(content)["account"]!.ToString() != "fake";
            Error |= auth switch
            {
                "Bearer" => r.Headers.Authorization?.ToString() != "Bearer fake-value",
                "Basic" => r.Headers.Authorization?.ToString() != "Basic ZmFrZS12YWx1ZQ==",
                "ApiKey" => !r.Headers.Contains("X-Api-Key"),
                _ => r.Headers.Authorization?.ToString() != "Bearer mock"
            };
            if (count++ == 0) return new(HttpStatusCode.ServiceUnavailable);
            return new(HttpStatusCode.Created) { Content = new StringContent("{\"result\":\"ok\"}") };
        }
    }
}
