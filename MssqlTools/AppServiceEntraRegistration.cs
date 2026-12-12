using System.Text.Json;
using System.Text.Json.Nodes;

namespace MssqlTools;

internal sealed record AppServiceEntraRegistration(string? TenantId, string? ClientId)
{
    internal static AppServiceEntraRegistration Read(Func<string, string?> readSetting)
    {
        var json = readSetting("WEBSITE_AUTH_V2_CONFIG_JSON");
        if (string.IsNullOrWhiteSpace(json) ||
            string.Equals(readSetting("WEBSITE_AUTH_ENABLED"), "false", StringComparison.OrdinalIgnoreCase))
            return new(null, null);

        try
        {
            var root = JsonNode.Parse(json, new JsonNodeOptions { PropertyNameCaseInsensitive = true });
            var config = root?["properties"] ?? root;
            var provider = config?["identityProviders"]?["azureActiveDirectory"];
            if (config?["platform"]?["enabled"]?.GetValue<bool>() == false ||
                provider?["enabled"]?.GetValue<bool>() == false)
                return new(null, null);

            var registration = provider?["registration"];
            var issuer = registration?["openIdIssuer"]?.GetValue<string>();
            var clientId = registration?["clientId"]?.GetValue<string>();
            return new(TenantFromIssuer(issuer), Guid.TryParseExact(clientId, "D", out var id) ? id.ToString() : null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            // The platform document can include sensitive settings. Never include it in startup errors.
            throw new InvalidOperationException("Cannot read the Entra registration in WEBSITE_AUTH_V2_CONFIG_JSON.");
        }
    }

    private static string? TenantFromIssuer(string? issuer)
    {
        // The OBO provider uses the public-cloud Microsoft Entra authority.
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            uri.Host is not ("login.microsoftonline.com" or "sts.windows.net") || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;

        var segments = uri.AbsolutePath.Trim('/').Split('/');
        if (segments is not ([_] or [_, "v2.0"]) || !Guid.TryParseExact(segments[0], "D", out var tenant))
            return null;
        return tenant.ToString();
    }
}
