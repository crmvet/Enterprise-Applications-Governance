using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Mcp.Core.Backend.InProcess;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// The schedule of the engine's daily due-state refresh (document 23, S2; document 25, B25-18), section
/// <c>Product:DueStateRefresh</c>. Off when <see cref="HourUtc"/> is unset: then only a platform admin's
/// <c>run_due_state_refresh</c> on the web app, or the local server's <c>refresh-due-states</c> command, runs it.
/// </summary>
public sealed class ProductDueStateRefreshOptions
{
    /// <summary>The configuration section these options bind from.</summary>
    public const string SectionName = "Product:DueStateRefresh";

    /// <summary>
    /// The hour of the day (UTC, 0 to 23) the refresh runs in. The Functions app's timer fires at five past every hour
    /// and runs the refresh in this hour only. Unset: the timer runs nothing.
    /// </summary>
    public int? HourUtc { get; set; }

    /// <summary>The most items one run handles; the next run goes on with the rest.</summary>
    public int MaxItems { get; set; } = DueStateRefreshRequest.DefaultMaxItems;
}

/// <summary>Checks <see cref="ProductDueStateRefreshOptions"/> at startup.</summary>
public sealed class ProductDueStateRefreshOptionsValidator : IValidateOptions<ProductDueStateRefreshOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, ProductDueStateRefreshOptions options)
    {
        var failures = new List<string>();
        if (options.HourUtc.HasValue && (options.HourUtc.Value < 0 || options.HourUtc.Value > 23))
        {
            failures.Add("Product:DueStateRefresh:HourUtc is an hour of the day in UTC, 0 to 23, or unset to switch the daily refresh off.");
        }

        if (options.MaxItems < 1 || options.MaxItems > 10000)
        {
            failures.Add("Product:DueStateRefresh:MaxItems is 1 to 10000.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}

/// <summary>
/// Runs the engine's due-state refresh as the engine itself (<see cref="CallerIdentity.Engine"/>): the Functions app's
/// timer trigger calls <see cref="RunIfDue"/> every hour, and the local server's <c>refresh-due-states</c> command calls
/// <see cref="Run"/>. The store's call context names the engine, so the Azure SQL session context carries the actor kind
/// engine for every row the refresh writes. Every change the refresh makes is the engine's own nested write with an
/// Audit Entry; the host only starts it and logs the counts. Once a refresh has run (not a dry run), the day's State
/// Snapshot is taken too (wave 8, W8-01-3), when the host has the in-process backend that counts it.
/// </summary>
public sealed class DueStateRefreshRunner
{
    private readonly EngineRuntime _runtime;
    private readonly ProductDueStateRefreshOptions _options;
    private readonly ILogger _logger;
    private readonly InProcessBackend? _backend;
    private readonly DemoKeeper? _keeper;
    private readonly IWorkSignal? _signal;

    /// <summary>Creates the runner.</summary>
    public DueStateRefreshRunner(EngineRuntime runtime, IOptions<ProductDueStateRefreshOptions> options, ILogger<DueStateRefreshRunner> logger, InProcessBackend? backend = null, DemoKeeper? keeper = null, IWorkSignal? signal = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _backend = backend;
        _keeper = keeper;
        _signal = signal;
    }

    /// <summary>True when the schedule is on and <paramref name="utcNow"/> falls in its hour.</summary>
    public bool IsDue(DateTime utcNow)
    {
        return DueStateSchedule.RefreshDue(_options, utcNow);
    }

    /// <summary>
    /// The timer's call: runs the refresh when the schedule is on and this is its hour, else does nothing. On a demo
    /// install the demo keeper then runs once a day (wave 10, W10-01; demo idle cost, 2026-12-11), in the same hour, or in
    /// hour <see cref="DemoKeeper.DefaultHourUtc"/> when no hour is set: it asks again the story's requests that expired
    /// or expire within 48 hours. Returns the refresh's outcome, or null when it did not run. The Functions timer asks
    /// <see cref="DueStateSchedule"/> first, so in any other hour it never even makes this runner, which would open the
    /// store.
    /// </summary>
    public RuntimeOutcome? RunIfDue(DateTime utcNow)
    {
        RuntimeOutcome? outcome = IsDue(utcNow) ? Run(DueStateRefreshRequest.TimerTrigger) : null;
        if (_keeper != null && DueStateSchedule.KeeperDue(_options, _keeper.IsOn, utcNow))
        {
            _keeper.Run(DueStateRefreshRequest.TimerTrigger);
        }

        return outcome;
    }

    /// <summary>
    /// Runs the refresh now as the engine, whatever the schedule. After a run that is not a dry run, both work signals are
    /// raised: the refresh's own commits raise them for the rows they add, and this raise also bounds a lost one to a
    /// day, at an hour the database is awake anyway.
    /// </summary>
    public RuntimeOutcome Run(string trigger, bool dryRun = false)
    {
        RuntimeOutcome outcome = RunOnce(_runtime, trigger, dryRun, _options.MaxItems, _logger, _backend);
        if (!dryRun && _signal != null)
        {
            foreach (WorkSignalKind kind in WorkSignalKinds.All)
            {
                _signal.Raise(kind);
            }
        }

        return outcome;
    }

    /// <summary>
    /// Runs the refresh once as the engine, inside a store call context that names it, then takes the day's State
    /// Snapshot in the same context when a backend is given and the refresh ran for real.
    /// </summary>
    public static RuntimeOutcome RunOnce(EngineRuntime runtime, string trigger, bool dryRun, int maxItems, ILogger? logger, InProcessBackend? backend = null)
    {
        if (runtime == null)
        {
            throw new ArgumentNullException(nameof(runtime));
        }

        string correlationId = "due-state-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        RuntimeOutcome outcome;
        RuntimeOutcome? snapshot = null;
        using (StoreCallContext.Enter(new StoreCallContext(EngineKeys.EnginePrincipalId, CallerEntry.Engine, ActorKindMeaning.Engine, correlationId, clientApp: EngineKeys.EngineClientApp, clientAppVerified: true)))
        {
            outcome = runtime.RefreshDueStates(CallerIdentity.Engine(), new DueStateRefreshRequest(trigger, dryRun, maxItems) { CorrelationId = correlationId });
            if (backend != null && !dryRun && outcome.Succeeded)
            {
                snapshot = backend.TakeStateSnapshot(trigger, correlationId);
            }
        }

        if (logger != null && snapshot != null)
        {
            if (snapshot.Succeeded)
            {
                logger.LogInformation("The state snapshot ({Trigger}, {CorrelationId}): {Snapshot}.", trigger, correlationId, Js.Write(snapshot.Payload ?? Js.EmptyObject));
            }
            else
            {
                logger.LogWarning("The state snapshot ({Trigger}, {CorrelationId}) was not taken ({Outcome}, {Reason}).", trigger, correlationId, snapshot.Outcome, snapshot.Reasons.Count == 0 ? "no reason" : snapshot.Reasons[0].Code);
            }
        }

        if (logger != null)
        {
            if (outcome.Succeeded)
            {
                logger.LogInformation("The due-state refresh ({Trigger}, {CorrelationId}) ran: {Counts}.", trigger, correlationId, Js.Write(Js.Member(outcome.Payload, "counts") ?? Js.EmptyObject));
            }
            else
            {
                logger.LogWarning("The due-state refresh ({Trigger}, {CorrelationId}) did not run ({Outcome}, {Reason}).", trigger, correlationId, outcome.Outcome, outcome.Reasons.Count == 0 ? "no reason" : outcome.Reasons[0].Code);
            }
        }

        return outcome;
    }
}

/// <summary>
/// When the hourly timer has work, from the settings alone (demo idle cost, 2026-12-11): the daily check in its hour, and
/// on a demo install the demo keeper once a day. The Functions timer asks this before it makes the runner, because making
/// the runner makes the engine runtime, which opens the store; in every other hour the timer opens nothing, so a
/// serverless database can pause.
/// </summary>
public sealed class DueStateSchedule
{
    private readonly ProductDueStateRefreshOptions _options;
    private readonly bool _keeperOn;

    /// <summary>Creates the schedule from the settings.</summary>
    public DueStateSchedule(IOptions<ProductDueStateRefreshOptions> options, IOptions<ProductWebAppOptions> webApp, IHostEnvironment environment)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _keeperOn = DemoKeeper.IsOnFor(environment ?? throw new ArgumentNullException(nameof(environment)), webApp?.Value ?? throw new ArgumentNullException(nameof(webApp)));
    }

    /// <summary>True when the timer has anything to run at <paramref name="utcNow"/>.</summary>
    public bool AnyDue(DateTime utcNow)
    {
        return RefreshDue(_options, utcNow) || KeeperDue(_options, _keeperOn, utcNow);
    }

    /// <summary>True when the daily check's hour is set and <paramref name="utcNow"/> falls in it.</summary>
    public static bool RefreshDue(ProductDueStateRefreshOptions options, DateTime utcNow)
    {
        return options != null && options.HourUtc.HasValue && utcNow.ToUniversalTime().Hour == options.HourUtc.Value;
    }

    /// <summary>
    /// True when the demo keeper is on and <paramref name="utcNow"/> falls in its hour: the daily check's, or
    /// <see cref="DemoKeeper.DefaultHourUtc"/> when none is set.
    /// </summary>
    public static bool KeeperDue(ProductDueStateRefreshOptions options, bool keeperOn, DateTime utcNow)
    {
        return keeperOn && options != null && utcNow.ToUniversalTime().Hour == (options.HourUtc ?? DemoKeeper.DefaultHourUtc);
    }
}

/// <summary>Registers the due-state refresh's options and runner.</summary>
public static class DueStateRefreshRegistration
{
    /// <summary><c>AddProduct</c> calls it; calling it again adds nothing new.</summary>
    public static IServiceCollection AddProductDueStateRefresh(this IServiceCollection services, IConfiguration configuration)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (configuration == null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        services.AddOptions<ProductDueStateRefreshOptions>().Bind(configuration.GetSection(ProductDueStateRefreshOptions.SectionName)).ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ProductDueStateRefreshOptions>, ProductDueStateRefreshOptionsValidator>());
        services.TryAddSingleton<DemoKeeper>();
        services.TryAddSingleton<DueStateSchedule>();
        services.TryAddSingleton<DueStateRefreshRunner>();
        return services;
    }
}
