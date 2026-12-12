// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license.

using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MssqlTools;
using SqlMCP;
using static North.ToolsInformation;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

var sqlAuthOptions = SqlAuthOptions.FromEnvironment();

builder.Services
    .AddApplicationInsightsTelemetryWorkerService()
    .ConfigureFunctionsApplicationInsights()
    .AddSqlAuthentication(sqlAuthOptions);

builder
    .ConfigureMcpTool(CreateTableToolName)
    .WithProperty(CreateTableSQLPropertyName, McpToolPropertyType.String, CreateTableSQLPropertyDescription, required: true);
builder
    .ConfigureMcpTool(DescribeTableToolName)
    .WithProperty(DescribeTableNamePropertyName, McpToolPropertyType.String, DescribeTableNamePropertyDescription, required: true);

builder
    .ConfigureMcpTool(DropTableToolName)
    .WithProperty(DropTablePropertyName, McpToolPropertyType.String, DropTablePropertyDescription, required: true);

builder
    .ConfigureMcpTool(InsertDataToolName)
    .WithProperty(InsertSQLPropertyName, McpToolPropertyType.String, InsertSQLPropertyDescription, required: true);

builder
    .ConfigureMcpTool(ReadDataToolName)
    .WithProperty(ReadSQLPropertyName, McpToolPropertyType.String, ReadSQLPropertyDescription, required: true);

builder
    .ConfigureMcpTool(UpdateDataToolName)
    .WithProperty(UpdateSQLPropertyName, McpToolPropertyType.String, UpdateSQLPropertyDescription, required: true);


builder
    .ConfigureMcpTool(ListTablesToolName);


builder.Build().Run();
