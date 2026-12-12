using Microsoft.Data.SqlClient;

namespace MssqlTools;

public enum SqlAuthMode
{
    Delegated,
    Passthrough
}

public enum OboCredentialType
{
    ManagedIdentityFederation,
    ClientSecret
}

public sealed class SqlAuthOptions
{
    public SqlAuthMode Mode { get; init; } = SqlAuthMode.Delegated;
    public required string ConnectionString { get; init; }
    public string? TenantId { get; init; }
    public string? ClientId { get; init; }
    public OboCredentialType CredentialType { get; init; } = OboCredentialType.ManagedIdentityFederation;
    public string? ManagedIdentityClientId { get; init; }
    public string? ClientSecret { get; init; }
    public string SqlScope { get; init; } = "https://database.windows.net/.default";

    public static SqlAuthOptions FromEnvironment()
        => FromEnvironment(Environment.GetEnvironmentVariable);

    internal static SqlAuthOptions FromEnvironment(Func<string, string?> readSetting)
    {
        var connectionString = readSetting("CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("CONNECTION_STRING is not set.");
        }

        var mode = ParseEnum(
            readSetting("SQL_AUTH_MODE"),
            SqlAuthMode.Delegated,
            "SQL_AUTH_MODE");

        var tenantId = readSetting("OBO_TENANT_ID");
        var clientId = readSetting("OBO_CLIENT_ID");
        if (mode == SqlAuthMode.Passthrough &&
            (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId)))
        {
            var registration = AppServiceEntraRegistration.Read(readSetting);
            if (string.IsNullOrWhiteSpace(tenantId))
                tenantId = registration.TenantId;
            if (string.IsNullOrWhiteSpace(clientId))
                clientId = registration.ClientId;
        }

        var options = new SqlAuthOptions
        {
            Mode = mode,
            ConnectionString = connectionString,
            TenantId = tenantId,
            ClientId = clientId,
            CredentialType = mode == SqlAuthMode.Passthrough
                ? ParseEnum(
                    readSetting("OBO_CREDENTIAL_TYPE"),
                    OboCredentialType.ManagedIdentityFederation,
                    "OBO_CREDENTIAL_TYPE")
                : OboCredentialType.ManagedIdentityFederation,
            ManagedIdentityClientId = readSetting("OBO_MANAGED_IDENTITY_CLIENT_ID"),
            ClientSecret = readSetting("OBO_CLIENT_SECRET"),
            SqlScope = readSetting("SQL_TOKEN_SCOPE")
                ?? "https://database.windows.net/.default"
        };

        options.Validate();
        return options;
    }

    public static SqlAuthOptions ForDelegated(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        return new SqlAuthOptions { ConnectionString = connectionString };
    }

    // Keep the configured value intact for Delegated mode. AccessToken cannot be
    // combined with connection-string credentials or another authentication mode.
    internal string GetConnectionString()
    {
        if (Mode != SqlAuthMode.Passthrough)
        {
            return ConnectionString;
        }

        var builder = new SqlConnectionStringBuilder(ConnectionString);
        builder.Remove("Authentication");
        builder.Remove("User ID");
        builder.Remove("Password");
        builder.Remove("Integrated Security");
        return builder.ConnectionString;
    }

    internal void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new InvalidOperationException($"Unsupported SQL_AUTH_MODE value '{Mode}'.");
        }

        if (string.IsNullOrWhiteSpace(ConnectionString))
        {
            throw new InvalidOperationException("CONNECTION_STRING is not set.");
        }

        if (Mode != SqlAuthMode.Passthrough)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(TenantId) || string.IsNullOrWhiteSpace(ClientId))
        {
            var missing = string.IsNullOrWhiteSpace(TenantId) ? "OBO_TENANT_ID" : "OBO_CLIENT_ID";
            throw new InvalidOperationException($"Passthrough could not resolve {missing} from the App Service Entra registration. Configure the registration or set {missing} explicitly.");
        }

        if (string.IsNullOrWhiteSpace(SqlScope))
        {
            throw new InvalidOperationException("SQL_TOKEN_SCOPE cannot be empty.");
        }

        if (!Enum.IsDefined(CredentialType))
        {
            throw new InvalidOperationException($"Unsupported OBO_CREDENTIAL_TYPE value '{CredentialType}'.");
        }

        if (CredentialType == OboCredentialType.ManagedIdentityFederation
            && string.IsNullOrWhiteSpace(ManagedIdentityClientId))
        {
            throw new InvalidOperationException(
                "Passthrough with managed identity federation requires OBO_MANAGED_IDENTITY_CLIENT_ID.");
        }

        if (CredentialType == OboCredentialType.ClientSecret && string.IsNullOrWhiteSpace(ClientSecret))
        {
            throw new InvalidOperationException("Passthrough with a client secret requires OBO_CLIENT_SECRET.");
        }

        // Validate the effective connection string at startup, without changing
        // the stored configuration or exposing its credential values in errors.
        _ = GetConnectionString();
    }

    private static TEnum ParseEnum<TEnum>(string? value, TEnum defaultValue, string settingName)
        where TEnum : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return defaultValue;
        }

        if (Enum.TryParse<TEnum>(value, ignoreCase: true, out var result) && Enum.IsDefined(result))
        {
            return result;
        }

        throw new InvalidOperationException(
            $"Unsupported {settingName} value '{value}'. Supported values: {string.Join(", ", Enum.GetNames<TEnum>())}.");
    }
}
