using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Identity.Client;
using MssqlTools;

namespace MssqlMcp.Tests;

public sealed class OboTokenProviderTests
{
    private const string TenantId = "00000000-0000-0000-0000-000000000001";
    private const string ClientId = "00000000-0000-0000-0000-000000000002";

    [Fact]
    public async Task ExchangesEachUserAssertionForSqlScopeAndCachesUsersSeparately()
    {
        using var endpoint = new TokenEndpoint();
        var provider = CreateProvider(endpoint);

        var a = await provider.GetSqlTokenAsync("assertion-user-a");
        var b = await provider.GetSqlTokenAsync("assertion-user-b");
        var aAgain = await provider.GetSqlTokenAsync("assertion-user-a");

        Assert.Equal("sql-token-for-assertion-user-a", a);
        Assert.Equal("sql-token-for-assertion-user-b", b);
        Assert.Equal(a, aAgain);
        Assert.Equal(2, endpoint.Requests.Count);
        Assert.Equal(new[] { "assertion-user-a", "assertion-user-b" }, endpoint.Requests.Select(r => r["assertion"]));
        Assert.All(endpoint.Requests, request =>
        {
            Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", request["grant_type"]);
            Assert.Equal("on_behalf_of", request["requested_token_use"]);
            Assert.Contains("https://database.windows.net/.default", request["scope"].Split(' '));
            Assert.Equal(ClientId, request["client_id"]);
        });
    }

    [Fact]
    public async Task RejectedAssertionPropagatesEntraError()
    {
        using var endpoint = new TokenEndpoint { Reject = true };
        var provider = CreateProvider(endpoint);
        var error = await Assert.ThrowsAsync<MsalUiRequiredException>(() => provider.GetSqlTokenAsync("invalid-assertion"));
        Assert.Equal("invalid_grant", error.ErrorCode);
        Assert.Single(endpoint.Requests);
    }

    private static OboTokenProvider CreateProvider(TokenEndpoint endpoint)
    {
        // Real MSAL request construction and cache; HTTP is intercepted in memory.
        // These tests cannot prove Entra consent/signature checks or a live SQL login.
        var app = ConfidentialClientApplicationBuilder.Create(ClientId)
            .WithAuthority($"https://login.microsoftonline.com/{TenantId}", validateAuthority: false)
            .WithInstanceDiscovery(false)
            .WithClientSecret("example-client-secret")
            .WithHttpClientFactory(endpoint)
            .Build();
        var options = new SqlAuthOptions
        {
            Mode = SqlAuthMode.Passthrough,
            ConnectionString = "Server=example.invalid;Database=test",
            TenantId = TenantId, ClientId = ClientId,
            CredentialType = OboCredentialType.ClientSecret, ClientSecret = "example-client-secret"
        };
        return new OboTokenProvider(options, app);
    }

    private sealed class TokenEndpoint : HttpMessageHandler, IMsalHttpClientFactory
    {
        private readonly HttpClient _client;
        public List<Dictionary<string, string>> Requests { get; } = [];
        public bool Reject { get; init; }
        public TokenEndpoint() => _client = new HttpClient(this, disposeHandler: false);
        public HttpClient GetHttpClient() => _client;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("login.microsoftonline.com", request.RequestUri!.Host);
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath.EndsWith("/.well-known/openid-configuration"))
            {
                return Json(HttpStatusCode.OK, new
                {
                    authorization_endpoint = $"https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/authorize",
                    token_endpoint = $"https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token",
                    issuer = $"https://login.microsoftonline.com/{TenantId}/v2.0"
                });
            }

            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal($"/{TenantId}/oauth2/v2.0/token", request.RequestUri.AbsolutePath);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var fields = body.Split('&').Select(p => p.Split('=', 2))
                .ToDictionary(p => WebUtility.UrlDecode(p[0]), p => WebUtility.UrlDecode(p[1]));
            Requests.Add(fields);
            if (Reject)
                return Json(HttpStatusCode.BadRequest, new { error = "invalid_grant", error_description = "Synthetic rejected assertion" });

            return Json(HttpStatusCode.OK, new
            {
                token_type = "Bearer", expires_in = 3600,
                access_token = "sql-token-for-" + fields["assertion"],
                scope = "https://database.windows.net/.default",
                client_info = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { uid = fields["assertion"], utid = TenantId }))).TrimEnd('=').Replace('+', '-').Replace('/', '_')
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object payload) => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        protected override void Dispose(bool disposing)
        {
            if (disposing) _client.Dispose();
            base.Dispose(disposing);
        }
    }
}
