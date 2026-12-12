using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Product.Azure.Stores;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Snapshots;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Engine.Runtime.Snapshots;
using Product.Mcp.Core.Backend;
using Product.Mcp.Core.Backend.InProcess;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;

namespace Product.Azure.Host;

/// <summary>
/// The demo keeper (wave 10, W10-01): on a demo install only (the Demo environment, <c>Product:WebApp:Demo</c> true and
/// the demo personas named), the timer of the due-state refresh also does, once a day, for the story's approval requests what
/// <c>demo refresh</c> does by hand: <c>get_demo_freshness</c> lists every request that expired or expires within 48
/// hours, and <c>renew_approval_request</c> ("Ask again") asks each one again, as the first persona that holds the
/// platform admin role (Mike Donovan in the demo personas). It goes through the same backend tools and the same engine
/// rules as the kit; the director never runs. Every write is stamped with the persona and the Client App label
/// "Web app, demo keeper", and the host log names each request it asked again. Off everywhere else.
/// <para>
/// It runs once a day (demo idle cost, 2026-12-11; it ran every hour before): in the daily check's hour, right after the
/// check, or in hour <see cref="DefaultHourUtc"/> when the install names none. The other hours of the timer open no store,
/// so a serverless database can pause. A day between runs is well inside the keeper's 48 hours, so no story request
/// expires between two runs.
/// </para>
/// </summary>
public sealed class DemoKeeper
{
    /// <summary>How far ahead the keeper looks: "Ask again" takes a request in its last 48 hours only.</summary>
    public const int WithinHours = 48;

    private readonly InProcessBackend _backend;
    private readonly CallerFacts _facts;
    private readonly ContractSet _contracts;
    private readonly EngineRuntime _runtime;
    private readonly IConfigurationStore _configuration;
    private readonly ProductWebAppOptions _webApp;
    private readonly IHostEnvironment _environment;
    private readonly ILogger _logger;

    /// <summary>Creates the keeper.</summary>
    public DemoKeeper(InProcessBackend backend, CallerFacts facts, ContractSet contracts, EngineRuntime runtime, IConfigurationStore configuration, IOptions<ProductWebAppOptions> webApp, IHostEnvironment environment, ILogger<DemoKeeper> logger)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _contracts = contracts ?? throw new ArgumentNullException(nameof(contracts));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _webApp = webApp?.Value ?? throw new ArgumentNullException(nameof(webApp));
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// The UTC hour the keeper runs in when the daily check names none (<c>Product:DueStateRefresh:HourUtc</c> unset).
    /// With an hour set, the keeper runs in that hour, right after the daily check (demo idle cost, 2026-12-11).
    /// </summary>
    public const int DefaultHourUtc = 0;

    /// <summary>True on a demo install: the Demo environment, the demo flag and the demo personas.</summary>
    public bool IsOn => IsOnFor(_environment, _webApp);

    /// <summary>True on a demo install. Reads the settings only, never the store, so the timer can ask before it opens one.</summary>
    public static bool IsOnFor(IHostEnvironment environment, ProductWebAppOptions webApp)
    {
        return webApp != null && ProductDemo.IsDemo(environment) && webApp.Demo && webApp.AllDemoPersonas.Count > 0;
    }

    /// <summary>
    /// Asks again every story request that expired or expires within 48 hours, and logs what it did. Null when the keeper
    /// is off or could not start; it never throws, so the timer's own refresh is never stopped by it.
    /// </summary>
    public DemoKeeperRun? Run(string trigger)
    {
        if (!IsOn)
        {
            return null;
        }

        try
        {
            return RunOnce(trigger ?? string.Empty);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            _logger.LogError(exception, "The demo keeper ({Trigger}) failed; the next hour tries again.", trigger);
            return null;
        }
    }

