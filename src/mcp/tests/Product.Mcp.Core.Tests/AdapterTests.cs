using Product.Engine.Core.Canonical;
using Product.Mcp.Core.Json;
using Product.Mcp.Core.Protocol;
using Xunit;

namespace Product.Mcp.Core.Tests;

// The thin adapter seam for the MCP library. The core references no MCP library; the pass-through stub passes
// one HTTP request straight to the core.
public sealed class AdapterTests
{
    [Fact]
    public void ThePassThroughStubHandsTheMessageToTheCore()
    {
        McpHarness h = McpHarness.Create();
        IMcpLibraryAdapter adapter = new PassThroughMcpAdapter(h.Server);
        Assert.Contains("pass-through stub", adapter.LibraryName, System.StringComparison.Ordinal);

        McpHttpResponse ok = adapter.Handle(new McpHttpRequest("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"whoami\",\"arguments\":{}}}", "Bearer " + McpHarness.TokenOwner));
        Assert.Equal(200, ok.Status);
        JsonTreeNode envelope = Js.Member(Js.Member(Js.Parse(ok.Body!), "result"), "structuredContent")!;
        Assert.Equal(true, Js.Flag(envelope, "ok"));

        McpHttpResponse unauthenticated = adapter.Handle(new McpHttpRequest("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}"));
        Assert.Equal(401, unauthenticated.Status);
        Assert.True(unauthenticated.Headers.ContainsKey("WWW-Authenticate"));

        Assert.Equal(JsonRpcCodes.ParseError, Js.Number(Js.Member(Js.Parse(adapter.Handle(new McpHttpRequest("{not json")).Body!), "error"), "code"));
        Assert.Equal(JsonRpcCodes.InvalidRequest, Js.Number(Js.Member(Js.Parse(adapter.Handle(new McpHttpRequest("[]")).Body!), "error"), "code"));
        Assert.Null(adapter.Handle(new McpHttpRequest("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", "Bearer " + McpHarness.TokenOwner)).Body);
    }

    // A string with a lone surrogate (half of a UTF-16 pair) is not valid Unicode text, so the engine's JSON reader
    // refuses the body and the key never reaches the engine (document 24, B24-28; document 25, B25-28). The answer is
    // the parse error, status 400, with words that say why and never the key; nothing is written. A key with a whole
    // pair is valid text: it creates a record once and replays it.
    [Fact]
    public void AStringWithALoneSurrogateIsAParseErrorAndWritesNothing()
    {
        McpHarness h = McpHarness.Create();
        Scenarios.Deployment(h);
        IMcpLibraryAdapter adapter = new PassThroughMcpAdapter(h.Server);
        string owner = "Bearer " + McpHarness.TokenOwner;
        string before = h.Store.Dump();

        // Escaped in the JSON text (a lone high, a lone low, a reversed pair, a high at the end after a whole pair), and
        // one raw lone surrogate in the body text itself.
        string[] broken = { "\\uD800", "run-\\uDE00", "\\uDE00\\uD83D", "\\uD83D\\uDE00-\\uD83D", "raw-\uD800" };
        foreach (string key in broken)
        {
            AssertParseError(adapter.Handle(new McpHttpRequest(ToolCall("save_intake_draft", "{\"title\":\"Broken\",\"need\":\"A need\",\"clientRequestId\":\"" + key + "\"}"), owner)), key);
            AssertParseError(adapter.Handle(new McpHttpRequest(ToolCall("save_intake_draft", "{\"title\":\"Broken\",\"need\":\"A need\",\"validateOnly\":true,\"clientRequestId\":\"" + key + "\"}"), owner)), key);
            AssertParseError(adapter.Handle(new McpHttpRequest(ToolCall("record_deployment", Scenarios.DeploymentArguments(key).Replace("\"artifactVersion\":\"1.0.0\"", "\"artifactVersion\":\"7.0.0\"", System.StringComparison.Ordinal)), owner)), key);
        }

        // The same refusal for a lone surrogate in the method and in a property name of the arguments.
        AssertParseError(adapter.Handle(new McpHttpRequest("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\\uD800\",\"params\":{\"name\":\"whoami\",\"arguments\":{}}}", owner)), "\\uD800");
        AssertParseError(adapter.Handle(new McpHttpRequest(ToolCall("save_intake_draft", "{\"title\":\"Broken\",\"need\":\"A need\",\"clientRequestId\\uDC00\":\"req-1\"}"), owner)), "\\uDC00");
        Assert.Equal(before, h.Store.Dump());

        // A whole pair is valid text: the intake draft is created once and replayed, and so is the deployment record.
        string intake = "{\"title\":\"Pair\",\"need\":\"A need\",\"clientRequestId\":\"req-\\uD83D\\uDE00\"}";
        JsonTreeNode first = Envelope(adapter.Handle(new McpHttpRequest(ToolCall("save_intake_draft", intake), owner)));
        int intakes = h.Store.Rows("intake-request").Count;
        JsonTreeNode again = Envelope(adapter.Handle(new McpHttpRequest(ToolCall("save_intake_draft", intake), owner)));
        Assert.Equal(true, Js.Flag(McpHarness.Data(first), "created"));
        Assert.Equal(false, Js.Flag(McpHarness.Data(again), "created"));
        Assert.Equal(McpHarness.Text(McpHarness.Data(first), "recordId"), McpHarness.Text(McpHarness.Data(again), "recordId"));
        Assert.Equal(intakes, h.Store.Rows("intake-request").Count);

        string report = Scenarios.DeploymentArguments("run-\\uD83D\\uDE00").Replace("\"artifactVersion\":\"1.0.0\"", "\"artifactVersion\":\"7.0.0\"", System.StringComparison.Ordinal);
        JsonTreeNode deployed = Envelope(adapter.Handle(new McpHttpRequest(ToolCall("record_deployment", report), owner)));
        int records = h.Store.Rows("deployment-record").Count;
        JsonTreeNode replayed = Envelope(adapter.Handle(new McpHttpRequest(ToolCall("record_deployment", report), owner)));
        Assert.Equal(true, Js.Flag(McpHarness.Data(deployed), "created"));
        Assert.Equal(false, Js.Flag(McpHarness.Data(replayed), "created"));
        Assert.Equal(McpHarness.Text(McpHarness.Data(deployed), "deploymentRecordId"), McpHarness.Text(McpHarness.Data(replayed), "deploymentRecordId"));
        Assert.Equal(records, h.Store.Rows("deployment-record").Count);
    }

