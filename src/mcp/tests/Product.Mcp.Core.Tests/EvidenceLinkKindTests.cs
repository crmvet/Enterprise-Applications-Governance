using System;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Product.Mcp.Core.Contracts;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// The two Microsoft evidence link kinds of Balanced through save_link (document 21, C37 Link Kind and the tool list;
// B21-12): a Defender finding and a Purview Audit record, both of the evidence category. Each takes only its portal's
// address (its Url Pattern), so a wrong link stays out with the pattern's reason. A Purview audit record has no page of
// its own, so the link holds the audit search and the label carries the record's ID. The product only links: it never
// reads Purview or Defender, whose tools keep their jobs. The evidence level is what the caller sets; an AI client's link
// with none is as reported. No tool code changed for these kinds: they are configuration rows.
public sealed class EvidenceLinkKindTests
{
    private const string DefenderUrl = "https://security.microsoft.com/alerts/da637900000000000000_-1234567890";
    private const string PurviewUrl = "https://purview.microsoft.com/audit/auditsearch";

    // The business owner opens the security review of the expense app on the web app and links a Defender finding at the
    // level they checked it. The review page lists it with its kind's label, and the multitenant view of the portal is
    // the same portal.
    [Fact]
    public void ADefenderUrlSavesAsADefenderFinding()
    {
        McpHarness h = McpHarness.Create();
        McpServerCore web = h.PersonServer();
        string review = SecurityReview(h);

        JsonTreeNode saved = McpHarness.Data(h.Ok(McpHarness.TokenOwnerWeb, "save_link", Link(review, "defender-finding", DefenderUrl, "Defender alert: unusual sign-in to the expense flow", ",\"evidenceLevelKey\":\"checked\""), server: web));
        Assert.Equal("evidence", McpHarness.Text(saved, "linkCategory"));
        StoredRow row = h.Store.Get("evidence-link", McpHarness.Text(saved, "linkId"))!;
        Assert.Equal("defender-finding", row.Text("linkKind"));
        Assert.Equal(DefenderUrl, row.Text("url"));
        Assert.Equal("checked", row.Text("evidenceLevel"));
        Assert.Equal(review, row.Text("subjectReview"));
        Assert.Equal("person", McpHarness.Text(saved, "performedBy.actorKind"));
        Assert.Equal(false, Js.Flag(saved, "isAiCreated"));

        h.Ok(McpHarness.TokenOwnerWeb, "save_link", Link(review, "defender-finding", "https://mto.security.microsoft.com/incidents/42", "Defender incident 42, multitenant view", ",\"evidenceLevelKey\":\"checked\""), server: web);

        JsonTreeNode page = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_review", "{\"reviewId\":\"" + review + "\"}"));
        var evidence = Js.Items(page, "evidence");
        Assert.Equal(2, evidence.Count);
        Assert.All(evidence, e => Assert.Equal("defender-finding", McpHarness.Text(e, "linkKind.key")));
        Assert.All(evidence, e => Assert.Equal("Defender finding", McpHarness.Text(e, "linkKind.label")));
        Assert.Equal("checked", McpHarness.Text(evidence[0], "evidenceLevel.key"));

