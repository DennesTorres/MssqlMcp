// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT license.

using Microsoft.Data.SqlClient;

namespace MssqlTools;

public class SqlConnectionFactory : ISqlConnectionFactory
{
    private readonly SqlAuthOptions _options;
    private readonly CallerContext? _callerContext;
    private readonly IOboTokenProvider? _oboTokenProvider;

    public SqlConnectionFactory()
        : this(SqlAuthOptions.ForDelegated(GetConnectionString()))
    {
    }

    public SqlConnectionFactory(
        SqlAuthOptions options,
        CallerContext? callerContext = null,
        IOboTokenProvider? oboTokenProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        if (options.Mode == SqlAuthMode.Passthrough)
        {
            _callerContext = callerContext
                ?? throw new InvalidOperationException("Passthrough mode requires a caller context.");
            _oboTokenProvider = oboTokenProvider
                ?? throw new InvalidOperationException("Passthrough mode requires an OBO token provider.");
        }

        _options = options;
    }

    public async Task<SqlConnection> GetOpenConnectionAsync()
    {
        var connection = await CreateConnectionAsync();

        try
        {
            await connection.OpenAsync();
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    // Configuring a connection is separate from network I/O so the identity
    // boundary can be checked without contacting SQL or changing database data.
    internal async Task<SqlConnection> CreateConnectionAsync()
    {
        var connection = new SqlConnection(_options.GetConnectionString());

        try
        {
            if (_options.Mode == SqlAuthMode.Passthrough)
            {
                var userAssertion = _callerContext?.BearerToken;
                if (string.IsNullOrWhiteSpace(userAssertion))
                {
                    throw new UnauthorizedAccessException(
                        "Passthrough mode requires a bearer token from the caller.");
                }

                var oboTokenProvider = _oboTokenProvider
                    ?? throw new InvalidOperationException("Passthrough mode requires an OBO token provider.");
                var sqlToken = await oboTokenProvider.GetSqlTokenAsync(userAssertion);
                if (string.IsNullOrWhiteSpace(sqlToken))
                {
                    throw new UnauthorizedAccessException("The OBO exchange returned no SQL access token.");
                }

                connection.AccessToken = sqlToken;
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static string GetConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable("CONNECTION_STRING");

        return string.IsNullOrEmpty(connectionString)
            ? throw new InvalidOperationException("Connection string is not set in the environment variable 'CONNECTION_STRING'.\n\nHINT: Have a local SQL Server, with a database called 'test', from console, run `SET CONNECTION_STRING=Server=.;Database=test;Trusted_Connection=True;TrustServerCertificate=True` and the load the .sln file")
            : connectionString;
    }
}
