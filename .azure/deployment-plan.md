# Azure Deployment Plan

## Status
Historical deployment proposal — not executed. The 11 December 2026 authentication implementation is documented in [Authentication setup and validation](../docs/AUTHENTICATION.md). Azure configuration, deployment authorization, and live identity checks remain pending; the targets below have not been revalidated in this task.

## Target
- Subscription: MSDN Platforms Subscription (`5ac94398-b7d9-49d6-a8a4-16b866169261`)
- Tenant: `52b6b910-1fc7-44e7-b03d-ffb4ea2dd90b`
- Cloud: AzureCloud
- Region: UK South (`uksouth`)
- Resource group: `rg-updatedmsdnmcp` (not present; create in UK South)
- Function App: `msdnsqlmcp` (not present)

## Application
- Existing .NET 8 isolated-worker Azure Functions v4 project in `SqlMCP`.
- Deploy the current `PassthroughUpdate` project contents; no source changes are included in this infrastructure plan.

## Architecture
- Linux Flex Consumption (FC1) Function App.
- Create the required deployment/runtime storage account in the target resource group.
- Reuse Application Insights `mcpinsights` in `rg-mcpserver`, UK South:
  `/subscriptions/5ac94398-b7d9-49d6-a8a4-16b866169261/resourceGroups/rg-mcpserver/providers/Microsoft.Insights/components/mcpinsights`
- Use Bicep/Azure Developer CLI infrastructure as the deployment path, subject to template and validation checks.
- No extra Entra app registration is created by this deployment.

## Configuration
- Copy only the `CONNECTION_STRING` app setting from `SqlMCPServer` in `rg-entmcpservers` in the Visual Studio Enterprise subscription. Its value will not be printed or committed.
- The earlier implementation rejected SQL `User ID` and `Password` in `Passthrough`. This gap is resolved locally: at the user's direction, the code now removes login settings from a Passthrough-only connection-string copy. The configured value and Delegated behavior remain unchanged. Live SQL identity validation remains pending.
- Set `APPLICATIONINSIGHTS_CONNECTION_STRING` to the reused `mcpinsights` resource's connection string.
- Earlier deployment assumption: leave MCP endpoint Entra authentication disabled initially. This is not sufficient for the documented Passthrough deployment: configure native MCP authentication and a user OAuth client before enabling that SQL mode. `SQL_AUTH_MODE` explicitly selects the SQL identity path; it does not automatically change modes when endpoint authentication is enabled. Reconfirm this deployment choice before provisioning.
- No budget resource will be created.

## Validation
- Confirmed target subscription, tenant, and cloud via Azure CLI.
- Confirmed the resource group and Function App do not exist; confirmed `mcpinsights` exists in UK South.
- Subscription policy assignment `SecurityCenterBuiltIn` is present.
- UK South `Microsoft.Web` quota query completed after registering `Microsoft.Quota`; deployment validation must still confirm FC1 resource provisioning.
- Local Release solution build and 44 focused authentication tests passed on 11 December 2026. Package creation, infrastructure validation, deployment, and post-deployment Function App/telemetry/SQL identity checks remain pending. The tests use an in-memory token endpoint and do not establish live Azure behavior.

## Deployment
- After approval: prepare infrastructure, run `azure-validate`, then `azure-deploy`.
- Keep the SQL connection string out of source control, deployment outputs, and chat.
- Verify the deployed Function App's Azure resource ID and portal link, running state, and Application Insights association.
