using Azure.Core;
using Azure.Identity;
using Microsoft.Identity.Client;

namespace MssqlTools;

public interface IOboTokenProvider
{
    Task<string> GetSqlTokenAsync(string userAssertion, CancellationToken cancellationToken = default);
}

public sealed class OboTokenProvider : IOboTokenProvider
{
    private const string ManagedIdentityTokenExchangeScope = "api://AzureADTokenExchange/.default";

    private readonly IConfidentialClientApplication _clientApplication;
    private readonly string[] _sqlScopes;
    public OboTokenProvider(SqlAuthOptions options)
        : this(options, CreateClientApplication(options))
    {
    }

    internal OboTokenProvider(SqlAuthOptions options, IConfidentialClientApplication clientApplication)
    {
        options.Validate();
        ArgumentNullException.ThrowIfNull(clientApplication);
        _sqlScopes = [options.SqlScope];
        _clientApplication = clientApplication;
    }

    private static IConfidentialClientApplication CreateClientApplication(SqlAuthOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        var builder = ConfidentialClientApplicationBuilder
            .Create(options.ClientId)
            .WithAuthority($"https://login.microsoftonline.com/{options.TenantId}");

        if (options.CredentialType == OboCredentialType.ClientSecret)
        {
            builder = builder.WithClientSecret(options.ClientSecret);
        }
        else
        {
            var managedIdentityCredential = new ManagedIdentityCredential(
                ManagedIdentityId.FromUserAssignedClientId(options.ManagedIdentityClientId!));
            var tokenRequest = new TokenRequestContext([ManagedIdentityTokenExchangeScope]);

            builder = builder.WithClientAssertion(async assertionOptions =>
            {
                var assertion = await managedIdentityCredential.GetTokenAsync(
                    tokenRequest,
                    assertionOptions.CancellationToken);
                return assertion.Token;
            });
        }

        return builder.Build();
    }

    public async Task<string> GetSqlTokenAsync(
        string userAssertion,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userAssertion);

        var result = await _clientApplication
            .AcquireTokenOnBehalfOf(_sqlScopes, new UserAssertion(userAssertion))
            .ExecuteAsync(cancellationToken);

        return result.AccessToken;
    }
}
