using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Runtime;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Xunit;

namespace Product.Mcp.Core.Tests;

// Only the admin a configuration draft names as Instructed By revises it, directly or through their own AI client
// (security review of wave 5; document 26, B26-23). In Regulated a second configuration admin accepts a change, and the
// accepter rule compares the accepter with the instructing admin only, so an admin who rewrote another admin's draft
// could accept rows they wrote. Through the tools: another admin's AI client is refused with not_authorized, the draft
// keeps its change, and the refused attempt is recorded as a product event (call-refused) with the engine's reason code.
public sealed class ConfigurationDraftOwnerTests
{
    private const string SecondConfigAdmin = "00000000-0000-4000-8000-0000000002ca";

    [Fact]
    public void AnotherAdminsAiClientDoesNotReviseTheDraftAndTheRefusalIsRecorded()
    {
        McpHarness h = McpHarness.Create(preset: "regulated");
        var second = new CallerIdentity(SecondConfigAdmin, PrincipalKind.User, CallerEntry.Person, new[] { McpHarness.ConfigurationAdminGroup }, "Web app", true);
        const string Patch = "{\"schemaVersion\":\"1.0\",\"manifest\":{\"kind\":\"patch\",\"baseVersionNumber\":1},\"operations\":["
            + "{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"mcp-page-size-max\",\"values\":{\"value\":40}}]}";
        RuntimeOutcome proposed = h.Runtime.ProposeConfigurationChange(second, new ConfigurationProposal(CanonicalJson.Parse(Patch), 1, "Keep pages short."));
        Assert.True(proposed.Succeeded, proposed.ToString());
        string draft = proposed.RowId!;
        string before = Js.Write(h.Store.Get("configuration-draft", draft)!.Columns);

        string revise = Scenarios.ProposalArguments().TrimEnd('}') + ",\"configurationDraftId\":\"" + draft + "\"}";
        JsonTreeNode refused = h.Fails(McpHarness.TokenConfigAdmin, "propose_configuration_change", revise, McpErrorCodes.NotAuthorized);
        Assert.Contains("Another configuration admin instructed this Configuration Draft", McpHarness.Text(refused, "error.message"), StringComparison.Ordinal);
        Assert.Equal(before, Js.Write(h.Store.Get("configuration-draft", draft)!.Columns));
        Assert.Equal(SecondConfigAdmin, h.Store.Get("configuration-draft", draft)!.Text("instructedBy"));

        StoredRow refusal = h.Store.Query(RowQuery.For("audit-entry").Where("operation", "call-refused")).Single(e => e.Text("entityName") == "propose_configuration_change");
        Assert.Equal(draft, refusal.Text("rowId"));
        Assert.Equal(McpHarness.ConfigAdmin, refusal.Text("actor"));
        Assert.Equal("ai-client-for-person", refusal.Text("actorKind"));
        Assert.Equal("config.draft-instructor-only", McpHarness.Text(refusal.Column("changedValuesJson")!, "reasonCode"));
        Assert.Equal(McpErrorCodes.NotAuthorized, McpHarness.Text(refusal.Column("changedValuesJson")!, "code"));

        // The admin's own draft stays theirs to revise through their AI client.
        string own = McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change", Scenarios.ProposalArguments())), "configurationDraftId");
        JsonTreeNode revised = McpHarness.Data(h.Ok(McpHarness.TokenConfigAdmin, "propose_configuration_change", Scenarios.ProposalArguments().Replace("Lower the largest page", "Lower the largest page, as asked").TrimEnd('}') + ",\"configurationDraftId\":\"" + own + "\"}"));
        Assert.Equal(own, McpHarness.Text(revised, "configurationDraftId"));
        Assert.Equal("Lower the largest page, as asked", h.Store.Get("configuration-draft", own)!.Text("proposalRationale"));
    }
}
