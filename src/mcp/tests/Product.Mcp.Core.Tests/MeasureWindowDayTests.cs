using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// get_measures ends its windows on the reader's own calendar day (wave 7; document 24, B24-21 and B24-24): the day the
// web app sends, when it is within a day of the UTC day, else the UTC day, and dayBasis says which. Events keep their UTC
// day, and the newest window takes in what is after its end. The two signal ages count from the same day, never below 0.
//
// The harness's tokens run out 8 hours after its date (2026-11-22T09:00Z), so the clock stays on that UTC day: a US
// evening is 2026-11-22T01:30Z with the person's day 2026-11-21, and east of UTC is 2026-11-22T16:00Z with 2026-11-23.
public sealed class MeasureWindowDayTests
{
    private static readonly DateTime UsEvening = new(2026, 11, 22, 1, 30, 0, DateTimeKind.Utc);

    private static McpServerCore Person(McpHarness h, string? localDay)
    {
        return McpHarness.NewServer(h.Backend, h.Telemetry, h.Clock, configure: o =>
        {
            McpHarness.PersonEntry(o);
            o.CallerLocalDay = localDay;
        });
    }

    private static string DeploymentArguments(string key, string finishedOn)
    {
        return "{\"idempotencyKey\":\"" + key + "\",\"businessApplicationId\":\"" + McpHarness.Expense + "\",\"artifactName\":\"Expense solution\",\"artifactVersion\":\"1.0.0\","
            + "\"deploymentTargetId\":\"" + McpHarness.Production + "\",\"finishedOn\":\"" + finishedOn + "\",\"resultMeaning\":\"succeeded\"}";
    }

