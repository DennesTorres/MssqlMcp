
# Mssql SQL MCP Server (.NET 8)

This repository contains a .NET 8 console MCP server and an Azure Functions-hosted MCP server for SQL Server and Azure SQL.

## Features

- Provide connection string via environment variable `CONNECTION_STRING`.
- The Azure Functions host supports delegated SQL authentication (the default) and optional caller-token passthrough using the OAuth 2.0 on-behalf-of flow.
- **MCP Tools Implemented**:
  - ListTables: List all tables in the database.
  - DescribeTable: Get schema/details for a table.
  - CreateTable: Create new tables.
  - DropTable: Drop existing tables.
  - InsertData: Insert data into tables.
  - ReadData: Read/query data from tables.
  - UpdateData: Update values in tables.
- **Logging**: Console logging using Microsoft.Extensions.Logging.
- **Unit Tests**: xUnit-based unit tests for all major components.

## Getting Started

### Prerequisites

- Access to a SQL Server or Azure SQL Database

### Setup

1. **Build ***

This server is an Azure function. It needs to be deployed to Azure as an Azure function.

You need to configure the variable CONNECTION_STRING with your SQL Server or Azure SQL connectionstring

You need to link the function to application insights in order to access logs for troubleshooting when needed.

**Run the MCP Server**

You can use MCP Inspector or APIFY to test the function as an MCP Server.

Check the exceptions or traces log analytics table for any exception message.

## SQL authentication modes (Azure Functions host)

`SQL_AUTH_MODE` selects the identity used **between the Function and SQL**:

| Value | SQL identity |
| --- | --- |
| `Delegated` (default) | Whatever identity `CONNECTION_STRING` configures, preserving the original behavior. |
| `Passthrough` | The authenticated end user, through a Microsoft Entra on-behalf-of (OBO) exchange for a SQL access token. |

Both modes use `CONNECTION_STRING`. Passthrough removes `Authentication`, `User ID`, `Password`, and `Integrated Security` from a connection-string copy before supplying the SQL token. The configured value is unchanged, so switching back to Delegated restores its original login behavior. Missing caller tokens and failed exchanges stop the request; there is no identity fallback.

Azure Functions' **native MCP authentication** protects the incoming client-to-Function connection. Configure it for user OAuth in Passthrough mode; `SQL_AUTH_MODE` does not enable or replace it. The client must send a user access token for this MCP API as `Authorization: Bearer ...` on tool requests.

With a tenant-specific Entra registration in App Service Authentication V2, the Function reads its tenant and API application ID from the platform configuration at startup. The following example uses a federated managed identity as the Function's OBO credential.

```text
SQL_AUTH_MODE=Passthrough
CONNECTION_STRING=Server=<server>;Database=<database>;Encrypt=True
OBO_CREDENTIAL_TYPE=ManagedIdentityFederation
OBO_MANAGED_IDENTITY_CLIENT_ID=<user-assigned-managed-identity-client-id>
```

See [Authentication setup and validation](docs/AUTHENTICATION.md) for native authentication settings, the OBO app credential, Foundry configuration, and checks that establish the identity reaching SQL. The console host continues to use `CONNECTION_STRING` directly.

# Troubleshooting

The function logs to log Analytics. When deploying the function, it needs to be linked to an application insights.

