# Authentication setup and validation

## Two connections, two responsibilities

```text
User -> MCP client -> native Functions/App Service authentication -> MCP tool
                                                                  |
                    SQL_AUTH_MODE=Delegated: connection-string login
                    SQL_AUTH_MODE=Passthrough: user assertion -> Entra OBO -> SQL token
                                                                  |
                                                                  SQL
```

Native authentication validates access to the MCP endpoint. It already supports an incoming end-user OAuth identity. The application adds the downstream SQL identity choice. Microsoft's [native MCP authentication documentation](https://learn.microsoft.com/en-us/azure/app-service/configure-authentication-mcp) explicitly calls for a new token via OBO or another delegation mechanism when accessing a downstream resource.

The incoming token targets the MCP API. The exchanged token targets SQL. Sending the incoming MCP token directly to SQL would use the wrong audience. In OAuth terminology OBO is delegated authentication; this project's `Delegated` setting is its existing label for connection-string authentication, which can use a SQL login, managed identity, or another configured identity.

## Application settings

| Setting | Behavior |
| --- | --- |
| `SQL_AUTH_MODE` | Omitted/`Delegated`: preserve connection-string login. `Passthrough`: require the caller's user assertion and obtain a SQL token. Values are case-insensitive; invalid values stop startup. |
| `CONNECTION_STRING` | Required in both modes. Keep the server, database, TLS, and other connection options. Passthrough removes authentication mode, username, password, and integrated-security settings from a copy, including aliases understood by SqlClient. The stored value is unchanged. |
| `OBO_TENANT_ID` | Optional override for the tenant ID discovered from the Function's native Entra issuer. Set it explicitly if the issuer does not identify a single tenant by GUID. |
| `OBO_CLIENT_ID` | Optional override for the Function's own Entra API application ID. This is the registration that accepts the incoming token and authenticates the Function to Entra during the SQL token exchange. |
| `OBO_CREDENTIAL_TYPE` | `ManagedIdentityFederation` (default) or `ClientSecret`. This authenticates the middle tier during OBO; it does not select the SQL user's identity. |
| `OBO_MANAGED_IDENTITY_CLIENT_ID` | Required with federation: client ID of a user-assigned managed identity attached to the Function. The API registration must trust that managed identity. |
| `OBO_CLIENT_SECRET` | Required with `ClientSecret`; use protected application configuration, for example a Key Vault reference. Client secrets are supported credentials, not restricted by this code to development. |
| `SQL_TOKEN_SCOPE` | Defaults to `https://database.windows.net/.default` for public-cloud Azure SQL/Fabric SQL endpoints. Override only for a verified target token contract. |

