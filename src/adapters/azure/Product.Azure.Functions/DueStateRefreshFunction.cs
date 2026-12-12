using System;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Product.Azure.Host;

namespace Product.Azure.Functions;

/// <summary>
/// The engine's daily due-state refresh (document 23, S2; document 25, B25-18) as an Azure Functions
/// timer trigger. The timer fires at five past every hour; the host setting <c>Product:DueStateRefresh:HourUtc</c> picks
/// the hour it runs in, and with the setting unset it runs nothing. The refresh runs as the engine itself
/// (<see cref="DueStateRefreshRunner"/>), so every row it changes is the engine's own nested write with an Audit Entry,
/// and a second run on the same day changes and sends nothing new. On a demo install the same timer also runs the demo
/// keeper once a day (<see cref="DemoKeeper"/>, wave 10): it asks again the story's approval requests that expired or
/// expire within 48 hours.
/// <para>
/// Every other hour opens no store (demo idle cost, 2026-12-11): the function asks the settings-only
/// <see cref="DueStateSchedule"/> first and makes the runner only when something is due, because making the runner makes
/// the engine runtime, which opens the store and would wake a paused serverless database.
/// </para>
/// </summary>
public sealed class DueStateRefreshFunction
{
    /// <summary>Every hour at five past, so the run lands early in the hour the setting names.</summary>
    public const string Schedule = "0 5 * * * *";

    private readonly DueStateSchedule _schedule;
    private readonly IServiceProvider _services;

    /// <summary>Creates the function.</summary>
    public DueStateRefreshFunction(DueStateSchedule schedule, IServiceProvider services)
    {
        _schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>Runs the refresh when this is the hour the setting names, and the demo keeper when it is due.</summary>
    [Function("due-state-refresh")]
    public void Run([TimerTrigger(Schedule)] TimerInfo timer)
    {
        DateTime now = DateTime.UtcNow;
        if (!_schedule.AnyDue(now))
        {
            return;
        }

        _services.GetRequiredService<DueStateRefreshRunner>().RunIfDue(now);
    }
}
