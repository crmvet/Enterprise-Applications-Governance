using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Wave 8: the daily State Snapshot (O28) counted by StateFigures, get_measures reading its earlier windows from the
// snapshots, and tool 104, get_reporting. The harness day is 2026-11-22 (UTC), so six windows of 30 days end on
// 2026-11-22, 2026-10-23, 2026-09-23, 2026-08-24, 2026-07-25 and 2026-06-25, newest last.
public sealed class ReportingTests
{
    private static JsonTreeNode Measure(JsonTreeNode data, string key)
    {
        return Js.Items(data, "measures").Single(m => Js.Text(m, "key") == key);
    }

    private static JsonTreeNode Point(JsonTreeNode measure, int index)
    {
        return Js.Items(measure, "trend")[index];
    }

    // A snapshot row as the seed of a Demo store writes it (the store's seed path, never a request).
    private static void SeedSnapshot(McpHarness h, string day, long covered, long all, long current = 5, long documents = 10, long approvalsOverdue = 0, long reviewsOverdue = 0, string? portfolio = null, long ownerGaps = 0)
    {
        string byPortfolio = portfolio == null ? "[]" : "[{\"portfolio\":\"" + portfolio + "\",\"count\":" + all + ",\"ownerGaps\":" + ownerGaps + "}]";
        h.Store.Seed("state-snapshot", "{\"key\":\"state-snapshot:" + day + "\",\"snapshotDay\":\"" + day + "\",\"takenOn\":\"" + day + "T06:05:00Z\",\"trigger\":\"seed\",\"configurationVersion\":1,\"figuresVersion\":1,"
            + "\"registeredApplications\":" + all + ",\"ownerCoverage\":{\"covered\":" + covered + ",\"all\":" + all + "},\"documentsCurrent\":{\"current\":" + current + ",\"all\":" + documents + "},"
            + "\"shareRegistered\":null,\"reviewsOpen\":" + reviewsOverdue + ",\"reviewsOverdue\":" + reviewsOverdue + ",\"approvalsOpen\":" + approvalsOverdue + ",\"approvalsOverdue\":" + approvalsOverdue + ",\"aiDraftsWaiting\":0,"
            + "\"byTierStage\":[],\"byPortfolio\":" + byPortfolio + "}", key: "state-snapshot:" + day);
    }

    // ---- StateFigures and the daily snapshot ----

    // The snapshot the engine takes counts what the live measures count on the same estate (one place counts both), is
    // stamped as the engine, and a second take on the same UTC day writes nothing.
    [Fact]
    public void TheSnapshotCountsWhatTheLiveMeasuresCount()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.Deployment(h);

        RuntimeOutcome taken = h.Backend.TakeStateSnapshot("command");
        Assert.True(taken.Succeeded, taken.ToString());
        Assert.Equal(JsonTreeKind.True, Js.Member(taken.Payload, "taken")!.Kind);
        StoredRow row = Assert.Single(h.Store.Rows("state-snapshot"));
        Assert.Equal("2026-11-22", row.Text("snapshotDay"));
        Assert.Equal("command", row.Text("trigger"));
        Assert.Equal("engine", row.Text("performedByActorKind"));
        Assert.Equal(1, row.Number("figuresVersion"));

        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_measures", "{}"));
        JsonTreeNode owners = Point(Measure(data, "owner-coverage"), 5);
        JsonTreeNode documents = Point(Measure(data, "documents-current"), 5);
        Assert.Equal(Js.Number(owners, "numerator"), Js.Number(row.Column("ownerCoverage"), "covered"));
        Assert.Equal(Js.Number(owners, "denominator"), Js.Number(row.Column("ownerCoverage"), "all"));
        Assert.Equal(Js.Number(documents, "numerator"), Js.Number(row.Column("documentsCurrent"), "current"));
        Assert.Equal(Js.Number(documents, "denominator"), Js.Number(row.Column("documentsCurrent"), "all"));
        Assert.Equal(Js.Number(owners, "denominator"), row.Number("registeredApplications"));

