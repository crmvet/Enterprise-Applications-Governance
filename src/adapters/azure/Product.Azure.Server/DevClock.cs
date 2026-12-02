using System;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Product.Azure.Server.DevIdentity;
using Product.Engine.Runtime.Ports;

namespace Product.Azure.Server;

/// <summary>
/// The development clock: the clock a local server reads, set back a whole number of days. It lets the demo kit make a
/// local store whose rows read as written days ago, so a run can prove how those rows read on an older store without
/// waiting days. <c>Product:DevClock:DaysBack</c> names the days, 0 to 30; 0 (the committed value) is the real clock.
/// Only the local server's registration reads the setting; the engine reads its clock as it always does and never sees
/// the setting. <see cref="DevClockGuard"/> refuses the setting above 0 outside a local Development run.
/// </summary>
public sealed class DevClock : IEngineClock
{
    /// <summary>The configuration key of the days.</summary>
    public const string DaysBackKey = "Product:DevClock:DaysBack";

    /// <summary>The most days the clock may go back.</summary>
    public const int MaxDaysBack = 30;

    private readonly IEngineClock _inner;

    /// <summary>A clock that reads <paramref name="inner"/> less <paramref name="daysBack"/> days.</summary>
    public DevClock(IEngineClock inner, int daysBack)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        if (daysBack < 1 || daysBack > MaxDaysBack)
        {
            throw new ArgumentOutOfRangeException(nameof(daysBack), daysBack, "The development clock goes back 1 to " + MaxDaysBack.ToString(CultureInfo.InvariantCulture) + " days.");
        }

        DaysBack = daysBack;
    }

    /// <summary>The days this clock goes back.</summary>
    public int DaysBack { get; }

    /// <inheritdoc />
    public DateTime UtcNow => _inner.UtcNow.AddDays(-DaysBack);

    /// <summary>
    /// The clock a server reads: <paramref name="inner"/> itself when the setting is 0 or not set, otherwise a development
    /// clock over it. The guard runs first, so no development clock exists where the guard refuses one.
    /// </summary>
    public static IEngineClock Over(IEngineClock inner, IHostEnvironment environment, IConfiguration configuration)
    {
        if (inner == null)
        {
            throw new ArgumentNullException(nameof(inner));
        }

        int days = DevClockGuard.Validate(environment, configuration);
        return days == 0 ? inner : new DevClock(inner, days);
    }

    /// <summary>
    /// Registers the server's clock in place of the one the product's services registered: the system clock, set back
    /// when the final configuration names days. The clock is made from the final configuration when it is first read,
    /// and a startup check runs the guard again when the pipeline starts, as the development identity's check does.
    /// </summary>
    public static IServiceCollection Register(IServiceCollection services)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        services.Replace(ServiceDescriptor.Singleton<IEngineClock>(sp => Over(SystemClock.Instance, sp.GetRequiredService<IHostEnvironment>(), sp.GetRequiredService<IConfiguration>())));
        services.AddSingleton<IStartupFilter, DevClockStartupCheck>();
        return services;
    }
}

/// <summary>The development clock's startup guard.</summary>
public static class DevClockGuard
{
    /// <summary>
    /// Returns the days the clock goes back, after the checks: the setting is a whole number from 0 to 30, and a number
    /// above 0 needs the Development environment, the development sign-in switched on, the SQLite store and a local
    /// server (loopback addresses only, no trusted forwarding headers: the development sign-in's own guard). Throws
    /// otherwise. Called before the host is built, when the pipeline starts, and when the clock is made.
    /// </summary>
    public static int Validate(IHostEnvironment environment, IConfiguration configuration)
    {
        if (environment == null)
        {
            throw new ArgumentNullException(nameof(environment));
        }

        if (configuration == null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        string? text = configuration[DevClock.DaysBackKey];
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        if (!int.TryParse(text!.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int days) || days > DevClock.MaxDaysBack)
        {
            throw new InvalidOperationException(DevClock.DaysBackKey + " must be a whole number from 0 to " + DevClock.MaxDaysBack.ToString(CultureInfo.InvariantCulture)
                + ". Set 0, or remove it, to read the real clock.");
        }

        if (days == 0)
        {
            return 0;
        }

        string named = DevClock.DaysBackKey + " is " + days.ToString(CultureInfo.InvariantCulture);
        if (!environment.IsDevelopment())
        {
            throw new InvalidOperationException(named + ", but the environment is " + environment.EnvironmentName
                + ". The development clock runs only in the Development environment, for a local store. Set it to 0.");
        }

        if (!configuration.GetValue<bool>("Product:DevIdentity:Enabled"))
        {
            throw new InvalidOperationException(named + ", but the development sign-in is off. The development clock runs only on a local server with "
                + "Product:DevIdentity:Enabled set to true. Set the clock to 0, or switch the development sign-in on for a local run.");
        }

        string provider = ServerStore.Provider(configuration, environment);
        if (!string.Equals(provider, ServerStore.Sqlite, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(named + ", but the store is " + provider + ". The development clock runs only on the local SQLite store. Set it to 0.");
        }

        // A local server: loopback addresses only and no trusted forwarding headers, as the development sign-in needs. The
        // clock checks it itself, so a host that registers the clock without the development sign-in is refused too.
        try
        {
            DevIdentityGuard.Validate(environment, configuration);
        }
        catch (InvalidOperationException e)
        {
            throw new InvalidOperationException(named + ", but the server is not a local run. " + e.Message, e);
        }

        return days;
    }
}

// Runs the guard again when the pipeline starts, with the final configuration, so a setting added after the host was
// built (by a test host, for example) cannot slip past it.
internal sealed class DevClockStartupCheck : IStartupFilter
{
    private readonly IHostEnvironment _environment;
    private readonly IConfiguration _configuration;

    public DevClockStartupCheck(IHostEnvironment environment, IConfiguration configuration)
    {
        _environment = environment;
        _configuration = configuration;
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        DevClockGuard.Validate(_environment, _configuration);
        return next;
    }
}
