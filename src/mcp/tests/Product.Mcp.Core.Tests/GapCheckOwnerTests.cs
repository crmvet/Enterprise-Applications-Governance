using System;
using Product.Engine.Core.Canonical;
using Product.Mcp.Core.Backend;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Mcp.Core.Tests;

// The gap check's owner comparison (document 23, the matched step; document 25, OP-13). For a registered component an
// item matches, the owner Microsoft lists is compared with the application's current owners; the run keeps only whether
// they differ and when it compared, and never stores Microsoft's owner. The object IDs below are fictional test values.
public sealed class GapCheckOwnerTests
{
    private const string Admin = McpHarness.TokenAdmin;

    // A listed owner found nowhere else in the store.
    private const string Stranger = "00000000-0000-4000-8000-0000000c0de1";

    private const string ExpenseCanvas = "00000000-0000-0000-0000-000000000101";

    private const string ExpenseSecondCanvas = "00000000-0000-0000-0000-000000000103";

    private const string TravelCanvas = "00000000-0000-0000-0000-000000000104";

    private const string SeededCanvas = "00000000-0000-0000-0000-000000000105";

    private const string OrphanCanvas = "00000000-0000-0000-0000-000000000106";

    private static InventoryItem Item(string externalId, string? listedOwner = null)
    {
        return new InventoryItem(externalId, "microsoft.powerapps/canvasapps", "Fixture item " + externalId.Substring(33), "Fixture production", "canvas-app", listedOwnerObjectId: listedOwner);
    }

    private static string Component(McpHarness h, string application, string externalId, string? extraColumns = null, string? id = null)
    {
        return h.Store.Seed("technical-component", "{\"businessApplication\":\"" + application + "\",\"componentKind\":\"canvas-app\",\"linkKind\":\"power-platform-resource\","
            + "\"externalId\":\"" + externalId + "\",\"labelAsSeen\":\"Fixture item\"" + (extraColumns ?? string.Empty) + "}", id: id);
    }

    private static DateTime? CheckedOn(McpHarness h, string componentId)
    {
        return Js.ParseMoment(h.Store.Get("technical-component", componentId)!.Text("ownerCheckedOn"));
    }

    private static JsonTreeKind Differs(McpHarness h, string componentId)
    {
        return h.Store.Get("technical-component", componentId)!.Column("ownerDiffers")?.Kind ?? JsonTreeKind.Null;
    }

