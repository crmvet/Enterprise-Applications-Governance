using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Product.Azure.Stores;

namespace Product.Azure.Host;

/// <summary>Where the work signals live (<see cref="IWorkSignal"/>).</summary>
public enum WorkSignalMode
{
    /// <summary>No signal: every poll of the runner's claims routes runs on the store, as before. The default.</summary>
    None,

    /// <summary>
    /// In this process's memory: for tests, and for a single process that is the store's only writer. Not for the
    /// Functions app, whose instances share no memory.
    /// </summary>
    Memory,

    /// <summary>
    /// One small blob per outbox in the function app's own storage account, read and written with the app's managed
    /// identity (Storage Blob Data Owner, which the template already grants).
    /// </summary>
    Blob,
}

/// <summary>
/// Settings of the work signals (demo idle cost, 2026-12-11), section <c>Product:WorkSignal</c>. With a signal, a claims
/// poll of the approval runner that finds the signal idle answers the empty claim without opening the store, so a
/// serverless Azure SQL database can pause while nobody uses the install (<c>WorkSignal.cs</c> in the store library has
/// the rules).
/// </summary>
public sealed class WorkSignalOptions
{
    /// <summary>The configuration section these options bind from.</summary>
    public const string SectionName = "Product:WorkSignal";

    /// <summary>The blob container of the signals when none is named.</summary>
    public const string DefaultContainer = "work-signals";

    /// <summary>The shortest idle cap a host may set, in minutes.</summary>
    public const int MinIdleMinutes = 15;

    /// <summary>The longest idle cap a host may set, in minutes (7 days).</summary>
    public const int MaxIdleMinutesLimit = 10080;

    /// <summary>None (the default), Memory or Blob.</summary>
    public WorkSignalMode Mode { get; set; } = WorkSignalMode.None;

    /// <summary>
    /// The blob service endpoint of the storage account, such as <c>https://&lt;account&gt;.blob.core.windows.net/</c>.
    /// Required with Blob; https only.
    /// </summary>
    public string BlobServiceUri { get; set; } = string.Empty;

    /// <summary>The blob container of the signals. Default <c>work-signals</c>; the template creates it.</summary>
    public string Container { get; set; } = DefaultContainer;

    /// <summary>
    /// The longest time, in minutes, a cleared signal stays idle with no lease ending and no request expiring: then one
    /// poll runs on the store again, so a lost raise never holds work longer. 15 to 10080; default 1440 (one day). The
    /// daily check raises both signals after it runs too.
    /// </summary>
    public int MaxIdleMinutes { get; set; } = 1440;
}

/// <summary>Startup checks of <see cref="WorkSignalOptions"/>.</summary>
public sealed class WorkSignalOptionsValidator : IValidateOptions<WorkSignalOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, WorkSignalOptions options)
    {
        if (options == null)
        {
            return ValidateOptionsResult.Fail("Product:WorkSignal is missing.");
        }

        var failures = new List<string>();
        if (options.MaxIdleMinutes < WorkSignalOptions.MinIdleMinutes || options.MaxIdleMinutes > WorkSignalOptions.MaxIdleMinutesLimit)
        {
            failures.Add("Product:WorkSignal:MaxIdleMinutes must be from " + WorkSignalOptions.MinIdleMinutes + " to " + WorkSignalOptions.MaxIdleMinutesLimit + ".");
        }

        if (options.Mode == WorkSignalMode.Blob)
        {
            if (!Uri.TryCreate(options.BlobServiceUri, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.Query))
            {
                failures.Add("Product:WorkSignal:BlobServiceUri must be the https blob endpoint of the storage account when Product:WorkSignal:Mode is Blob.");
            }

            if (!BlobWorkSignal.IsContainerName(options.Container))
            {
                failures.Add("Product:WorkSignal:Container must be a blob container name: 3 to 63 lower-case letters, digits and single hyphens.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>A bearer token for the storage account and when it stops being valid.</summary>
public sealed class WorkSignalToken
{
    /// <summary>Creates the token.</summary>
    public WorkSignalToken(string value, DateTimeOffset expiresOn)
    {
        Value = string.IsNullOrEmpty(value) ? throw new ArgumentException("A token has a value.", nameof(value)) : value;
        ExpiresOn = expiresOn;
    }

    /// <summary>The access token. Never logged.</summary>
    public string Value { get; }

    /// <summary>When it expires.</summary>
    public DateTimeOffset ExpiresOn { get; }
}

/// <summary>
/// Gets a token for <c>https://storage.azure.com/.default</c>. The Functions app registers one over its managed identity;
/// the host library takes no Azure identity package.
/// </summary>
public delegate WorkSignalToken WorkSignalTokenSource(CancellationToken cancellationToken);

/// <summary>Registration of the work signals.</summary>
public static class WorkSignalRegistration
{
    /// <summary>The scope a token for the signals' storage account names.</summary>
    public const string StorageScope = "https://storage.azure.com/.default";

    /// <summary>
    /// Binds <c>Product:WorkSignal</c> (checked at startup) and registers the <see cref="IWorkSignal"/> it names: none by
    /// default, memory, or blob (which needs a <see cref="WorkSignalTokenSource"/>, registered by the Functions app).
    /// <c>AddProduct</c> calls it; calling it again adds nothing new. <c>AddProductStore</c> attaches the signal to the
    /// store, which raises it after the commits that give the runner work.
    /// </summary>
    public static IServiceCollection AddProductWorkSignal(this IServiceCollection services, IConfiguration configuration)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (configuration == null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        services.AddOptions<WorkSignalOptions>().Bind(configuration.GetSection(WorkSignalOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<WorkSignalOptions>, WorkSignalOptionsValidator>());
        services.TryAddSingleton<IWorkSignal>(Create);
        return services;
    }

    private static IWorkSignal Create(IServiceProvider services)
    {
        WorkSignalOptions options = services.GetRequiredService<IOptions<WorkSignalOptions>>().Value;
        switch (options.Mode)
        {
            case WorkSignalMode.Memory:
                return new MemoryWorkSignal();
            case WorkSignalMode.Blob:
                WorkSignalTokenSource tokens = services.GetService<WorkSignalTokenSource>()
                    ?? throw new InvalidOperationException("Product:WorkSignal:Mode is Blob, but this host registers no token source for the storage account. Only the Functions app keeps the signals in blob storage; a local run uses None or Memory.");
                return new BlobWorkSignal(options, tokens, services.GetRequiredService<ILogger<BlobWorkSignal>>());
            default:
                return NoWorkSignal.Instance;
        }
    }
}
