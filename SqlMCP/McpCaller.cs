using System.Net.Http.Headers;
using Microsoft.Azure.Functions.Worker.Extensions.Mcp;
using MssqlTools;

namespace SqlMCP;

internal static class McpCaller
{
    public static void Capture(ToolInvocationContext context, CallerContext callerContext)
    {
        // Never retain an assertion from a previous call. Native App Service
        // Authentication validates this request's MCP-audience bearer token;
        // MSAL redeems it for a separate SQL-audience token.
        callerContext.BearerToken = null;

        if (context.Transport is HttpTransport httpTransport
            && httpTransport.Headers.TryGetValue("Authorization", out var authorization)
            && AuthenticationHeaderValue.TryParse(authorization, out var header)
            && header.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(header.Parameter)
            && !header.Parameter.Any(c => char.IsWhiteSpace(c) || c == ','))
        {
            callerContext.BearerToken = header.Parameter;
        }

        // Provider-token-store headers can target another audience (for example
        // Graph). They are not a substitute for the incoming MCP access token.
    }
}
