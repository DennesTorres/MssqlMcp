using System.Text.Json;
using Microsoft.Azure.Functions.Worker.Extensions.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MssqlTools;
using SqlMCP;

namespace MssqlMcp.Tests;

public sealed class McpAuthenticationTests
{
    [Theory]
    [InlineData("Authorization", "Bearer caller-token")]
    [InlineData("authorization", "bearer caller-token")]
    public void Capture_ReadsTheSerializedTransportHeaders(string key, string value)
    {
        // Exercise the extension's real transport converter, using the envelope
        // emitted by McpTriggerTransportHelper in extension 1.6.0.
        var json = JsonSerializer.Serialize(new
        {
            name = "read_data",
            transport = new { name = "http-streamable", properties = new { headers = new Dictionary<string, string> { [key] = value } } }
        });
        var invocation = JsonSerializer.Deserialize<ToolInvocationContext>(json)!;
        var caller = new CallerContext();
        McpCaller.Capture(invocation, caller);
        Assert.Equal("caller-token", caller.BearerToken);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Basic example")]
    [InlineData("Bearer")]
    [InlineData("Bearer first, Bearer second")]
    [InlineData("Bearer first second")]
    public void Capture_ClearsPreviousTokenAndDoesNotUseProviderTokenStore(string? authorization)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-MS-TOKEN-AAD-ACCESS-TOKEN"] = "provider-token-for-other-audience"
        };
        if (authorization is not null) headers["Authorization"] = authorization;
        var caller = new CallerContext { BearerToken = "previous-call" };
        McpCaller.Capture(new ToolInvocationContext { Name = "read_data", Transport = new HttpTransport("http-streamable") { Headers = headers } }, caller);
        Assert.Null(caller.BearerToken);
    }

    [Fact]
    public void Capture_MissingTransportClearsCaller()
    {
        var caller = new CallerContext { BearerToken = "previous-call" };
        McpCaller.Capture(new ToolInvocationContext { Name = "read_data" }, caller);
        Assert.Null(caller.BearerToken);
    }

    [Fact]
    public async Task InvocationScopesKeepConcurrentCallersSeparate()
    {
        var services = new ServiceCollection().AddLogging().AddSqlAuthentication(PassthroughOptions());
        services.AddSingleton<IOboTokenProvider, EchoTokenProvider>();
        await using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var first = root.CreateAsyncScope();
        await using var second = root.CreateAsyncScope();
        var firstCaller = first.ServiceProvider.GetRequiredService<CallerContext>();
        var secondCaller = second.ServiceProvider.GetRequiredService<CallerContext>();
        McpCaller.Capture(Invocation("user-a"), firstCaller);
        McpCaller.Capture(Invocation("user-b"), secondCaller);
        var firstFactory = (SqlConnectionFactory)first.ServiceProvider.GetRequiredService<ISqlConnectionFactory>();
        var secondFactory = (SqlConnectionFactory)second.ServiceProvider.GetRequiredService<ISqlConnectionFactory>();
        var connections = await Task.WhenAll(firstFactory.CreateConnectionAsync(), secondFactory.CreateConnectionAsync());
        using var a = connections[0];
        using var b = connections[1];
        Assert.NotSame(firstCaller, secondCaller);
        Assert.NotSame(firstFactory, secondFactory);
        Assert.Equal("sql-for-user-a", a.AccessToken);
        Assert.Equal("sql-for-user-b", b.AccessToken);
        Assert.Same(first.ServiceProvider.GetRequiredService<IOboTokenProvider>(), second.ServiceProvider.GetRequiredService<IOboTokenProvider>());
    }

    [Fact]
    public async Task DelegatedDIRequiresNoCallerOrOBOConfiguration()
    {
        var configured = "Server=example.invalid;Database=test;User ID=sql-user;Password=example-password";
        var services = new ServiceCollection().AddLogging().AddSqlAuthentication(SqlAuthOptions.ForDelegated(configured));
        await using var root = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = root.CreateAsyncScope();
        Assert.Null(scope.ServiceProvider.GetService<IOboTokenProvider>());
        var factory = (SqlConnectionFactory)scope.ServiceProvider.GetRequiredService<ISqlConnectionFactory>();
        using var connection = await factory.CreateConnectionAsync();
        Assert.Equal(configured, connection.ConnectionString);
        Assert.True(string.IsNullOrEmpty(connection.AccessToken));
    }

    [Theory]
    [InlineData("CreateTable")]
    [InlineData("DescribeTable")]
    [InlineData("DropTable")]
    [InlineData("InsertData")]
    [InlineData("ListTables")]
    [InlineData("ReadData")]
    [InlineData("UpdateData")]
    public async Task EveryToolCapturesItsCallerBeforeDatabaseAccess(string operation)
    {
        var caller = new CallerContext();
        var factory = new CaptureCheckingFactory(caller);
        var tools = new SqlMCP.Tools.Tools(factory, new MssqlTools.Tools(factory, NullLogger<MssqlTools.Tools>.Instance), caller, NullLogger<SqlMCP.Tools.Tools>.Instance);
        var method = typeof(SqlMCP.Tools.Tools).GetMethod(operation)!;
        var args = operation == "ListTables" ? new object[] { Invocation("current-user") } : new object[] { Invocation("current-user"), "unused" };
        var task = (Task)method.Invoke(tools, args)!;
        await Assert.ThrowsAsync<DatabaseBoundaryReachedException>(() => task);
        Assert.Equal("current-user", factory.CapturedToken);
    }

    private static ToolInvocationContext Invocation(string token) => new()
    {
        Name = "test",
        Transport = new HttpTransport("http-streamable") { Headers = new(StringComparer.OrdinalIgnoreCase) { ["Authorization"] = "Bearer " + token } }
    };

    private static SqlAuthOptions PassthroughOptions() => new()
    {
        Mode = SqlAuthMode.Passthrough,
        ConnectionString = "Server=example.invalid;Database=test",
        TenantId = "tenant-id", ClientId = "client-id", ManagedIdentityClientId = "managed-identity-client-id"
    };

    private sealed class EchoTokenProvider : IOboTokenProvider
    {
        public async Task<string> GetSqlTokenAsync(string userAssertion, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return "sql-for-" + userAssertion;
        }
    }

    private sealed class DatabaseBoundaryReachedException : Exception;

    private sealed class CaptureCheckingFactory(CallerContext caller) : ISqlConnectionFactory
    {
        public string? CapturedToken { get; private set; }
        public Task<Microsoft.Data.SqlClient.SqlConnection> GetOpenConnectionAsync()
        {
            CapturedToken = caller.BearerToken;
            throw new DatabaseBoundaryReachedException();
        }
    }
}