    [Fact]
    public void AListedOwnerOutsideTheRegisterDiffersAndNoRowHoldsIt()
    {
        McpHarness h = McpHarness.Create();
        Assert.DoesNotContain(Stranger, h.Store.Dump(), StringComparison.OrdinalIgnoreCase);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.Items = new[] { Item(ExpenseCanvas, Stranger) };

        JsonTreeNode run = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{}"));

        Assert.Equal("1", McpHarness.Text(run, "lastSeenUpdated"));
        Assert.Equal(JsonTreeKind.True, Differs(h, McpHarness.ExpenseApp));
        Assert.Equal(h.Clock.UtcNow, CheckedOn(h, McpHarness.ExpenseApp));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(h.Store.Get("technical-component", McpHarness.ExpenseApp)!.Text("lastSeenOn")));
        Assert.DoesNotContain(Stranger, h.Store.Dump(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Stranger, Js.Write(run), StringComparison.OrdinalIgnoreCase);

        JsonTreeNode owners = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_application_owners", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\"}"));
        Assert.Equal("true", McpHarness.Text(owners, "microsoftOwnerDiffers"));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(McpHarness.Text(owners, "ownerCheckedOn")));
        Assert.DoesNotContain(Stranger, Js.Write(owners), StringComparison.OrdinalIgnoreCase);
    }

    // The deputy is among the owners; the business owner's ID in upper case is the same principal.
    [Theory]
    [InlineData(McpHarness.Deputy)]
    [InlineData("00000000-0000-4000-8000-000000000201")]
    [InlineData("00000000-0000-4000-8000-000000000201", true)]
    public void AListedOwnerAmongTheRegistersOwnersAgrees(string listed, bool upperCase = false)
    {
        McpHarness h = McpHarness.Create();
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.Items = new[] { Item(ExpenseCanvas, upperCase ? listed.ToUpperInvariant() : listed) };

        h.Ok(Admin, "run_gap_check", "{}");

        Assert.Equal(JsonTreeKind.False, Differs(h, McpHarness.ExpenseApp));
        Assert.Equal(h.Clock.UtcNow, CheckedOn(h, McpHarness.ExpenseApp));
        JsonTreeNode owners = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_application_owners", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\"}"));
        Assert.Equal("false", McpHarness.Text(owners, "microsoftOwnerDiffers"));
    }

    // An application with no current owners: the server sends an empty list, so a listed owner differs.
    [Fact]
    public void AnApplicationWithNoOwnersDiffersFromAnyListedOwner()
    {
        McpHarness h = McpHarness.Create();
        const string orphan = "00000000-0000-4000-8000-0000000017f1";
        h.Store.Seed("business-application", "{\"name\":\"Fixture orphan\",\"recordNumber\":\"APP-190\",\"purpose\":\"Fixture\",\"applicationKind\":\"power-platform-app\",\"portfolio\":\"" + McpHarness.Portfolio
            + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-2\",\"lifecycleStage\":\"operate\",\"stageSince\":\"2026-01-05T00:00:00Z\"}", id: orphan);
        string component = Component(h, orphan, OrphanCanvas);
        h.Inventory.Items = new[] { Item(OrphanCanvas, McpHarness.Owner) };

        h.Ok(Admin, "run_gap_check", "{}");

        Assert.Equal(JsonTreeKind.True, Differs(h, component));
        Assert.Equal(h.Clock.UtcNow, CheckedOn(h, component));
    }

    // No listed owner, an empty one or one that is not an object ID: nothing is compared, so the seeded flag and date
    // stay, while Last Seen On moves.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-object-id")]
    public void AnItemThatListsNoOwnerLeavesTheFlagAndTheDateAsTheyWere(string? listed)
    {
        McpHarness h = McpHarness.Create();
        string component = Component(h, McpHarness.Expense, SeededCanvas, ",\"ownerDiffers\":true,\"ownerCheckedOn\":\"2026-11-17T07:00:00Z\"");
        string before = Js.Write(h.Store.Get("technical-component", McpHarness.ExpenseApp)!.Columns);
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        h.Inventory.Items = new[] { Item(SeededCanvas, listed), Item(ExpenseCanvas) };

        JsonTreeNode run = McpHarness.Data(h.Ok(Admin, "run_gap_check", "{}"));

        Assert.Equal("2", McpHarness.Text(run, "lastSeenUpdated"));
        Assert.Equal(JsonTreeKind.True, Differs(h, component));
        Assert.Equal(new DateTime(2026, 11, 17, 7, 0, 0, DateTimeKind.Utc), CheckedOn(h, component));
        Assert.Equal(h.Clock.UtcNow, Js.ParseMoment(h.Store.Get("technical-component", component)!.Text("lastSeenOn")));
        string after = Js.Write(h.Store.Get("technical-component", McpHarness.ExpenseApp)!.Columns);
        Assert.DoesNotContain("ownerDiffers", after, StringComparison.Ordinal);
        Assert.DoesNotContain("ownerCheckedOn", after, StringComparison.Ordinal);
        Assert.NotEqual(before, after);
    }

    // compareOnly writes nothing to the register, so it reads no owners and compares none.
    [Fact]
    public void ACompareOnlyRunComparesNoOwner()
    {
        McpHarness h = McpHarness.Create();
        h.Inventory.Items = new[] { Item(ExpenseCanvas, Stranger) };

        h.Ok(Admin, "run_gap_check", "{\"compareOnly\":true}");

        Assert.Equal(JsonTreeKind.Null, Differs(h, McpHarness.ExpenseApp));
        Assert.Null(CheckedOn(h, McpHarness.ExpenseApp));
    }

    // The owners are read once per application and only for components this page matches whose item lists an owner: a
    // page whose items list no owner reads none, two matched components of one application read once, and a second
    // application reads once more. The store's read count is the counting port.
    [Fact]
    public void TheOwnersAreReadOncePerApplicationAndOnlyWhereAnItemListsAnOwner()
    {
        long Reads(bool listOwners, bool withTravel, bool compareOnly = false)
        {
            McpHarness h = McpHarness.Create();
            Component(h, McpHarness.Expense, ExpenseSecondCanvas, id: "00000000-0000-4000-8000-0000000005c1");
            Component(h, McpHarness.Travel, TravelCanvas, id: "00000000-0000-4000-8000-0000000005c2");
            string? owner = listOwners ? Stranger : null;
            h.Inventory.Items = withTravel
                ? new[] { Item(ExpenseCanvas, owner), Item(ExpenseSecondCanvas, owner), Item(TravelCanvas, owner) }
                : new[] { Item(ExpenseCanvas, owner), Item(ExpenseSecondCanvas, owner), Item(TravelCanvas) };
            h.Ok(McpHarness.TokenReader, "whoami");
            int before = h.Store.TransactionReads;
            h.Ok(Admin, "run_gap_check", compareOnly ? "{\"compareOnly\":true}" : "{}");
            long reads = h.Store.TransactionReads - before;
            if (listOwners && !compareOnly)
            {
                Assert.Equal(JsonTreeKind.True, Differs(h, McpHarness.ExpenseApp));
                Assert.Equal(JsonTreeKind.True, Differs(h, "00000000-0000-4000-8000-0000000005c1"));
                Assert.Equal(withTravel ? JsonTreeKind.True : JsonTreeKind.Null, Differs(h, "00000000-0000-4000-8000-0000000005c2"));
            }

            return reads;
        }

        long none = Reads(listOwners: false, withTravel: true);
        Assert.Equal(none + 1, Reads(listOwners: true, withTravel: false));
        Assert.Equal(none + 2, Reads(listOwners: true, withTravel: true));
        Assert.Equal(Reads(listOwners: false, withTravel: true, compareOnly: true), Reads(listOwners: true, withTravel: true, compareOnly: true));
    }

    // The port maps an empty or non-GUID listed owner to none, so a reader's stray value never stops a run.
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("someone@example.org", null)]
    [InlineData("00000000-0000-4000-8000-0000000c0de1", "00000000-0000-4000-8000-0000000c0de1")]
    public void TheInventoryItemKeepsOnlyAGuidAsTheListedOwner(string? given, string? kept)
    {
        Assert.Equal(kept, new InventoryItem("x", "microsoft.flow/flows", "Fixture flow", listedOwnerObjectId: given).ListedOwnerObjectId);
    }
}