        // The kinds are configuration rows of the evidence category, with the tools they link to.
        JsonTreeNode kinds = McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_configuration", "{\"entity\":\"link-kind\",\"keys\":[\"defender-finding\",\"purview-audit-record\"]}"));
        var rows = Js.Items(kinds, "rows").ToDictionary(r => McpHarness.Text(r, "key"), r => r, StringComparer.Ordinal);
        Assert.Equal("Defender finding", McpHarness.Text(rows["defender-finding"], "label"));
        Assert.Equal("Purview Audit record", McpHarness.Text(rows["purview-audit-record"], "label"));
        Assert.All(rows.Values, r => Assert.Equal("evidence", McpHarness.Text(r, "fields.linkCategory")));
        Assert.Equal("defender", McpHarness.Text(rows["defender-finding"], "fields.toolKey"));
        Assert.Equal("purview", McpHarness.Text(rows["purview-audit-record"], "fields.toolKey"));
    }

    // A link at another address is refused with the pattern's reason and its kind as the rule: another host, a host that
    // only starts like the portal's, and the other portal's address. Nothing is written but the audit entry. (A plain
    // http address never reaches the pattern: the url type takes https only.)
    [Theory]
    [InlineData("defender-finding", "https://portal.azure.com/#view/Microsoft_Azure_Security/AlertBlade")]
    [InlineData("defender-finding", "https://security.microsoft.com.example.org/alerts/1")]
    [InlineData("defender-finding", PurviewUrl)]
    [InlineData("purview-audit-record", DefenderUrl)]
    [InlineData("purview-audit-record", "https://compliance.example.org/audit/1")]
    public void AnotherHostIsRefusedWithThePatternsReason(string kind, string url)
    {
        McpHarness h = McpHarness.Create();
        string review = SecurityReview(h);
        static string Links(McpHarness harness) => string.Join("|", harness.Store.Dump().Split('\n').Where(l => l.StartsWith("evidence-link ", StringComparison.Ordinal)));
        string before = Links(h);

        JsonTreeNode refused = h.Fails(McpHarness.TokenOwnerWeb, "save_link", Link(review, kind, url, "A link at another address"), McpErrorCodes.RuleViolation, server: h.PersonServer());
        Assert.Equal(kind, McpHarness.Text(refused, "error.ruleKey"));
        Assert.Contains("does not match the pattern of link kind", McpHarness.Text(refused, "error.message"), StringComparison.Ordinal);
        Assert.Contains(kind, McpHarness.Text(refused, "error.message"), StringComparison.Ordinal);
        Assert.Equal(before, Links(h));

        // The same refusal for an AI client acting for the owner: a rule, not an AI lock.
        h.Fails(McpHarness.TokenOwner, "save_link", Link(review, kind, url, "A link at another address"), McpErrorCodes.RuleViolation);
        Assert.Equal(before, Links(h));
    }

    // Claude Code, for the business owner, links the audit search that holds a Purview Audit record, with the record's ID
    // in the label. With no level given, the link is as reported, stamped as the AI client acting for the person, and
    // AI-created. The audit trail names the write.
    [Fact]
    public void AnAiClientAddsOneAsReported()
    {
        McpHarness h = McpHarness.Create();
        string review = SecurityReview(h);

        JsonTreeNode envelope = h.Ok(McpHarness.TokenOwner, "save_link", Link(review, "purview-audit-record", PurviewUrl, "Purview audit record 7f3c9a2e: export of the expense data"));
        JsonTreeNode saved = McpHarness.Data(envelope);
        StoredRow row = h.Store.Get("evidence-link", McpHarness.Text(saved, "linkId"))!;
        Assert.Equal("purview-audit-record", row.Text("linkKind"));
        Assert.Equal("as-reported", row.Text("evidenceLevel"));
        Assert.Equal("Purview audit record 7f3c9a2e: export of the expense data", row.Text("label"));
        Assert.Equal("ai-client-for-person", McpHarness.Text(saved, "performedBy.actorKind"));
        Assert.Equal(true, Js.Flag(saved, "isAiCreated"));
        Assert.Contains(h.Store.Query(RowQuery.For("audit-entry").Where("rowId", row.Id)), a => a.Text("actorKind") == "ai-client-for-person");

        JsonTreeNode item = Assert.Single(Js.Items(McpHarness.Data(h.Ok(McpHarness.TokenReader, "get_review", "{\"reviewId\":\"" + review + "\"}")), "evidence"));
        Assert.Equal("Purview Audit record", McpHarness.Text(item, "linkKind.label"));
        Assert.Equal("as-reported", McpHarness.Text(item, "evidenceLevel.key"));
        Assert.Equal("true", McpHarness.Text(item, "isAiCreated"));

        // An evidence link is append-only: the AI client cannot rewrite it, and a correction is a new link beside it.
        h.Fails(McpHarness.TokenOwner, "save_link", "{\"linkId\":\"" + row.Id + "\"," + Link(review, "purview-audit-record", PurviewUrl, "Rewritten").TrimStart('{'), McpErrorCodes.RuleViolation);
        Assert.Equal("Purview audit record 7f3c9a2e: export of the expense data", h.Store.Get("evidence-link", row.Id)!.Text("label"));
    }

    // A security review of the expense app, requested by its owner: the record the two kinds link from in the demo.
    private static string SecurityReview(McpHarness h)
    {
        return McpHarness.Text(McpHarness.Data(h.Ok(McpHarness.TokenOwner, "request_security_review", "{\"businessApplicationId\":\"" + McpHarness.Expense + "\",\"reason\":\"A new connector to the ledger\"}")), "reviewId");
    }

    private static string Link(string review, string kind, string url, string label, string extra = "")
    {
        return "{\"linkCategory\":\"evidence\",\"subjectKind\":\"review\",\"subjectId\":\"" + review + "\",\"linkKindKey\":\"" + kind + "\",\"url\":\"" + url + "\",\"label\":\"" + label + "\"" + extra + "}";
    }
}