        RuntimeOutcome again = h.Backend.TakeStateSnapshot("timer");
        Assert.True(again.Succeeded);
        Assert.Equal(JsonTreeKind.False, Js.Member(again.Payload, "taken")!.Kind);
        Assert.Single(h.Store.Rows("state-snapshot"));
    }

    // A platform admin's run of the daily check on the web app takes the day's snapshot too, as the engine.
    [Fact]
    public void ThePersonRunOfTheDailyCheckTakesTheSnapshot()
    {
        McpHarness h = McpHarness.Create();
        h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{}", server: h.PersonServer());
        StoredRow row = Assert.Single(h.Store.Rows("state-snapshot"));
        Assert.Equal("person", row.Text("trigger"));
        Assert.Equal("engine", row.Text("performedByActorKind"));

        // A dry run takes none, and a second run the same day adds none.
        h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{\"validateOnly\":true}", server: h.PersonServer());
        h.Ok(McpHarness.TokenAdminWeb, "run_due_state_refresh", "{}", server: h.PersonServer());
        Assert.Single(h.Store.Rows("state-snapshot"));
    }

    // ---- get_measures reads earlier windows from the snapshots (W8-01-6) ----

    [Fact]
    public void AnEarlierWindowReadsTheSnapshotOfItsLastDayElseTheLatestInsideItElseNone()
    {
        McpHarness h = McpHarness.Create();
        SeedSnapshot(h, "2026-10-23", covered: 3, all: 4, current: 6, documents: 8); // window 4's last day
        SeedSnapshot(h, "2026-10-01", covered: 0, all: 4); // inside window 4, older than its last day: not read
        SeedSnapshot(h, "2026-09-01", covered: 0, all: 2); // inside window 3
        SeedSnapshot(h, "2026-09-10", covered: 1, all: 2); // inside window 3, the latest: read

        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_measures", "{}"));
        JsonTreeNode owners = Measure(data, "owner-coverage");
        Assert.Equal("75", McpHarness.Text(Point(owners, 4), "value"));
        Assert.Equal("snapshot", McpHarness.Text(Point(owners, 4), "source"));
        Assert.Equal("50", McpHarness.Text(Point(owners, 3), "value"));
        Assert.Equal("snapshot", McpHarness.Text(Point(owners, 3), "source"));

        // Before the install (no snapshot): no value and no source, never a zero.
        Assert.Equal("null", McpHarness.Text(Point(owners, 2), "value"));
        Assert.Equal("null", McpHarness.Text(Point(owners, 2), "source"));

        // The newest window stays live, from the records, with its drill rows.
        Assert.Equal("records", McpHarness.Text(Point(owners, 5), "source"));
        Assert.Equal("75", McpHarness.Text(Point(Measure(data, "documents-current"), 4), "value"));
        Assert.Equal("records", McpHarness.Text(Point(Measure(data, "lead-time"), 2), "source"));

        // The baseline is the oldest window with a value.
        Assert.Equal("3", McpHarness.Text(owners, "baseline.index"));
    }

    // ---- 104. get_reporting ----

    [Fact]
    public void TheReportHoldsEveryFigureWithItsLinksAndAiApprovalsZero()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.Deployment(h);
        Scenarios.SubmittedRetirement(h);

        JsonTreeNode envelope = h.Ok(McpHarness.TokenReader, "get_reporting", "{}");
        JsonTreeNode data = McpHarness.Data(envelope);
        Assert.Equal("2026-11-22", McpHarness.Text(data, "asOf"));
        Assert.Equal("utc", McpHarness.Text(data, "dayBasis"));
        Assert.Equal(6, Js.Items(data, "windows").Count);
        Assert.Equal("null", McpHarness.Text(data, "portfolio"));

        // Composition: every cell links to the applications list by tier and stage, and the cells add up to the total.
        IReadOnlyList<JsonTreeNode> cells = Js.Items(Js.Member(data, "composition"), "cells");
        Assert.NotEmpty(cells);
        Assert.All(cells, c => Assert.StartsWith("/app/applications?tier=", Js.Text(c, "link"), StringComparison.Ordinal));
        Assert.Equal(Js.Number(Js.Member(data, "composition"), "total"), cells.Sum(c => Js.Number(c, "count") ?? 0));

        // Coverage: three series of six points, each point naming its source, with the links the plan gives.
        IReadOnlyList<JsonTreeNode> series = Js.Items(Js.Member(data, "coverage"), "series");
        Assert.Equal(new[] { "owner-coverage", "documents-current", "share-registered" }, series.Select(s => Js.Text(s, "key")));
        Assert.Equal(new[] { "/app/owners?view=gaps", "/app/documents?state=stale", "/app/gap-check?view=open" }, series.Select(s => Js.Text(s, "link")));
        Assert.All(series, s => Assert.Equal(6, Js.Items(s, "points").Count));
        Assert.Equal("records", McpHarness.Text(Js.Items(series[0], "points")[5], "source"));

        // Flags by type, with the deployments list's filter, and AI approvals counted as 0.
        Assert.Equal(new[] { "missing-approval", "outside-window", "other-path", "ai-only-code-approval" }, Js.Items(Js.Member(data, "flags"), "newest").Select(f => McpHarness.Text(f, "flag.key")));
        Assert.All(Js.Items(Js.Member(data, "flags"), "newest"), f => Assert.StartsWith("/app/deployments?view=flagged&flag=", Js.Text(f, "link"), StringComparison.Ordinal));
        Assert.Equal("0", McpHarness.Text(data, "aiWork.aiApprovalsTotal"));
        Assert.Equal("/app/reviews?state=overdue", McpHarness.Text(data, "reviews.link"));
        Assert.Equal("/app/approvals?view=answered", McpHarness.Text(data, "approvalFlow.answeredLink"));

        // The dependency network: each application links to its map.
        IReadOnlyList<JsonTreeNode> apps = Js.Items(Js.Member(data, "dependencies"), "applications");
        Assert.NotEmpty(apps);
        Assert.All(apps, a => Assert.Equal("/app/records/business-application/" + Js.Text(a, "id") + "/map", Js.Text(a, "link")));
        Assert.Contains("AI approvals: 0", Js.Text(envelope, "summary"), StringComparison.Ordinal);
    }

    // The count reads the stored actor kind, so a row that got in some other way would show: 0 on the estate, 1 once a
    // test store holds an AI-attributed answer. The write guard's refusal of such a row is proven elsewhere (G-06).
    [Fact]
    public void AiApprovalsCountTheStoredActorKind()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.SubmittedRetirement(h);
        Assert.Equal("0", McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}")), "aiWork.aiApprovalsTotal"));

        StoredRow decision = h.Store.Rows("decision").First();
        h.Store.Seed("approval-record", "{\"decision\":\"" + decision.Id + "\",\"outcome\":\"approval-approved\",\"outcomeMeaning\":\"approved\",\"approverActorKind\":\"ai-client-for-person\","
            + "\"approverActorMeaning\":\"ai-client-for-person\",\"requestedOn\":\"2026-11-20T09:00:00Z\",\"respondedOn\":\"2026-11-21T09:00:00Z\"}");
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}"));
        Assert.Equal("1", McpHarness.Text(data, "aiWork.aiApprovalsTotal"));
        Assert.Equal("1", McpHarness.Text(Js.Items(Js.Member(data, "aiWork"), "points")[5], "aiApprovals"));
    }

    // An AI answer the engine kept as a recommendation only (never counted toward the requirement, as the demo estate's
    // Finance Approvals Agent answered on Invoice Matching 1.12) is not an approval: AI approvals stay 0 (wave 8, W8-03).
    [Fact]
    public void ARecommendationOnlyAiAnswerIsNotAnAiApproval()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.SubmittedRetirement(h);
        StoredRow decision = h.Store.Rows("decision").First();
        h.Store.Seed("approval-record", "{\"decision\":\"" + decision.Id + "\",\"outcome\":\"approval-recommendation\",\"outcomeMeaning\":\"recommendation-only\",\"countsTowardRequirement\":false,"
            + "\"approverActorKind\":\"agent-identity\",\"approverActorMeaning\":\"agent-identity\",\"requestedOn\":\"2026-11-20T09:00:00Z\",\"respondedOn\":\"2026-11-21T09:00:00Z\"}");
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}"));
        Assert.Equal("0", McpHarness.Text(data, "aiWork.aiApprovalsTotal"));
        Assert.Equal("0", McpHarness.Text(Js.Items(Js.Member(data, "aiWork"), "points")[5], "aiApprovals"));
    }

    // Share registered: an earlier window reads the share its daily snapshot kept, as it stood that day, with source
    // snapshot (wave 8, W8-03); a window whose snapshot kept none reads its gap check runs, as before; the newest window
    // reads the records.
    [Fact]
    public void ShareRegisteredReadsAnEarlierWindowFromTheShareItsSnapshotKept()
    {
        McpHarness h = McpHarness.Create();
        SeedSnapshot(h, "2026-10-23", covered: 3, all: 4); // window 4: its snapshot kept no share
        string day = "2026-09-23";
        h.Store.Seed("state-snapshot", "{\"key\":\"state-snapshot:" + day + "\",\"snapshotDay\":\"" + day + "\",\"takenOn\":\"" + day + "T06:05:00Z\",\"trigger\":\"seed\",\"configurationVersion\":1,\"figuresVersion\":1,"
            + "\"registeredApplications\":4,\"ownerCoverage\":{\"covered\":2,\"all\":4},\"documentsCurrent\":{\"current\":5,\"all\":10},"
            + "\"shareRegistered\":{\"registered\":17,\"seen\":20,\"gapCheckRun\":null},\"reviewsOpen\":0,\"reviewsOverdue\":0,\"approvalsOpen\":0,\"approvalsOverdue\":0,\"aiDraftsWaiting\":0,"
            + "\"byTierStage\":[],\"byPortfolio\":[]}", key: "state-snapshot:" + day);

        JsonTreeNode share = Measure(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_measures", "{}")), "share-registered");
        Assert.Equal("85", McpHarness.Text(Point(share, 3), "value"));
        Assert.Equal("snapshot", McpHarness.Text(Point(share, 3), "source"));
        Assert.Equal("records", McpHarness.Text(Point(share, 4), "source"));
        Assert.Equal("records", McpHarness.Text(Point(share, 5), "source"));

        JsonTreeNode series = Js.Items(Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}")), "coverage"), "series").Single(s => Js.Text(s, "key") == "share-registered");
        JsonTreeNode point = Js.Items(series, "points")[3];
        Assert.Equal("17", McpHarness.Text(point, "numerator"));
        Assert.Equal("20", McpHarness.Text(point, "denominator"));
        Assert.Equal("snapshot", McpHarness.Text(point, "source"));
    }

    // A drill lists the records behind one bucket, paged like get_measures' rows; a bucket the figure does not name, a
    // figure without its bucket and a window that is not 7, 30 or 90 days are refused.
    [Fact]
    public void ADrillListsTheRecordsBehindABucketPage()
    {
        McpHarness h = McpHarness.Create();
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}"));
        JsonTreeNode cell = Js.Items(Js.Member(data, "composition"), "cells").OrderByDescending(c => Js.Number(c, "count")).First();
        long count = Js.Number(cell, "count")!.Value;
        string bucket = Js.Text(cell, "bucket")!;

        JsonTreeNode rows = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{\"figure\":\"composition\",\"bucket\":\"" + bucket + "\"}")), "rows")!;
        Assert.Equal(count, Js.Number(rows, "totalCount"));
        Assert.All(Js.Items(rows, "items"), r => Assert.Equal("business-application", Js.Text(r, "entity")));

        if (count >= 2)
        {
            JsonTreeNode first = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{\"figure\":\"composition\",\"bucket\":\"" + bucket + "\",\"top\":1}")), "rows")!;
            Assert.Single(Js.Items(first, "items"));
            string token = Js.Text(first, "skipToken")!;
            JsonTreeNode second = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{\"figure\":\"composition\",\"bucket\":\"" + bucket + "\",\"top\":1,\"skipToken\":\"" + token + "\"}")), "rows")!;
            Assert.NotEqual(Js.Text(Js.Items(first, "items")[0], "recordId"), Js.Text(Js.Items(second, "items")[0], "recordId"));
        }

        h.Fails(McpHarness.TokenReader, "get_reporting", "{\"figure\":\"flags\",\"bucket\":\"no-such-flag\"}", McpErrorCodes.Validation);
        h.Fails(McpHarness.TokenReader, "get_reporting", "{\"figure\":\"flags\"}", McpErrorCodes.Validation);
        h.Fails(McpHarness.TokenReader, "get_reporting", "{\"windowDays\":14}", McpErrorCodes.Validation);
    }

    // Wave 8 review R1-03: on a local run the product's base is the loopback http address the request came to, as every
    // other tool's record links (common recordUrl, B24-17). A get_reporting drill and a get_health drill answer with such
    // links and pass the output schema (they answered 500 while the drill's recordUrl took the https-only url def).
    [Fact]
    public void DrillLinksOnALocalHttpBasePassTheSchema()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.Deployment(h);
        McpServerCore local = McpHarness.NewServer(h.Backend, h.Telemetry, h.Clock, configure: o => o.RecordUrlBase = "http://127.0.0.1:5081/app/records");

        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}", server: local));
        string bucket = Js.Text(Js.Items(Js.Member(data, "composition"), "cells").First(c => Js.Number(c, "count") > 0), "bucket")!;
        JsonTreeNode rows = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{\"figure\":\"composition\",\"bucket\":\"" + bucket + "\"}", server: local)), "rows")!;
        Assert.NotEmpty(Js.Items(rows, "items"));
        Assert.All(Js.Items(rows, "items"), r => Assert.StartsWith("http://127.0.0.1:5081/app/records/", Js.Text(r, "recordUrl")));

        JsonTreeNode board = McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_health", "{}", server: local));
        JsonTreeNode cell = Js.Items(Js.Items(board, "rows")[0], "cells").First(c => Js.Number(c, "count") > 0);
        JsonTreeNode items = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_health", "{\"row\":\"estate\",\"signal\":\"" + Js.Text(cell, "signal") + "\"}", server: local)), "items")!;
        List<string> links = Js.Items(items, "items").Select(i => Js.Text(i, "recordUrl")).OfType<string>().ToList();
        Assert.NotEmpty(links);
        Assert.All(links, l => Assert.StartsWith("http://127.0.0.1:5081/app/records/", l));
    }

    // A portfolio narrows every figure to its applications; owner coverage reads a snapshot's byPortfolio for an earlier
    // window, and documents current, which a snapshot holds for the whole estate only, has no earlier value.
    [Fact]
    public void APortfolioNarrowsEveryFigure()
    {
        McpHarness h = McpHarness.Create();
        SeedSnapshot(h, "2026-10-23", covered: 3, all: 4, approvalsOverdue: 2, reviewsOverdue: 1, portfolio: McpHarness.Portfolio, ownerGaps: 1);

        JsonTreeNode estate = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}"));
        JsonTreeNode narrowed = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{\"portfolio\":\"" + McpHarness.Portfolio + "\"}"));
        Assert.Equal(McpHarness.Portfolio, McpHarness.Text(narrowed, "portfolio.portfolioId"));
        Assert.True(Js.Number(Js.Member(narrowed, "composition"), "total") <= Js.Number(Js.Member(estate, "composition"), "total"));

        // The estate's earlier window reads the estate's counts; the portfolio's reads byPortfolio (4 applications, 1 with a gap).
        Assert.Equal("75", McpHarness.Text(Js.Items(Js.Items(Js.Member(estate, "coverage"), "series")[0], "points")[4], "value"));
        JsonTreeNode portfolioOwners = Js.Items(Js.Items(Js.Member(narrowed, "coverage"), "series")[0], "points")[4];
        Assert.Equal("75", McpHarness.Text(portfolioOwners, "value"));
        Assert.Equal("snapshot", McpHarness.Text(portfolioOwners, "source"));
        Assert.Equal("portfolio", McpHarness.Text(Js.Items(Js.Member(narrowed, "coverage"), "series")[0], "scope"));
        Assert.Equal("null", McpHarness.Text(Js.Items(Js.Items(Js.Member(narrowed, "coverage"), "series")[1], "points")[4], "value"));
        Assert.Equal("estate", McpHarness.Text(Js.Items(Js.Member(narrowed, "coverage"), "series")[2], "scope"));

        // The approval flow's and the reviews' overdue counts at an earlier window's end come from the estate's snapshot.
        JsonTreeNode approvals = Js.Items(Js.Member(estate, "approvalFlow"), "points")[4];
        Assert.Equal("2", McpHarness.Text(approvals, "overdue"));
        Assert.Equal("snapshot", McpHarness.Text(approvals, "overdueSource"));
        Assert.Equal("1", McpHarness.Text(Js.Items(Js.Member(estate, "reviews"), "points")[4], "overdue"));
        Assert.Equal("null", McpHarness.Text(Js.Items(Js.Member(narrowed, "approvalFlow"), "points")[4], "overdue"));
        Assert.Equal("null", McpHarness.Text(Js.Items(Js.Member(estate, "approvalFlow"), "points")[3], "overdueSource"));

        h.Fails(McpHarness.TokenReader, "get_reporting", "{\"portfolio\":\"00000000-0000-4000-8000-0000000009ff\"}", McpErrorCodes.NotFound);
    }

    // An intake request the reader may not read (intake-visibility own in Balanced) is left out of the drill rows and
    // counted, in data and in the envelope's couldNotRead; the platform admin reads every one.
    [Fact]
    public void HiddenIntakesAreCountedNeverShown()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.SubmittedRetirement(h);
        h.Ok(McpHarness.TokenOwner, "save_intake_draft", "{\"title\":\"Fixture: field inspections\",\"need\":\"Inspectors record visits on a phone.\"}");

        JsonTreeNode reader = h.Ok(McpHarness.TokenReader, "get_reporting", "{}");
        long hidden = Js.Number(McpHarness.Data(reader), "hiddenIntakes") ?? 0;
        Assert.True(hidden > 0, "the reader reads another person's intake");
        Assert.Contains(Js.Items(reader, "couldNotRead"), c => Js.Text(c, "kind") == "intake-request" && Js.Number(c, "count") == hidden);
        Assert.Equal("0", McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_reporting", "{}")), "hiddenIntakes"));
    }

    // The AI-approvals drill keeps the approvalFlow drills' rule (wave 8 security review S8-02): an AI answer on a decision
    // about an intake the reader may not read is still counted, but its row is left out and counted in couldNotRead. The
    // write guard refuses such an answer (G-06), so the fixture seeds one past it; the platform admin sees its row.
    [Fact]
    public void AnAiApprovalOnAHiddenIntakeIsCountedNotListed()
    {
        McpHarness h = McpHarness.Create();
        string intake = Scenarios.SubmittedIntake(h);
        string decision = h.Store.Rows("decision").First(d => d.Text("subjectIntakeRequest") == intake).Id;
        string record = h.Store.Seed("approval-record", "{\"decision\":\"" + decision + "\",\"approvalRule\":\"fixture-rule-ai\",\"requiredRole\":\"platform-admin\",\"outcome\":\"approval-approved\",\"outcomeMeaning\":\"approved\","
            + "\"approverActorKind\":\"ai-client-for-person\",\"requestedOn\":\"2026-11-20T09:00:00Z\",\"respondedOn\":\"2026-11-21T09:00:00Z\"}", id: "00000000-0000-4000-8000-000000000981");

        string drill = "{\"figure\":\"aiWork\",\"bucket\":\"ai-approvals\"}";
        JsonTreeNode readerEnvelope = h.Ok(McpHarness.TokenReader, "get_reporting", drill);
        JsonTreeNode readerRows = Js.Member(McpHarness.Data(readerEnvelope), "rows")!;
        Assert.DoesNotContain(Js.Items(readerRows, "items"), r => Js.Text(r, "recordId") == record);
        Assert.Contains(Js.Items(readerEnvelope, "couldNotRead"), c => Js.Text(c, "kind") == "approval-record" && Js.Number(c, "count") >= 1);
        JsonTreeNode readerFigure = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_reporting", "{}")), "aiWork")!;
        Assert.True(Js.Number(Js.Items(readerFigure, "points").Last(), "aiApprovals") >= 1, "the count keeps the hidden answer");

        JsonTreeNode adminRows = Js.Member(McpHarness.Data(h.Ok(McpHarness.TokenAdmin, "get_reporting", drill)), "rows")!;
        Assert.Contains(Js.Items(adminRows, "items"), r => Js.Text(r, "recordId") == record);
    }
}
