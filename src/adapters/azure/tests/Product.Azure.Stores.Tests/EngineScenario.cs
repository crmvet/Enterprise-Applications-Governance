using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Product.Azure.Stores;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Snapshots;
using Product.Engine.Testing.InMemory;
using Xunit;

namespace Product.Azure.Stores.Tests;

// How one run of the engine scenario differs from the parity run. The defaults are the parity run.
internal sealed class ScenarioOptions
{
    // The version seeded before the calls; the configuration change activates the next one.
    public int VersionNumber { get; init; } = 1;

    // 0 for the one run on a store. A later round gives the seeded estate, the deployment keys and the API request key
    // values of its own (World.RoundValue), so the scenario runs again and again on one database.
    public int Round { get; init; }

    // The store that seeds the version, the directory and the estate, when it is not the store the engine calls: the
    // measure cases seed as the database owner and call as an app identity.
    public IStoreUnderTest? SeedStore { get; init; }

    // False when the directory is in the store already (seeded once for many rounds).
    public bool SeedDirectory { get; init; } = true;

    // The round's application when its estate is in the store already (World.SeedEstate before the first round), so the
    // round seeds no estate and its calls run on that one. Null: the round seeds its own estate first.
    public string? Application { get; init; }

    // Runs once after the seeding and before the first engine call.
    public Action? AfterSeeding { get; init; }

    // Given each step's name and the time of its engine call alone.
    public Action<string, TimeSpan>? StepTimer { get; init; }

    // True: each engine call runs with the store call context of its own caller, as the host enters it per request
    // (CallerFacts.CallContext: the actor kind, roles and on-behalf-of from the version in force), so row-level security
    // judges the call as it judges the product's. False: every call runs with the test caller of the whole run.
    public bool CallerContexts { get; init; }

    // False leaves Dump empty, for runs that compare outcomes only.
    public bool Dump { get; init; } = true;
}

// The engine calls the parity tests and the measure cases run: seeded and bootstrapped versions, guarded creates and
// updates with effects, an engine-accepted decision, approvals on a card through the approval runner, a configuration
// change activated in the runner's transaction, deployment records with an idempotent replay and a conflicting retry,
// idempotent API writes, and deletes.
internal sealed class EngineScenario
{
    private const string GrantPatchTemplate = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":BASE},\"operations\":["
        + "{\"op\":\"upsert\",\"entity\":\"workload-grant\",\"key\":\"release-pipeline\",\"values\":{\"label\":\"release-pipeline\",\"principalObjectId\":\"" + World.NewPipeline + "\","
        + "\"workloadRoleKey\":\"deployment-recorder\",\"reason\":\"The release pipeline records production deployments.\",\"usesFederatedCredential\":true,"
        + "\"bindingDetail\":\"App role assignment release-pipeline\",\"expiresOn\":\"2027-09-30\"}}]}";

    private readonly List<string> _steps = new();
    private readonly List<string> _outcomes = new();
    private readonly ScenarioOptions _options;
    private int _contexts;

    private EngineScenario(IStoreUnderTest store, ScenarioOptions options)
    {
        Store = store;
        _options = options;
        Clock = new ManualClock(World.AsOf);
        Runtime = new EngineRuntime(store.Records, store.Configuration, World.Catalog, clock: Clock);
    }

    public IReadOnlyList<string> Steps => _steps;

    // Outcome words and reason codes only, for stores whose IDs differ.
    public IReadOnlyList<string> Outcomes => _outcomes;

    public string Dump { get; private set; } = string.Empty;

    private IStoreUnderTest Store { get; }

    private ManualClock Clock { get; }

    private EngineRuntime Runtime { get; }

    public static EngineScenario Run(IStoreUnderTest store, int versionNumber)
    {
        return Run(store, new ScenarioOptions { VersionNumber = versionNumber });
    }

