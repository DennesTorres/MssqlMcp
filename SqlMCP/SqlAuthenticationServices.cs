using Microsoft.Extensions.DependencyInjection;
using MssqlTools;

namespace SqlMCP;

internal static class SqlAuthenticationServices
{
    public static IServiceCollection AddSqlAuthentication(this IServiceCollection services, SqlAuthOptions options)
    {
        services.AddSingleton(options);
        services.AddScoped<CallerContext>();
        services.AddScoped<MssqlTools.Tools>();
        services.AddScoped<ISqlConnectionFactory>(provider => new SqlConnectionFactory(
            options,
            options.Mode == SqlAuthMode.Passthrough ? provider.GetRequiredService<CallerContext>() : null,
            options.Mode == SqlAuthMode.Passthrough ? provider.GetRequiredService<IOboTokenProvider>() : null));

        if (options.Mode == SqlAuthMode.Passthrough)
        {
            // MSAL's application/token cache is shared, but caller assertions
            // remain invocation scoped and are supplied on every acquisition.
            services.AddSingleton<IOboTokenProvider, OboTokenProvider>();
        }

        return services;
    }
}