    // A production deployment on record, then its Finished On set to a moment the tool would not take, such as one after
    // the UTC day of now.
    private static void Deployment(McpHarness h, string key, string finishedOn)
    {
        string id = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "record_deployment", DeploymentArguments(key, "2026-11-22T01:00:00Z"))), "deploymentRecordId");
        StoredRow row = h.Store.Get("deployment-record", id)!;
        h.Store.Tamper("deployment-record", id, Js.With(row.Columns, ("finishedOn", JsonTreeNode.FromString(finishedOn))));
    }

    // The production deployments the measure counts in each window (the trend's denominators).
    private static string[] DeploymentsPerWindow(JsonTreeNode data)
    {
        JsonTreeNode measure = Js.Items(data, "measures").Single(m => McpHarness.Text(m, "key") == "deployments-on-record");
        return Js.Items(measure, "trend").Select(t => McpHarness.Text(t, "denominator")).ToArray();
    }

    private static JsonTreeNode Signal(JsonTreeNode data, int number)
    {
        return Js.Items(data, "signals").Single(g => McpHarness.Text(g, "number") == number.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void InAUsEveningTheWindowsEndOnThePersonsDayAndTheLastHoursCountInTheNewest()
    {
        McpHarness h = McpHarness.Create();
        h.Clock.UtcNow = UsEvening;
        h.Ok(McpHarness.TokenOwner, "record_deployment", DeploymentArguments("run-evening", "2026-11-22T01:00:00Z"));
        Deployment(h, "run-later", "2026-11-23T00:30:00Z");

        JsonTreeNode envelope = h.Ok(McpHarness.TokenReaderWeb, "get_measures", "{}", server: Person(h, "2026-11-21"));
        JsonTreeNode data = McpHarness.Data(envelope);
        Assert.Equal("caller", McpHarness.Text(data, "dayBasis"));
        Assert.Equal("2026-11-21", McpHarness.Text(data, "asOf"));
        Assert.Equal("2026-11-21", McpHarness.Text(Js.Items(data, "windows")[5], "to"));
        Assert.Equal("2026-10-23", McpHarness.Text(Js.Items(data, "windows")[5], "from"));
        Assert.Contains("the newest ending 2026-11-21, your calendar day", McpHarness.Text(envelope, "summary"));

        // The deployment of 8 pm in New York has the UTC day after the person's day: it counts in the newest window. The
        // one dated after the UTC day of now counts in none.
        Assert.Equal(new[] { "0", "0", "0", "0", "0", "1" }, DeploymentsPerWindow(data));

        // The same read with no day: the UTC day, named as such, and the same deployment in the newest window.
        JsonTreeNode utcEnvelope = h.Ok(McpHarness.TokenReader, "get_measures", "{}");
        JsonTreeNode utc = McpHarness.Data(utcEnvelope);
        Assert.Equal("utc", McpHarness.Text(utc, "dayBasis"));
        Assert.Equal("2026-11-22", McpHarness.Text(utc, "asOf"));
        Assert.Equal("2026-11-22", McpHarness.Text(Js.Items(utc, "windows")[5], "to"));
        Assert.Contains("the newest ending 2026-11-22, a UTC day", McpHarness.Text(utcEnvelope, "summary"));
        Assert.Equal(new[] { "0", "0", "0", "0", "0", "1" }, DeploymentsPerWindow(utc));
    }

    // The person entry with no day, and the AI client (the host never passes it a day), read the UTC day.
    [Fact]
    public void WithNoDayOrForAnAiClientTheWindowsEndOnTheUtcDay()
    {
        McpHarness h = McpHarness.Create();
        h.Clock.UtcNow = UsEvening;
        foreach ((string token, McpServerCore? server) in new[] { (McpHarness.TokenReaderWeb, Person(h, null)), (McpHarness.TokenReader, (McpServerCore?)null) })
        {
            JsonTreeNode envelope = h.Ok(token, "get_measures", "{}", server: server);
            Assert.Equal("utc", McpHarness.Text(McpHarness.Data(envelope), "dayBasis"));
            Assert.Equal("2026-11-22", McpHarness.Text(McpHarness.Data(envelope), "asOf"));
            Assert.Contains("a UTC day", McpHarness.Text(envelope, "summary"));
        }
    }

    // The day counts only within a day of the UTC day (2026-11-22 at the harness's clock), as for a write's default day.
    [Theory]
    [InlineData("2026-11-19", "utc", "2026-11-22")]
    [InlineData("not-a-day", "utc", "2026-11-22")]
    [InlineData(null, "utc", "2026-11-22")]
    [InlineData("2026-11-21", "caller", "2026-11-21")]
    [InlineData("2026-11-23", "caller", "2026-11-23")]
    public void TheDayCountsOnlyWithinADayOfTheUtcDay(string? localDay, string basis, string asOf)
    {
        McpHarness h = McpHarness.Create();
        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReaderWeb, "get_measures", "{}", server: Person(h, localDay)));
        Assert.Equal(basis, McpHarness.Text(data, "dayBasis"));
        Assert.Equal(asOf, McpHarness.Text(data, "asOf"));
        Assert.Equal(asOf, McpHarness.Text(Js.Items(data, "windows").Last(), "to"));
    }

    // East of UTC the person's day is after the UTC day: a moment dated on that day counts in the newest window, where a
    // UTC reader counts it in none.
    [Fact]
    public void EastOfUtcAMomentOnThePersonsDayCountsInTheNewestWindow()
    {
        McpHarness h = McpHarness.Create();
        h.Clock.UtcNow = new DateTime(2026, 11, 22, 16, 0, 0, DateTimeKind.Utc);
        Deployment(h, "run-tomorrow", "2026-11-23T00:30:00Z");

        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReaderWeb, "get_measures", "{}", server: Person(h, "2026-11-23")));
        Assert.Equal("caller", McpHarness.Text(data, "dayBasis"));
        Assert.Equal("2026-11-23", McpHarness.Text(data, "asOf"));
        Assert.Equal(new[] { "0", "0", "0", "0", "0", "1" }, DeploymentsPerWindow(data));

        JsonTreeNode utc = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_measures", "{}"));
        Assert.Equal(new[] { "0", "0", "0", "0", "0", "0" }, DeploymentsPerWindow(utc));
    }

    // A gap check and a version published after 00:00 UTC, read in a US evening: today for that reader, never a negative
    // age. With no day, a check of the day before reads 1 day ago.
    [Fact]
    public void TheSignalAgesCountFromTheReadersDayAndNeverGoBelowZero()
    {
        McpHarness h = McpHarness.Create();
        h.Clock.UtcNow = UsEvening;
        h.Store.Seed("gap-check-run", "{\"finishedOn\":\"2026-11-22T00:30:00Z\"}");
        StoredRow version = h.Store.Query(RowQuery.For("configuration-set-version")).Single();
        h.Store.Tamper("configuration-set-version", version.Id, Js.With(version.Columns, ("publishedOn", JsonTreeNode.FromString("2026-11-22T00:15:00Z"))));

        JsonTreeNode data = McpHarness.Data(h.Ok(McpHarness.TokenReaderWeb, "get_measures", "{}", server: Person(h, "2026-11-21")));
        JsonTreeNode gap = Signal(data, 3);
        Assert.Equal("0", McpHarness.Text(gap, "value"));
        Assert.StartsWith("Last gap check today;", McpHarness.Text(gap, "note"), StringComparison.Ordinal);
        JsonTreeNode kept = Signal(data, 5);
        Assert.Equal("0", McpHarness.Text(kept, "value"));
        Assert.Equal("The version in force was published today.", McpHarness.Text(kept, "note"));

        McpHarness day = McpHarness.Create();
        day.Store.Seed("gap-check-run", "{\"finishedOn\":\"2026-11-21T10:00:00Z\"}");
        JsonTreeNode utc = McpHarness.Data(day.Ok(McpHarness.TokenReader, "get_measures", "{}"));
        Assert.Equal("utc", McpHarness.Text(utc, "dayBasis"));
        Assert.Equal("1", McpHarness.Text(Signal(utc, 3), "value"));
        Assert.StartsWith("Last gap check 1 day ago;", McpHarness.Text(Signal(utc, 3), "note"), StringComparison.Ordinal);
    }
}
