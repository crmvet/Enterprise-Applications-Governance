using System;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Product.Azure.Host;

namespace Product.Azure.Functions;

// The token source of the work signals (demo idle cost, 2026-12-11): the app's system-assigned managed identity, which
// the template grants Storage Blob Data Owner on its own storage account. The template sets Product:WorkSignal:Mode to
// Blob and names that account's blob endpoint; the host library reads and writes the signal blobs over the REST API.
internal static class FunctionsWorkSignal
{
    public static void Configure(IServiceCollection services)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        services.AddSingleton<WorkSignalTokenSource>(_ =>
        {
            var credential = new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned);
            var request = new TokenRequestContext(new[] { WorkSignalRegistration.StorageScope });
            return cancellationToken =>
            {
                AccessToken token = credential.GetToken(request, cancellationToken);
                return new WorkSignalToken(token.Token, token.ExpiresOn);
            };
        });
    }
}