At Passthrough startup, the Function resolves each missing ID from `identityProviders.azureActiveDirectory.registration` in the platform-provided `WEBSITE_AUTH_V2_CONFIG_JSON`. It reads `clientId` and extracts the tenant GUID from `openIdIssuer`. Automatic discovery supports public-cloud HTTPS issuers at `login.microsoftonline.com` and `sts.windows.net` with a tenant GUID and optional `/v2.0` suffix. For a shared issuer such as `organizations`, supply the intended `OBO_TENANT_ID`. For local development without native configuration, supply both IDs. Startup fails if either ID cannot be resolved. [App Service environment settings](https://learn.microsoft.com/en-us/azure/app-service/reference-app-settings#authentication--authorization) · [Native registration schema](https://learn.microsoft.com/en-us/azure/app-service/configure-authentication-file-based#configuration-file-reference)

The MCP client's identity and allowlist belong to native endpoint authentication. The SQL exchange still requires the user's bearer token, a credential for the Function's registration, consent for delegated SQL access, and the user's data permissions.

Delegated mode requires no OBO configuration. Its SQL identity is **the identity selected by the connection string**, which is not necessarily the Function's managed identity.

Passthrough never falls back to the connection-string login. A missing/malformed bearer header, empty token result, or exchange failure stops database access. The code only reads the invocation's `Authorization` bearer token. It does not treat `X-MS-TOKEN-AAD-ACCESS-TOKEN` as an alternative: provider token-store tokens may have a different resource audience. No token-store setting is required for the bearer-token path.

Example: use an existing connection string with `Authentication=Active Directory Managed Identity;User ID=<mi-client-id>` in both modes. Delegated lets SqlClient use it. Passthrough removes those login settings and assigns the exchanged user's `SqlConnection.AccessToken`. SQL credentials and Windows integrated-security settings are handled the same way. The SQL target must support the Entra access token; ordinary SQL-password support alone does not establish that capability.

## Native Functions authentication and MCP client

Configure these outside the application code before testing Passthrough in Azure:

1. Enable native App Service/Functions authentication for the MCP API, require authentication, and configure its Entra provider, intended tenant/audience, and allowed MCP client applications. Keep the MCP registration specific to this server. Native authentication performs the inbound validation; the helper that reads the header is not a JWT validator.
2. Expose a delegated API scope, for example `api://<function-api-application-id>/user_impersonation`. For native MCP discovery, set `WEBSITE_AUTH_PRM_DEFAULT_WITH_SCOPES` to the exposed scope. The native feature publishes protected-resource metadata.
3. Configure the MCP client to request that scope and send the resulting **user access token on tool requests**. Use Streamable HTTP at `https://<function-app>.azurewebsites.net/runtime/webhooks/mcp`. Key-based or project-managed-identity authentication alone does not carry an end user's assertion for OBO.
4. If relying solely on native OAuth rather than an extension system key, set `AzureFunctionsJobHost__extensions__mcp__system__webhookAuthorizationLevel=Anonymous` (or the corresponding `host.json` option). This removes the **MCP extension key** requirement; native authentication must still require user authentication. Changing an individual function's HTTP access level is not the extension endpoint setting. This code leaves the existing key requirement unchanged.

Sources: [native MCP authorization](https://learn.microsoft.com/en-us/azure/app-service/configure-authentication-mcp), [Functions MCP endpoints and key configuration](https://learn.microsoft.com/en-us/azure/azure-functions/functions-bindings-mcp), and [Functions-to-Foundry connection options](https://learn.microsoft.com/en-us/azure/azure-functions/functions-mcp-foundry-tools).

For Foundry, select **OAuth identity passthrough** for the MCP connection, using the Entra tenant's authorization/token endpoints and the MCP API scope. Register the redirect URI Foundry provides on the OAuth client registration used by that connection, and satisfy the native allowed-client policy. The client credential used by Foundry and the Function's OBO credential serve different hops; a secretless Function does not imply a secretless OAuth client setup. Follow the [current Foundry instructions](https://learn.microsoft.com/en-us/azure/azure-functions/functions-mcp-foundry-tools) for the chosen connection type. Claims that every user always consents once, or that a universal Foundry role/tenant recipe applies to every deployment, are not application guarantees.

## OBO credential and data permissions

The MCP API registration needs the downstream delegated permission for Azure SQL Database (`user_impersonation`) and appropriate consent before OBO; there is no interactive consent UI inside these tool calls. Microsoft's [SQL user-impersonation setup](https://learn.microsoft.com/en-us/azure/app-service/tutorial-connect-app-access-sql-database-as-user-dotnet#3-configure-sql-database-user-impersonation) identifies that permission. Configure one of these middle-tier credentials:

- **Managed identity federation:** attach the user-assigned identity to the Function and create a federated credential on the MCP API registration. In the public cloud, the audience is `api://AzureADTokenExchange`, the subject is the identity's **principal/object ID**, and the configured application setting is its **client ID**. The registration and identity must be in the same tenant. The code obtains a managed-identity assertion and passes it to MSAL; it still requests SQL access **on behalf of the caller**. See [Microsoft's trust setup](https://learn.microsoft.com/en-us/entra/workload-id/workload-identity-federation-config-app-trust-managed-identity).
- **Client secret:** set `OBO_CREDENTIAL_TYPE=ClientSecret` and the API registration's protected `OBO_CLIENT_SECRET`. This is also supported by [Entra OBO](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-on-behalf-of-flow).

Obtaining a SQL token does not grant data access. Provision each intended user or group in the target service and apply the relevant SQL permissions. For Fabric Warehouse/SQL analytics endpoints, connection requires the appropriate workspace role or item Read permission plus data permissions; see [Fabric SQL granular permissions](https://learn.microsoft.com/en-us/fabric/data-warehouse/sql-granular-permissions). OneLake security behavior additionally depends on the item and endpoint access mode; see [OneLake security for SQL analytics endpoints](https://learn.microsoft.com/en-us/fabric/onelake/security/sql-analytics-endpoint-onelake-security). Passthrough to SQL alone is not proof of which deeper data-engine security policy applies.

## Code and transport contract

- `SqlMCP/Program.cs` reads options at startup. `SqlAuthenticationServices.cs` registers caller state and the connection factory per invocation, and a singleton MSAL provider for Passthrough.
- Every Functions wrapper captures the current request header before entering the shared SQL tool. Missing headers clear the caller state. Tool inputs never provide the bearer token.
- `SqlConnectionFactory` strips login settings only for Passthrough, requests the SQL token, then opens the connection. Public shared-tool/factory signatures remain unchanged. The console's parameterless factory retains connection-string behavior regardless of `SQL_AUTH_MODE`.
- `OboTokenProvider` uses MSAL `AcquireTokenOnBehalfOf`. MSAL can reuse cached tokens for the same assertion; one tool invocation does not necessarily mean a new Entra exchange or sign-in-log entry. Different callers' tokens are not shared as one application identity.

The installed MCP extension `1.6.0` declares source commit `f1d51240009737d8df8d55d75c181c6284650d22`. At that revision, [McpTriggerTransportHelper](https://github.com/Azure/azure-functions-mcp-extension/blob/f1d51240009737d8df8d55d75c181c6284650d22/src/Microsoft.Azure.Functions.Extensions.Mcp/Trigger/McpTriggerTransportHelper.cs) copies the current HTTP request headers into transport properties; [HttpTransport](https://github.com/Azure/azure-functions-mcp-extension/blob/f1d51240009737d8df8d55d75c181c6284650d22/src/Microsoft.Azure.Functions.Worker.Extensions.Mcp/Abstractions/HttpTransport.cs) exposes them with case-insensitive header lookup. The focused tests exercise the extension's real transport JSON converter. The documented deployment/test path is Streamable HTTP; legacy SSE's queued invocation behavior has not been validated for caller-token propagation.

## Validation

Local checks use cached dependencies and never contact a database or real Entra tenant:

```powershell
dotnet build MssqlMcp.sln --configuration Release --no-restore
dotnet test MssqlMcp.Tests/MssqlMcp.Tests.csproj --configuration Release --no-restore --filter "FullyQualifiedName~SqlAuthTests|FullyQualifiedName~McpAuthenticationTests|FullyQualifiedName~OboTokenProviderTests"
```

These tests cover mode/config parsing, same-string login cleanup, TLS/target preservation, absence of identity fallback, caller isolation, all seven tool wrappers, and real MSAL OBO request/cache behavior with an in-memory HTTP endpoint. They do not prove live Entra validation, federation, consent, native authentication policies, or SQL permissions. The existing `UnitTests.cs` suite uses a placeholder connection string and creates/drops tables; do not treat it as a database-free test run.

After deploying to an explicitly chosen test environment:

1. In Delegated mode, call `read_data` with `SELECT SUSER_SNAME() AS login_name, ORIGINAL_LOGIN() AS original_login;` and compare against the principal configured in the connection string.
2. Enable Passthrough without changing that connection string. Sign in as user A and run the same query. Confirm the expected user identity at SQL.
3. Repeat with user B and verify the identity changes. Test an existing permission difference or row-security rule with both users; validate the applicable SQL/Fabric/OneLake policy at the actual target.
4. Confirm a missing/invalid user token is rejected by native authentication; if it reaches a tool without a bearer token, the SQL path must fail. Confirm an app-only client token cannot produce an end-user SQL connection. An application exception is not a promise of an HTTP 401 from the MCP tool protocol.
5. Test an invalid audience, missing consent, denied data permission, and a refreshed/expired user token. Each must preserve identity isolation and must never retry as the configured SQL login. Check sanitized telemetry and relevant sign-in logs; do not log bearer tokens, SQL tokens, secrets, or the connection string.

Successful completion of those live checks is required before claiming that end-user identity has been demonstrated all the way to the data. No Azure resource or deployed configuration is changed by the local tests.