    private DemoKeeperRun? RunOnce(string trigger)
    {
        DateTime now = CallerFacts.Utc(_runtime.Clock.UtcNow);

        // The configuration is read under the engine's store context, as the due-state refresh reads it: on Azure SQL the
        // row-level security predicates return no configuration row to a call with no context (seen on the demo install,
        // 2026-12-09), and the persona is only known once the configuration is read.
        CompiledSnapshot? snapshot;
        using (StoreCallContext.Enter(new StoreCallContext(EngineKeys.EnginePrincipalId, CallerEntry.Engine, ActorKindMeaning.Engine, "demo-keeper-configuration", clientApp: EngineKeys.EngineClientApp, clientAppVerified: true)))
        {
            snapshot = _runtime.Cache.Load(_configuration, SnapshotPurpose.Read, now).Snapshot;
        }
        if (snapshot == null)
        {
            _logger.LogWarning("The demo keeper ({Trigger}) did not run: no configuration version is in force.", trigger);
            return null;
        }

        ProductDemoPersona? admin = PlatformAdmin(snapshot.Snapshot);
        if (admin == null)
        {
            _logger.LogWarning("The demo keeper ({Trigger}) did not run: no demo persona holds the platform admin role, and only the proposer or a platform admin asks a request again.", trigger);
            return null;
        }

        string correlationId = "demo-keeper-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        string objectId = admin.ObjectId.Trim();
        string clientAppId = _webApp.ClientIds.Select(c => c?.Trim()).FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? "demo-keeper";
        string label = _webApp.ClientLabel + ProductDemo.KeeperLabelSuffix;
        var claims = new CallerClaims(objectId, string.Empty, clientAppId, isAppOnly: false, groupObjectIds: admin.Groups);

        // The store call context names the persona on the person entry, as a request through the web app would, so the
        // Azure SQL store's SESSION_CONTEXT carries it for every row the renewals write.
        StoreCallContext context;
        using (StoreCallContext.Enter(new StoreCallContext(objectId, CallerEntry.Person, null, correlationId)))
        {
            context = _facts.CallContext(claims, correlationId, label);
        }

        var run = new DemoKeeperRun(admin.Name);
        using (StoreCallContext.Enter(context))
        {
            var caller = new BackendCaller(CallerEntry.Person, objectId, PrincipalKind.User, clientAppId, admin.Groups) { ClientAppLabel = label };
            SessionResult opened = _backend.OpenSession(caller, correlationId);
            if (opened.Session == null)
            {
                _logger.LogWarning("The demo keeper ({Trigger}) did not run as {Persona}: {Error}", trigger, admin.Name, opened.Error?.Message);
                return null;
            }

            ToolResult fresh = Invoke(opened.Session, "get_demo_freshness", Js.Obj(("withinHours", JsonTreeNode.FromInt64(WithinHours))), correlationId);
            if (!fresh.Ok)
            {
                _logger.LogWarning("The demo keeper ({Trigger}) could not read which story requests need asking again: {Code}.", trigger, fresh.Error?.Code);
                return null;
            }

            foreach (JsonTreeNode item in Js.Items(fresh.Data, "items"))
            {
                string? id = Js.Text(item, "approvalRecordId");
                if (id == null)
                {
                    continue;
                }

                string decision = Js.Text(Js.Member(item, "decision"), "recordNumber") ?? Js.Text(Js.Member(item, "decision"), "decisionId") ?? "a decision";
                string state = Js.Text(item, "state") ?? "expires-soon";
                ToolResult renewed = Invoke(opened.Session, "renew_approval_request", Js.Obj(("approvalRecordId", JsonTreeNode.FromString(id)), ("clientRequestId", JsonTreeNode.FromString("demo-keeper:" + id))), correlationId);
                if (!renewed.Ok)
                {
                    run.NotRenewed.Add(id);
                    _logger.LogInformation("The demo keeper did not ask again approval request {ApprovalRecordId} of {Decision} ({State}): {Code}, {Reason}.", id, decision, state, renewed.Error?.Code, renewed.RefusalReasonCode ?? "no reason code");
                    continue;
                }

                JsonTreeNode? request = Js.Member(renewed.Data, "request");
                string? newId = Js.Text(request, "approvalRecordId");
                string? until = Js.Text(request, "expiresOn");
                if (Js.Flag(renewed.Data, "renewed") == true)
                {
                    run.Renewed.Add(new KeyValuePair<string, string?>(id, newId));
                    _logger.LogInformation("The demo keeper asked again approval request {ApprovalRecordId} of {Decision} ({State}) as {Persona}: request {NewApprovalRecordId}, until {ExpiresOn}.", id, decision, state, admin.Name, newId, until);
                }
                else
                {
                    run.AlreadyRenewed.Add(id);
                }
            }
        }

        _logger.LogInformation(
            "The demo keeper ({Trigger}, {CorrelationId}) as {Persona}: {Renewed} story request(s) asked again, {Already} asked again already, {NotRenewed} not asked again.",
            trigger,
            correlationId,
            admin.Name,
            run.Renewed.Count,
            run.AlreadyRenewed.Count,
            run.NotRenewed.Count);
        return run;
    }

    // The first demo persona, in the install's order, whose groups the configuration in force binds to the platform admin
    // role: the persona "Ask again" accepts for any request.
    private ProductDemoPersona? PlatformAdmin(ConfigurationSnapshot snapshot)
    {
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (snapshot.TryGetEntity("role-group-binding", out SnapshotEntity? bindings))
        {
            foreach (SnapshotRow binding in bindings.ActiveRows)
            {
                if (binding.TryGetColumn("roleKey", out JsonTreeNode? role) && role.Kind == JsonTreeKind.String && role.GetString() == EngineKeys.PlatformAdminRole
                    && binding.TryGetColumn("entraGroupObjectId", out JsonTreeNode? group) && group.Kind == JsonTreeKind.String)
                {
                    groups.Add(group.GetString().Trim());
                }
            }
        }

        return _webApp.AllDemoPersonas.FirstOrDefault(p => ProductDemo.IsFictionalId(p.ObjectId) && p.Groups.Any(g => groups.Contains(g.Trim())));
    }

    private ToolResult Invoke(BackendSession session, string tool, JsonTreeNode arguments, string correlationId)
    {
        if (!_contracts.TryGetTool(tool, out ToolContract contract))
        {
            throw new InvalidOperationException("The tool " + tool + " is not in this build's contracts.");
        }

        return _backend.Invoke(session, new ToolInvocation(contract, arguments, correlationId, Array.Empty<string>(), Array.Empty<string>()));
    }
}

/// <summary>What one run of the demo keeper did.</summary>
public sealed class DemoKeeperRun
{
    /// <summary>Creates the record.</summary>
    public DemoKeeperRun(string persona)
    {
        Persona = persona ?? string.Empty;
    }

    /// <summary>The demo persona the keeper asked as.</summary>
    public string Persona { get; }

    /// <summary>Each request asked again, and the request opened in its place.</summary>
    public List<KeyValuePair<string, string?>> Renewed { get; } = new();

    /// <summary>The requests that were asked again already.</summary>
    public List<string> AlreadyRenewed { get; } = new();

    /// <summary>The requests the engine did not ask again, with the reason in the host log.</summary>
    public List<string> NotRenewed { get; } = new();
}
