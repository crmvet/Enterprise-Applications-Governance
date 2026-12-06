using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Azure.Tests;

// Wave 8, W8-05-15: the health board on the demo estate as it stands on its estate day (2026-11-28, seed/estate-dates.mjs),
// under the thresholds the demo binding configures. No row of the estate is changed to paint a colour, and no threshold
// is changed to fit: the board shows what the estate's own rows give, so this pins the picture the demo opens on, cell by
// cell. The demo kit's test "the health board on each demo day" counts the same grid from the estate's rows on every
// demo day and reads the verdict sentence from this file, so the two never drift.
// The estate row is judged on the estate's own totals (W8-05-18, wave 8 review R1-06): its count cells against the
// portfolio threshold times the 5 top-level portfolios, so People and workplace's red owners leaving (1 across the estate,
// red from 5 there) no longer makes the estate red; it was "Estate red." while the estate took its worst portfolio.
// Two portfolio rows are red by the estate's own facts: People and workplace (Natalie Brooks left Travel Requests with no
// successor; owners leaving red from 1) and Accounts payable (documents current 71.4%, below the red of 75: Supplier
// Onboarding's runbook is missing, which S-22 links, and Supplier Price Agent's architecture decision record is a
// draft). Field Apps Support holds two applications, one with an owner gap (Inspection Scheduler's deputy business owner,
// which S-04.11 proposes), so its owner coverage is 50%, red below 75. The review's target (estate yellow, portfolios 4
// green, 1 yellow, 1 red, teams 3 green, 1 yellow) needs those story rows changed, and the live demo adds the director's
// stories on top (Paul Jenkins's confirmed leave, the refused AI calls and the gap check's claims), so it waits for a
// decision about those stories rather than a change of thresholds.
public sealed class HealthDemoTests
{
    private static readonly DateTime EstateDay = new(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc);

    // Each row and its cells: signal=value status, as get_health answers the platform admin on the estate day.
    private static readonly string[] Grid =
    {
        "Estate: yellow | owner-coverage=87.5 yellow, deputies=3 yellow, reviews-overdue=4 yellow, approvals-expiring=0 green, documents-current=87.5 yellow, share-registered=null grey, flags-open=4 yellow, owners-leaving=1 yellow, slide-back-signals=2 yellow",
        "Customer services: yellow | owner-coverage=88.9 yellow, deputies=0 green, reviews-overdue=2 yellow, approvals-expiring=0 green, documents-current=88.9 yellow, share-registered=null estate-only, flags-open=0 green, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Field operations: yellow | owner-coverage=86.7 yellow, deputies=1 yellow, reviews-overdue=1 yellow, approvals-expiring=0 green, documents-current=89.5 yellow, share-registered=null estate-only, flags-open=2 yellow, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Finance: yellow | owner-coverage=90 yellow, deputies=0 green, reviews-overdue=0 green, approvals-expiring=0 green, documents-current=86.7 yellow, share-registered=null estate-only, flags-open=2 yellow, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Accounts payable: red | owner-coverage=80 yellow, deputies=0 green, reviews-overdue=0 green, approvals-expiring=0 green, documents-current=71.4 red, share-registered=null estate-only, flags-open=2 yellow, owners-leaving=0 green, slide-back-signals=null estate-only",
        "People and workplace: red | owner-coverage=77.8 yellow, deputies=2 yellow, reviews-overdue=1 yellow, approvals-expiring=0 green, documents-current=77.8 yellow, share-registered=null estate-only, flags-open=0 green, owners-leaving=1 red, slide-back-signals=null estate-only",
        "Shared platforms: green | owner-coverage=100 green, deputies=0 green, reviews-overdue=0 green, approvals-expiring=0 green, documents-current=91.7 green, share-registered=null estate-only, flags-open=0 green, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Field Apps Support: red | owner-coverage=50 red, deputies=1 yellow, reviews-overdue=0 green, approvals-expiring=0 green, documents-current=83.3 yellow, share-registered=null estate-only, flags-open=1 yellow, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Finance Apps Support: green | owner-coverage=100 green, deputies=0 green, reviews-overdue=0 green, approvals-expiring=0 green, documents-current=100 green, share-registered=null estate-only, flags-open=0 green, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Platform Team: yellow | owner-coverage=100 green, deputies=0 green, reviews-overdue=0 green, approvals-expiring=0 green, documents-current=87.5 yellow, share-registered=null estate-only, flags-open=0 green, owners-leaving=0 green, slide-back-signals=null estate-only",
        "Service Desk: yellow | owner-coverage=100 green, deputies=0 green, reviews-overdue=1 yellow, approvals-expiring=0 green, documents-current=87.5 yellow, share-registered=null estate-only, flags-open=0 green, owners-leaving=0 green, slide-back-signals=null estate-only",
    };

    [Fact]
    public void TheDemoBoardShowsTheEstatesOwnFacts()
    {
        using ReadSpeedTests.SpeedWorld world = ReadSpeedTests.SpeedWorld.Create(0, asOf: EstateDay);
        JsonTreeNode data = world.Call(Personas.Mike, "get_health", "{}");
        string[] grid = Js.Items(data, "rows").Select(r => Js.Text(r, "name") + ": " + Js.Text(r, "status") + " | "
            + string.Join(", ", Js.Items(r, "cells").Select(c => Js.Text(c, "signal") + "=" + Js.Write(Js.Member(c, "value")!) + " " + Js.Text(c, "status")))).ToArray();
        string shown = string.Join(Environment.NewLine, grid);
        TestContext.Current.TestOutputHelper?.WriteLine(shown);
        string sentence = Js.Text(Js.Member(data, "verdict"), "sentence") ?? string.Empty;
        Assert.True(sentence == "Estate yellow. Portfolios: 1 green, 3 yellow, 2 red. Teams: 1 green, 2 yellow, 1 red.", sentence + Environment.NewLine + shown);
        Assert.Equal(Grid, grid);

        // The estate's owners leaving cell says why it is yellow with one red portfolio (W8-05-18).
        JsonTreeNode estateLeaving = Js.Items(Js.Items(data, "rows")[0], "cells").Single(c => Js.Text(c, "signal") == "owners-leaving");
        Assert.True((Js.Text(estateLeaving, "statusReason") ?? string.Empty).Contains("red from 5, from the health-thresholds setting, each the threshold for one portfolio times the 5 top-level rows.", StringComparison.Ordinal), Js.Text(estateLeaving, "statusReason"));
    }
}
