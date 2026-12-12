using Microsoft.Data.SqlClient;
using Moq;
using MssqlTools;

namespace MssqlMcp.Tests;

public sealed class SqlAuthTests
{
    [Fact]
    public async Task Passthrough_WithoutCallerToken_FailsBeforeRequestingSqlToken()
    {
        var tokenProvider = new RecordingOboTokenProvider();
        var factory = new SqlConnectionFactory(
            CreatePassthroughOptions(),
            new CallerContext(),
            tokenProvider);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => factory.GetOpenConnectionAsync());

        Assert.Null(tokenProvider.UserAssertion);
    }

    [Theory]
    [InlineData("User ID=sql-user;Password=example-password")]
    [InlineData("UID=sql-user;PWD=example-password;Authentication=Sql Password")]
    [InlineData("Authentication=Active Directory Managed Identity;User ID=00000000-0000-0000-0000-000000000001")]
    [InlineData("Authentication=Active Directory Password;User ID=user@example.invalid;Password=example-password")]
    [InlineData("Trusted_Connection=True")]
    public async Task Passthrough_RemovesLoginSettingsAndUsesExchangedToken(string loginSettings)
    {
        var configured = "Server=example.invalid,1433;Database=test;Encrypt=True;TrustServerCertificate=False;Application Name=SqlMcp;Connect Timeout=17;" + loginSettings;
        var options = new SqlAuthOptions
        {
            Mode = SqlAuthMode.Passthrough,
            ConnectionString = configured,
            TenantId = "tenant-id",
            ClientId = "client-id",
            ManagedIdentityClientId = "managed-identity-client-id"
        };

        var tokenProvider = new RecordingOboTokenProvider();
        var factory = new SqlConnectionFactory(options, new CallerContext { BearerToken = "caller-token" }, tokenProvider);

        await using var connection = await factory.CreateConnectionAsync();
        var actual = new SqlConnectionStringBuilder(connection.ConnectionString);
        Assert.Equal("caller-token", tokenProvider.UserAssertion);
        Assert.Equal("sql-token", connection.AccessToken);
        Assert.Equal(SqlAuthenticationMethod.NotSpecified, actual.Authentication);
        Assert.False(actual.IntegratedSecurity);
        Assert.Empty(actual.UserID);
        Assert.Empty(actual.Password);
        Assert.Equal("example.invalid,1433", actual.DataSource);
        Assert.Equal("test", actual.InitialCatalog);
        Assert.Equal(SqlConnectionEncryptOption.Mandatory, actual.Encrypt);
        Assert.False(actual.TrustServerCertificate);
        Assert.Equal("SqlMcp", actual.ApplicationName);
        Assert.Equal(17, actual.ConnectTimeout);
        Assert.Equal(configured, options.ConnectionString);
    }

    [Theory]
    [InlineData("Server=example.invalid;Database=test;User ID=sql-user;Password=example-password")]
    [InlineData("Server=example.invalid;Database=test;Authentication=Active Directory Managed Identity;User ID=00000000-0000-0000-0000-000000000001")]
    [InlineData("Server=example.invalid;Database=test;Integrated Security=True")]
    public async Task Delegated_PreservesConfiguredLoginAndDoesNotExchangeTokens(string configured)
    {
        var tokenProvider = new RecordingOboTokenProvider();
        var factory = new SqlConnectionFactory(SqlAuthOptions.ForDelegated(configured),
            new CallerContext { BearerToken = "ignored-caller-token" }, tokenProvider);

        await using var connection = await factory.CreateConnectionAsync();
        Assert.Equal(configured, connection.ConnectionString);
        Assert.True(string.IsNullOrEmpty(connection.AccessToken));
        Assert.Null(tokenProvider.UserAssertion);
    }

    [Fact]
    public void Passthrough_RequiresOBOApplicationConfiguration()
    {
        var options = new SqlAuthOptions
        {
            Mode = SqlAuthMode.Passthrough,
            ConnectionString = "Server=localhost;Database=test;Encrypt=True"
        };

        Assert.Throws<InvalidOperationException>(
            () => new SqlConnectionFactory(options, new CallerContext(), new RecordingOboTokenProvider()));
    }

    [Fact]
    public void DelegatedMode_IsTheDefault()
    {
        var options = SqlAuthOptions.ForDelegated("Server=localhost;Database=test");

        Assert.Equal(SqlAuthMode.Delegated, options.Mode);
    }

    [Fact]
    public void Environment_DefaultsToDelegatedAndDoesNotRequireOBOSettings()
    {
        var options = SqlAuthOptions.FromEnvironment(key => key switch
        {
            "CONNECTION_STRING" => "Server=example.invalid;Database=test;User ID=sql-user;Password=example-password",
            "OBO_CREDENTIAL_TYPE" => "unused-invalid-value",
            "WEBSITE_AUTH_V2_CONFIG_JSON" => throw new Exception("Delegated must not read native auth configuration."),
            _ => null
        });
        Assert.Equal(SqlAuthMode.Delegated, options.Mode);
    }

    [Theory]
    [InlineData("OBO_TENANT_ID")]
    [InlineData("OBO_CLIENT_ID")]
    [InlineData("OBO_MANAGED_IDENTITY_CLIENT_ID")]
    [InlineData("CONNECTION_STRING")]
    public void Environment_MissingRequiredPassthroughSettingFailsAtStartup(string missing)
    {
        var settings = PassthroughSettings();
        settings.Remove(missing);
        var error = Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
        Assert.Contains(missing, error.Message);
    }

    [Theory]
    [InlineData("SQL_AUTH_MODE", "invalid")]
    [InlineData("SQL_AUTH_MODE", "99")]
    [InlineData("OBO_CREDENTIAL_TYPE", "invalid")]
    [InlineData("SQL_TOKEN_SCOPE", "")]
    public void Environment_InvalidSettingFailsAtStartup(string setting, string value)
    {
        var settings = PassthroughSettings();
        settings[setting] = value;
        Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
    }

    [Fact]
    public void Environment_ParsesPassthroughAndClientSecretCaseInsensitively()
    {
        var settings = PassthroughSettings();
        settings["SQL_AUTH_MODE"] = "passthrough";
        settings["OBO_CREDENTIAL_TYPE"] = "clientsecret";
        settings.Remove("OBO_MANAGED_IDENTITY_CLIENT_ID");
        Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
        settings["OBO_CLIENT_SECRET"] = "example-client-secret";
        var options = SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault);
        Assert.Equal(SqlAuthMode.Passthrough, options.Mode);
        Assert.Equal(OboCredentialType.ClientSecret, options.CredentialType);
    }

    private const string NativeTenant = "0ea54ed2-db62-42e6-9782-95e356ab46cd";
    private const string NativeClient = "34117575-06b9-4ad9-be29-f0feb0a7f51c";

    private static Dictionary<string, string?> NativeSettings(string issuer)
    {
        var settings = PassthroughSettings();
        settings.Remove("OBO_CLIENT_ID");
        settings.Remove("OBO_TENANT_ID");
        settings["WEBSITE_AUTH_V2_CONFIG_JSON"] = System.Text.Json.JsonSerializer.Serialize(new
        {
            platform = new { enabled = true },
            identityProviders = new
            {
                azureActiveDirectory = new
                {
                    enabled = true,
                    registration = new { openIdIssuer = issuer, clientId = NativeClient },
                    validation = new { defaultAuthorizationPolicy = new { allowedApplications = new[] { "calling-client" } } }
                }
            }
        });
        return settings;
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/" + NativeTenant + "/v2.0", false)]
    [InlineData("https://sts.windows.net/" + NativeTenant + "/", true)]
    public void Environment_UsesNativeServerRegistration(string issuer, bool armEnvelope)
    {
        var settings = NativeSettings(issuer);
        if (armEnvelope)
            settings["WEBSITE_AUTH_V2_CONFIG_JSON"] = "{\"properties\":" + settings["WEBSITE_AUTH_V2_CONFIG_JSON"] + "}";

        var options = SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault);
        Assert.Equal(NativeTenant, options.TenantId);
        Assert.Equal(NativeClient, options.ClientId);
        Assert.Equal("managed-identity-client-id", options.ManagedIdentityClientId);
    }

    [Theory]
    [InlineData("OBO_TENANT_ID")]
    [InlineData("OBO_CLIENT_ID")]
    public void Environment_UsesExplicitOverrideAndDiscoversOtherId(string setting)
    {
        var settings = NativeSettings("https://login.microsoftonline.com/" + NativeTenant);
        settings[setting] = "explicit-id";
        var options = SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault);
        Assert.Equal(setting == "OBO_TENANT_ID" ? "explicit-id" : NativeTenant, options.TenantId);
        Assert.Equal(setting == "OBO_CLIENT_ID" ? "explicit-id" : NativeClient, options.ClientId);
    }

    [Fact]
    public void Environment_CompleteExplicitSettingsSkipDiscovery()
    {
        var settings = PassthroughSettings();
        settings["WEBSITE_AUTH_V2_CONFIG_JSON"] = "invalid";
        var options = SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault);
        Assert.Equal("tenant-id", options.TenantId);
        Assert.Equal("client-id", options.ClientId);
    }

    [Theory]
    [InlineData("https://login.microsoftonline.com/common/v2.0")]
    [InlineData("https://example.invalid/" + NativeTenant + "/v2.0")]
    [InlineData("http://login.microsoftonline.com/" + NativeTenant)]
    [InlineData("https://login.microsoftonline.com/" + NativeTenant + "/oauth2/token")]
    public void Environment_RequiresTenantSpecificEntraIssuer(string issuer)
    {
        var settings = NativeSettings(issuer);
        var error = Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
        Assert.Contains("OBO_TENANT_ID", error.Message);
    }

    [Theory]
    [InlineData("{\"identityProviders\":{\"google\":{\"registration\":{\"clientId\":\"sensitive-value\"}}}}")]
    [InlineData("{\"identityProviders\":{\"azureActiveDirectory\":{\"registration\":\"sensitive-value\"}}}")]
    [InlineData("{sensitive-value")]
    public void Environment_UnusableNativeConfigFailsWithoutEchoingContents(string json)
    {
        var settings = NativeSettings("unused");
        settings["WEBSITE_AUTH_V2_CONFIG_JSON"] = json;
        var error = Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
        Assert.DoesNotContain("sensitive-value", error.ToString());
    }

    [Theory]
    [InlineData("platform")]
    [InlineData("azureActiveDirectory")]
    [InlineData("WEBSITE_AUTH_ENABLED")]
    public void Environment_DisabledNativeAuthCannotSupplyRegistration(string disabled)
    {
        var settings = NativeSettings("https://login.microsoftonline.com/" + NativeTenant);
        if (disabled == "WEBSITE_AUTH_ENABLED")
            settings[disabled] = "False";
        else
            settings["WEBSITE_AUTH_V2_CONFIG_JSON"] = settings["WEBSITE_AUTH_V2_CONFIG_JSON"]!
                .Replace($"\"{disabled}\":{{\"enabled\":true", $"\"{disabled}\":{{\"enabled\":false");
        Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
    }

    [Fact]
    public void Passthrough_NativeRegistrationStillRequiresOboCredential()
    {
        var settings = NativeSettings("https://login.microsoftonline.com/" + NativeTenant);
        settings.Remove("OBO_MANAGED_IDENTITY_CLIENT_ID");
        var error = Assert.Throws<InvalidOperationException>(() => SqlAuthOptions.FromEnvironment(settings.GetValueOrDefault));
        Assert.Contains("OBO_MANAGED_IDENTITY_CLIENT_ID", error.Message);
    }

    [Fact]
    public async Task Passthrough_ExchangeFailurePropagatesWithoutIdentityFallback()
    {
        var failure = new UnauthorizedAccessException("Example OBO rejection");
        var provider = new Moq.Mock<IOboTokenProvider>();
        provider.Setup(p => p.GetSqlTokenAsync("caller-token", default)).ThrowsAsync(failure);
        var factory = new SqlConnectionFactory(CreatePassthroughOptions(), new CallerContext { BearerToken = "caller-token" }, provider.Object);

        Assert.Same(failure, await Assert.ThrowsAsync<UnauthorizedAccessException>(() => factory.GetOpenConnectionAsync()));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Passthrough_EmptyExchangeResultFailsBeforeOpeningSQL(string sqlToken)
    {
        var provider = new Moq.Mock<IOboTokenProvider>();
        provider.Setup(p => p.GetSqlTokenAsync("caller-token", default)).ReturnsAsync(sqlToken);
        var factory = new SqlConnectionFactory(CreatePassthroughOptions(), new CallerContext { BearerToken = "caller-token" }, provider.Object);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => factory.GetOpenConnectionAsync());
    }

    private static Dictionary<string, string?> PassthroughSettings() => new()
    {
        ["SQL_AUTH_MODE"] = "Passthrough",
        ["CONNECTION_STRING"] = "Server=example.invalid;Database=test",
        ["OBO_TENANT_ID"] = "tenant-id",
        ["OBO_CLIENT_ID"] = "client-id",
        ["OBO_MANAGED_IDENTITY_CLIENT_ID"] = "managed-identity-client-id"
    };

    private static SqlAuthOptions CreatePassthroughOptions() => new()
    {
        Mode = SqlAuthMode.Passthrough,
        ConnectionString = "Server=localhost;Database=test;Encrypt=True",
        TenantId = "tenant-id",
        ClientId = "client-id",
        ManagedIdentityClientId = "managed-identity-client-id"
    };

    private sealed class RecordingOboTokenProvider : IOboTokenProvider
    {
        public string? UserAssertion { get; private set; }

        public Task<string> GetSqlTokenAsync(string userAssertion, CancellationToken cancellationToken = default)
        {
            UserAssertion = userAssertion;
            return Task.FromResult("sql-token");
        }
    }
}