    private static string ToolCall(string tool, string argumentsJson)
    {
        return "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}}";
    }

    private static void AssertParseError(McpHttpResponse response, string sent)
    {
        Assert.Equal(400, response.Status);
        Assert.DoesNotContain(sent, response.Body!, System.StringComparison.Ordinal);
        JsonTreeNode body = Js.Parse(response.Body!);
        Assert.Equal(JsonTreeKind.Null, Js.Member(body, "id")!.Kind);
        JsonTreeNode error = Js.Member(body, "error")!;
        Assert.Equal(JsonRpcCodes.ParseError, Js.Number(error, "code"));
        Assert.Equal(PassThroughMcpAdapter.ParseErrorMessage, Js.Text(error, "message"));
        Assert.Equal("The body is not JSON text this server reads: send one JSON-RPC message as UTF-8 JSON, with every string valid Unicode text.", Js.Text(error, "message"));
    }

    private static JsonTreeNode Envelope(McpHttpResponse response)
    {
        Assert.Equal(200, response.Status);
        JsonTreeNode envelope = Js.Member(Js.Member(Js.Parse(response.Body!), "result"), "structuredContent")!;
        Assert.True(Js.Flag(envelope, "ok") == true, Js.Write(envelope));
        return envelope;
    }
}

// The custom API names of the Dataverse binding (document 24, section 9.1), for the Dataverse backend.
public sealed class CustomApiBindingTests
{
    [Fact]
    public void ToolNamesMapToPrefixedPascalCaseCustomApis()
    {
        Assert.Equal("<prefix>_GetDependencyImpact", Product.Mcp.Core.Backend.CustomApiBinding.ApiName("<prefix>", "get_dependency_impact"));
        Assert.Equal("<prefix>_Whoami", Product.Mcp.Core.Backend.CustomApiBinding.ApiName("<prefix>", "whoami"));
        Assert.Equal("action", Product.Mcp.Core.Backend.CustomApiBinding.Binding(isWrite: true));
        Assert.Equal("function", Product.Mcp.Core.Backend.CustomApiBinding.Binding(isWrite: false));
    }
}