    public static EngineScenario Run(IStoreUnderTest store, ScenarioOptions options)
    {
        using IDisposable caller = TestCaller.Enter();
        var s = new EngineScenario(store, options);
        int versionNumber = options.VersionNumber;
        int round = options.Round;
        IStoreUnderTest seed = options.SeedStore ?? store;
        seed.SeedVersion(World.Version(versionNumber));
        if (options.SeedDirectory)
        {
            World.SeedDirectory(seed);
        }

        string app = options.Application ?? World.SeedEstate(seed, round);
        options.AfterSeeding?.Invoke();

        // A lowest-tier intake, accepted by the engine with no card.
        string intake = s.Step("intake", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("intake-request",
            "{\"requester\":\"" + World.Person1 + "\",\"title\":\"Fixture travel requests\",\"need\":\"Replace the shared spreadsheet\",\"proposedKind\":\"power-platform-app\","
            + "\"businessApplication\":\"" + app + "\",\"status\":\"intake-submitted\"}"))).RowId!;
        s.Step("assessment", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("tier-assessment",
            "{\"intakeRequest\":\"" + intake + "\",\"answersJson\":" + Answers(false) + ",\"assessedBy\":\"" + World.Person1 + "\"}")));
        string accepted = s.Step("decision", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("decision",
            "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake + "\",\"statement\":\"Accept the travel requests intake\",\"status\":\"decision-proposed\"}"))).RowId!;
        s.Step("engine-accept", World.AiClientOf1, r => r.RequestApprovals(World.AiClientOf1, accepted));
        s.Clock.Advance(TimeSpan.FromMinutes(10));

        // A tier 2 intake on a card the approval runner answers for the platform admin.
        string intake2 = s.Step("intake-2", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("intake-request",
            "{\"requester\":\"" + World.Person1 + "\",\"title\":\"Fixture field audits\",\"need\":\"Replace paper forms\",\"proposedKind\":\"power-platform-app\","
            + "\"businessApplication\":\"" + app + "\",\"status\":\"intake-submitted\"}"))).RowId!;
        s.Step("assessment-2", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("tier-assessment",
            "{\"intakeRequest\":\"" + intake2 + "\",\"answersJson\":" + Answers(true) + ",\"assessedBy\":\"" + World.Person1 + "\"}")));
        string carded = s.Step("decision-2", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("decision",
            "{\"decisionType\":\"intake\",\"subjectKind\":\"intake-request\",\"subjectIntakeRequest\":\"" + intake2 + "\",\"statement\":\"Accept the field audits intake\",\"status\":\"decision-proposed\"}"))).RowId!;
        RuntimeOutcome requested = s.Step("request", World.AiClientOf1, r => r.RequestApprovals(World.AiClientOf1, carded));
        foreach (string record in Strings(requested.Payload, "approvalRecordIds"))
        {
            s.Step("answer", World.ApprovalRunner, r => Answer(r, record, World.Person2, "Reviewed the field audits intake."));
            s.Step("answer-again", World.ApprovalRunner, r => Answer(r, record, World.Person2, "Reviewed the field audits intake."));
        }

        s.Step("status", World.PersonTwo, r => r.GetApprovalStatus(World.PersonTwo, carded));
        s.Clock.Advance(TimeSpan.FromMinutes(10));

        // A configuration change: the admin's AI client proposes, the admin submits, the runner records the admin's
        // approval, and the engine activates the next version in the same transaction.
        string patch = GrantPatchTemplate.Replace("BASE", versionNumber.ToString(CultureInfo.InvariantCulture));
        string release1 = World.RoundValue("release-0001", round);
        string release2 = World.RoundValue("release-0002", round);
        string target = World.RoundValue("fixture-env-prod", round);
        RuntimeOutcome before = s.Step("deploy-before", World.ReleasePipeline, r => r.RecordDeployment(World.ReleasePipeline, Report(app, release1, "2.0.0", target)));
        Assert.Equal("refused", before.Outcome);
        string draft = s.Step("propose", World.AiClientOf1, r => r.ProposeConfigurationChange(World.AiClientOf1, new ConfigurationProposal(CanonicalJson.Parse(patch), versionNumber, "The release pipeline needs to record deployments."))).RowId!;
        RuntimeOutcome submitted = s.Step("submit", World.AiClientOf1, r => r.SubmitConfigurationDraft(World.AiClientOf1, draft));
        foreach (string record in Strings(submitted.Payload, "approvalRecordIds"))
        {
            s.Step("approve-change", World.ApprovalRunner, r => Answer(r, record, World.Person1, "Reviewed the diff: one grant for the release pipeline."));
        }

        RuntimeOutcome info = s.Step("info", World.PersonOne, r => r.GetEngineInfo(World.PersonOne));
        Assert.Equal(versionNumber + 1, info.ConfigurationVersion);
        s.Clock.Advance(TimeSpan.FromMinutes(10));

        // Deployment records from the new pipeline: created, replayed, and refused when the same key carries other facts.
        s.Step("deploy", World.ReleasePipeline, r => r.RecordDeployment(World.ReleasePipeline, Report(app, release1, "2.0.0", target)));
        s.Step("deploy-replay", World.ReleasePipeline, r => r.RecordDeployment(World.ReleasePipeline, Report(app, release1, "2.0.0", target)));
        s.Step("deploy-changed", World.ReleasePipeline, r => r.RecordDeployment(World.ReleasePipeline, Report(app, release1, "2.0.1", target)));
        s.Step("deploy-2", World.ReleasePipeline, r => r.RecordDeployment(World.ReleasePipeline, Report(app, release2, "2.1.0", target)));

        // An idempotent API write, replayed and reused with another body; then deletes by another person and by the
        // creator.
        string requestKey = World.RoundValue("client-request-0001", round);
        string intakeJson = "{\"requester\":\"" + World.Person1 + "\",\"title\":\"Fixture draft\",\"need\":\"Fixture need\"}";
        string drafted = s.Step("draft", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("intake-request", intakeJson, requestKey))).RowId!;
        s.Step("draft-replay", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("intake-request", intakeJson, requestKey)));
        s.Step("draft-reused", World.AiClientOf1, r => r.Write(World.AiClientOf1, WriteCommand.Create("intake-request", intakeJson.Replace("Fixture draft", "Other"), requestKey)));
        s.Step("update", World.PersonOne, r => r.Write(World.PersonOne, WriteCommand.Update("intake-request", drafted, "{\"title\":\"Fixture draft, renamed\"}")));
        s.Step("delete-other", World.PersonTwo, r => r.Write(World.PersonTwo, WriteCommand.Delete("intake-request", drafted)));
        s.Step("delete-own", World.PersonOne, r => r.Write(World.PersonOne, WriteCommand.Delete("intake-request", drafted)));
        s.Step("update-missing", World.PersonOne, r => r.Write(World.PersonOne, WriteCommand.Update("intake-request", drafted, "{\"title\":\"Gone\"}")));
        s.Step("status-final", World.PersonTwo, r => r.GetApprovalStatus(World.PersonTwo, carded));

        s.Dump = options.Dump ? store.Dump() : string.Empty;
        return s;
    }

    public static EngineScenario Bootstrap(IStoreUnderTest store)
    {
        using IDisposable caller = TestCaller.Enter();
        var s = new EngineScenario(store, new ScenarioOptions());
        foreach (KeyValuePair<string, PrincipalKind> principal in World.DirectoryKinds())
        {
            store.Seed("principal-reference", "{\"principalKind\":\"" + EngineContract.PrincipalKinds.ToWire(principal.Value) + "\",\"entraObjectId\":\"" + principal.Key + "\"}");
        }

        s.Step("before", World.PersonOne, r => r.GetEngineInfo(World.PersonOne));
        s.Step("bootstrap", World.PersonOne, r => r.Bootstrap(World.PersonOne, "balanced", null, hasInstallRights: true));
        s.Step("again", World.PersonOne, r => r.Bootstrap(World.PersonOne, "balanced", null, hasInstallRights: true));
        s.Step("info", World.PersonOne, r => r.GetEngineInfo(World.PersonOne));
        s.Step("intake", World.PersonOne, r => r.Write(World.PersonOne, WriteCommand.Create("intake-request",
            "{\"requester\":\"" + World.Person1 + "\",\"title\":\"Fixture after bootstrap\",\"need\":\"Fixture need\"}")));
        s.Dump = store.Dump();
        return s;
    }

    // One engine call: in its caller's store context when the options ask for it, timed alone, then recorded.
    private RuntimeOutcome Step(string name, CallerIdentity caller, Func<EngineRuntime, RuntimeOutcome> call)
    {
        IDisposable? context = _options.CallerContexts ? StoreCallContext.Enter(ContextFor(caller)) : null;
        RuntimeOutcome outcome;
        try
        {
            long start = Stopwatch.GetTimestamp();
            outcome = call(Runtime);
            _options.StepTimer?.Invoke(name, Stopwatch.GetElapsedTime(start));
        }
        finally
        {
            context?.Dispose();
        }

        string reasons = string.Join(",", outcome.Reasons.Select(r => r.Code).OrderBy(c => c, StringComparer.Ordinal));
        _outcomes.Add(name + ": " + outcome.Outcome + " [" + reasons + "]");
        _steps.Add(name + ": " + outcome.Outcome
            + " row=" + (outcome.RowId ?? "-")
            + " created=" + outcome.Created
            + " replay=" + outcome.IsReplay
            + " noop=" + outcome.IsNoOp
            + " version=" + (outcome.ConfigurationVersion?.ToString(CultureInfo.InvariantCulture) ?? "-")
            + " hash=" + (outcome.SnapshotHash ?? "-")
            + " reasons=[" + reasons + "]"
            + " writes=[" + string.Join(",", outcome.Writes.Select(w => w.Entity + ":" + w.Operation + ":" + w.RowId + ":" + w.Effect)) + "]"
            + " payload=" + (outcome.Payload == null ? "-" : CanonicalJson.Write(outcome.Payload, CanonicalProfile.Request)));
        return outcome;
    }

    // The store call context the host enters for this caller's request: the actor kind, roles and on-behalf-of that the
    // version in force resolves, read before the call as the host reads them.
    private StoreCallContext ContextFor(CallerIdentity caller)
    {
        DateTime now = Clock.UtcNow;
        ActorKindMeaning? actorKind = null;
        IReadOnlyList<string> roles = Array.Empty<string>();
        string? onBehalfOf = null;
        CompiledSnapshot? snapshot = Runtime.Cache.Load(Store.Configuration, SnapshotPurpose.Read, now).Snapshot;
        if (snapshot != null)
        {
            CallerResolution resolution = CallerResolver.Resolve(snapshot.Snapshot, caller, now);
            if (resolution.Actor != null)
            {
                actorKind = resolution.Actor.ActorKind;
                roles = resolution.Actor.RoleKeys;
                onBehalfOf = resolution.Actor.OnBehalfOfPrincipalId;
            }
        }

        _contexts++;
        string correlation = "scenario-" + _options.Round.ToString(CultureInfo.InvariantCulture) + "-" + _contexts.ToString(CultureInfo.InvariantCulture);
        return new StoreCallContext(caller.PrincipalId, caller.Entry, actorKind, correlation, roles, onBehalfOf, caller.ClientApp, caller.ClientAppVerified);
    }

    private static RuntimeOutcome Answer(EngineRuntime runtime, string record, string approver, string reason)
    {
        return runtime.Write(World.ApprovalRunner, WriteCommand.Update("approval-record", record,
            "{\"outcome\":\"approval-approved\",\"approver\":\"" + approver + "\",\"approverActorKind\":\"person\",\"approverPrincipalKind\":\"user\","
            + "\"respondedOn\":\"2026-11-22T09:00:00Z\",\"approverHoldsRequiredRole\":true,\"channel\":\"teams\",\"typedReason\":\"" + reason + "\"}"));
    }

    private static DeploymentReport Report(string application, string key, string version, string target)
    {
        return new DeploymentReport(key, application, "fixture-solution", version, new DateTime(2026, 11, 22, 8, 45, 0, DateTimeKind.Utc))
        {
            TargetExternalId = target,
            ArtifactKindKey = "solution",
        };
    }

    private static string Answers(bool tierTwo)
    {
        return "[{\"questionKey\":\"data-change\",\"answerKey\":\"" + (tierTwo ? "as-user" : "reads-only") + "\"},{\"questionKey\":\"sensitivity\",\"answerKey\":\"none\"},"
            + "{\"questionKey\":\"reach\",\"answerKey\":\"small-team\"},{\"questionKey\":\"failure-impact\",\"answerKey\":\"little\"}]";
    }

    private static IReadOnlyList<string> Strings(JsonTreeNode? payload, string member)
    {
        return payload != null && payload.TryGetMember(member, out JsonTreeNode? items) && items.Kind == JsonTreeKind.Array
            ? items.Items.Where(i => i.Kind == JsonTreeKind.String).Select(i => i.GetString()).ToList()
            : Array.Empty<string>();
    }
}
