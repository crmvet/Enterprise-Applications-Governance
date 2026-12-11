using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Product.Azure.Host;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;

namespace Product.Azure.Tests;

// One claimed notice, as the notice claims route returned it.
internal sealed class NoticeItem
{
    public NoticeItem(JsonNode json)
    {
        Json = json;
    }

    public JsonNode Json { get; }

    public string AuditEntryId => Json["auditEntryId"]!.GetValue<string>();

    public string ClaimId => Json["claimId"]!.GetValue<string>();

    public string Channel => Json["channel"]!.GetValue<string>();

    public string Subject => Json["subject"]!.GetValue<string>();

    public IReadOnlyList<string> PrincipalIds => Json["recipients"]!["principalIds"]!.AsArray().Select(p => p!.GetValue<string>()).ToList();

    public IReadOnlyList<string> GroupIds => Json["recipients"]!["groupIds"]!.AsArray().Select(p => p!.GetValue<string>()).ToList();
}

// Plays the approval runner's notice flow (flows/approval-runner/workflows/deliver-notices.json) over HTTP with the runner
// persona's app-only identity, or with the request setup a test gives: claim notices, report one as sent, give one back.
internal sealed class FakeNoticeRunner
{
    public const string ClaimsPath = "/engine/v1/notice-runner/claims";

    private readonly ProductTestHost _host;
    private readonly Persona? _persona;
    private readonly Action<HttpRequestMessage>? _setup;

    public FakeNoticeRunner(ProductTestHost host, Persona? persona = null, Action<HttpRequestMessage>? setup = null)
    {
        _host = host;
        _persona = setup == null ? persona ?? Personas.Runner : persona;
        _setup = setup;
    }

    public static string SentPath(string id)
    {
        return "/engine/v1/notice-runner/items/" + id + "/sent";
    }

    public static string ReleasePath(string id)
    {
        return "/engine/v1/notice-runner/items/" + id + "/release";
    }

    public Task<HttpCall> ClaimCall(string body = "{}")
    {
        return Post(ClaimsPath, body);
    }

    public async Task<(IReadOnlyList<NoticeItem> Items, JsonNode Data)> Claim(int? max = null, int? leaseSeconds = null)
    {
        var body = new JsonObject();
        if (max.HasValue)
        {
            body["max"] = max.Value;
        }

        if (leaseSeconds.HasValue)
        {
            body["leaseSeconds"] = leaseSeconds.Value;
        }

        HttpCall call = await ClaimCall(body.ToJsonString());
        if (call.Status != 200)
        {
            throw new InvalidOperationException("The notice claim answered " + call + "\n" + _host.Logs);
        }

        JsonNode data = call.Json!["data"]!;
        return (data["items"]!.AsArray().Select(i => new NoticeItem(i!)).ToList(), data);
    }

    // The message went out: the flow's message reference is its run name and the notice's Audit Entry ID.
    public Task<HttpCall> Sent(NoticeItem item, string? claimId = null, string? messageRef = null)
    {
        var body = new JsonObject
        {
            ["claimId"] = claimId ?? item.ClaimId,
            ["messageRef"] = messageRef ?? "run-0001:" + item.AuditEntryId,
            ["runnerRunUrl"] = RunUrl,
        };
        return Post(SentPath(item.AuditEntryId), body.ToJsonString());
    }

    public Task<HttpCall> Release(NoticeItem item, string reason = "send-failed", string? claimId = null)
    {
        var body = new JsonObject { ["claimId"] = claimId ?? item.ClaimId, ["reason"] = reason };
        return Post(ReleasePath(item.AuditEntryId), body.ToJsonString());
    }

    public const string RunUrl = "https://make.powerautomate.example/environments/approvals/flows/deliver-notices/runs/run-0001";

    private Task<HttpCall> Post(string path, string body)
    {
        return _setup == null ? _host.Post(path, _persona!, body) : _host.Send(HttpMethod.Post, path, _persona, body, _setup);
    }
}

// A notice Audit Entry written straight to the store, in one engine-style commit, as the due-state refresh writes it
// (EngineRuntime.DueStates, NoticeJson): it stands in for a refresh that recorded the notice, so a test can name the
// people, roles and subject it wants. The commit hook opens its notice outbox row in the same transaction.
internal static class NoticeSeed
{
    public static string Record(
        ProductTestHost host,
        string entity,
        string rowId,
        string subjectKind,
        string? businessApplicationId,
        DateTime occurredOnUtc,
        string notice = "remind",
        string channelKey = "teams",
        string? dueOn = null,
        string[]? principalIds = null,
        string[]? roleKeys = null,
        string? ownerRoleKey = null,
        bool toDeputies = false,
        bool escalated = false,
        string operation = "reminder-sent")
    {
        var to = new JsonObject
        {
            ["principalIds"] = new JsonArray((principalIds ?? Array.Empty<string>()).Select(p => (JsonNode)JsonValue.Create(p)!).ToArray()),
            ["roleKeys"] = new JsonArray((roleKeys ?? Array.Empty<string>()).Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
            ["ownerRoleKey"] = ownerRoleKey,
            ["toDeputies"] = toDeputies,
        };
        var changed = new JsonObject
        {
            ["notice"] = notice,
            ["subjectKind"] = subjectKind,
            ["entity"] = entity,
            ["rowId"] = rowId,
            ["businessApplicationId"] = businessApplicationId,
            ["escalated"] = escalated,
            ["channelKey"] = channelKey,
            ["dueOn"] = dueOn,
            ["to"] = to,
            ["trigger"] = "timer",
        };
        var columns = new JsonObject
        {
            ["entityName"] = entity,
            ["rowId"] = rowId,
            ["operation"] = operation,
            ["changedValuesJson"] = changed,
            ["actor"] = "engine",
            ["actorKind"] = "engine",
            ["occurredOn"] = occurredOnUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["correlationId"] = "notice-seed",
            ["requestKey"] = "due-state|test|" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
        };
        string id = Guid.NewGuid().ToString("D");
        using IStoreTransaction tx = host.Get<IRecordStore>().Begin();
        tx.Create("audit-entry", id, null, CanonicalJson.Parse(columns.ToJsonString()));
        tx.Commit();
        return id;
    }

    // A due review of an application, seeded as an earlier engine write left it.
    public static string Review(ProductTestHost host, string application, string recordNumber, string dueOn)
    {
        return host.Get<IStoreSeeder>().Seed("review", CanonicalJson.Parse("{\"businessApplication\":\"" + application + "\",\"reviewType\":\"access-check\",\"status\":\"review-due\",\"statusMeaning\":\"due\","
            + "\"trigger\":\"cadence\",\"dueOn\":\"" + dueOn + "\",\"recordNumber\":\"" + recordNumber + "\"}"));
    }
}
