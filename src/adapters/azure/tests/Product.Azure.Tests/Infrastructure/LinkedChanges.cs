using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Product.Azure.Stores;
using Product.Engine.Core.Canonical;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Azure.Tests;

// Linked change mode on the HTTP host (document 23, P03 linked mode; document 25, OP-14 and B25-26): one portfolio keeps
// its own change tool while Field operations stays built in. Version 1 narrows the change management mode to linked for
// that portfolio (the most specific mode row wins, V38), and the change tool's step holds the authorization reporter role
// through a Workload Grant (C42). The portfolio, its application, its owners and two Principal References are test setup
// rows, as an import would write them. Every name and ID is fictional.
internal static class LinkedChanges
{
    public const string CustomerServices = "00000000-0000-4000-8000-000000000506";
    public const string CaseDesk = "00000000-0000-4000-8000-000000000519";

    public const string ChangeNumber = "CHG0042";
    public const string ChangeUrl = "https://itsm.example.org/change/CHG0042";

    // The change tool's grant, after the demo binding's own.
    public const string BindingOperations = "[{\"op\":\"upsert\",\"entity\":\"workload-grant\",\"key\":\"change-tool\",\"values\":{\"label\":\"change-tool\",\"principalObjectId\":\""
        + Personas.ChangeToolId + "\",\"workloadRoleKey\":\"authorization-reporter\",\"reason\":\"The change tool's step reports the authorization of a change in linked mode.\","
        + "\"usesFederatedCredential\":true,\"bindingDetail\":\"App role assignment change-tool\",\"expiresOn\":\"2027-06-30\"}}]";

    // The narrowing row, after the demo binding's own draft operations.
    public const string DraftOperations = "[{\"op\":\"upsert\",\"entity\":\"setting\",\"key\":\"change-management-mode-customer-services\",\"values\":{\"label\":\"Customer services keeps its own change tool\","
        + "\"valueType\":\"contract:change-management-mode\",\"value\":\"linked\",\"narrowsSettingKey\":\"change-management-mode\",\"portfolioId\":\"" + CustomerServices + "\"}}]";

    public static HostSettings Settings()
    {
        return new HostSettings { BindingOperations = BindingOperations, AddedDraftOperations = DraftOperations };
    }

    // The linked portfolio's rows: the portfolio, the case desk application (Nadia its business owner, Priya its
    // technical owner), and the Principal References that name Hugo and the change tool's step.
    public static void Seed(ProductTestHost host)
    {
        IStoreSeeder seeder = host.Get<IStoreSeeder>();
        seeder.Seed("portfolio", CanonicalJson.Parse("{\"name\":\"Customer services\",\"level\":\"department\",\"isActive\":true}"), id: CustomerServices);
        seeder.Seed("business-application", CanonicalJson.Parse("{\"name\":\"Case Desk\",\"recordNumber\":\"APP-0119\",\"purpose\":\"Track customer cases\",\"applicationKind\":\"power-platform-app\","
            + "\"portfolio\":\"" + CustomerServices + "\",\"status\":\"app-registered\",\"statusMeaning\":\"registered\",\"tier\":\"tier-1\",\"lifecycleStage\":\"operate\","
            + "\"stageSince\":\"2026-03-01T00:00:00Z\",\"configurationSetVersion\":1}"), id: CaseDesk);
        seeder.Seed("owner-assignment", CanonicalJson.Parse("{\"businessApplication\":\"" + CaseDesk + "\",\"ownerRole\":\"business-owner\",\"principal\":\"" + Personas.NadiaId + "\",\"isDeputy\":false,\"startOn\":\"2026-03-01\"}"));
        seeder.Seed("owner-assignment", CanonicalJson.Parse("{\"businessApplication\":\"" + CaseDesk + "\",\"ownerRole\":\"technical-owner\",\"principal\":\"" + Personas.PriyaId + "\",\"isDeputy\":false,\"startOn\":\"2026-03-01\"}"));
        seeder.Seed("principal-reference", CanonicalJson.Parse("{\"principalKind\":\"user\",\"entraObjectId\":\"" + Personas.HugoId + "\",\"displayLabel\":\"Hugo Brandvold\",\"isErased\":false}"), id: "00000000-0000-4000-8000-000000000723");
        seeder.Seed("principal-reference", CanonicalJson.Parse("{\"principalKind\":\"service-principal\",\"entraObjectId\":\"" + Personas.ChangeToolId + "\",\"displayLabel\":\"Change tool step\",\"isErased\":false}"), id: "00000000-0000-4000-8000-000000000724");
    }

    // A normal change to the case desk with the change tool's number and link, as Priya drafts it on the change page.
    public static string ChangeArguments(string application = CaseDesk, bool withNumber = true)
    {
        return "{\"title\":\"Route urgent cases first\",\"businessApplicationId\":\"" + application + "\",\"changeTypeKey\":\"normal\",\"description\":\"Adds a priority queue for urgent cases.\","
            + "\"windowStart\":\"2026-11-24T06:00:00Z\",\"windowEnd\":\"2026-11-24T10:00:00Z\",\"plannedTargetId\":\"" + Personas.FieldOpsProd + "\""
            + (withNumber ? ",\"externalChangeNumber\":\"" + ChangeNumber + "\",\"externalChangeUrl\":\"" + ChangeUrl + "\"" : string.Empty) + "}";
    }

    // Priya drafts the linked change on the web app and submits it: nobody is asked, because the change tool authorizes
    // it. Returns the change's ID.
    public static async Task<string> SubmittedChange(ProductTestHost host)
    {
        HttpCall draft = await host.Post("/api/save_change_request_draft", Personas.PriyaWeb, ChangeArguments());
        Assert.True(draft.Status == 200 && draft.Json!["ok"]!.GetValue<bool>(), draft.ToString());
        Assert.Equal("linked", draft.Json!["data"]!["mode"]!.GetValue<string>());
        string change = draft.Json["data"]!["recordId"]!.GetValue<string>();
        HttpCall submitted = await host.Post("/api/submit_record", Personas.PriyaWeb, "{\"subjectKind\":\"change-request\",\"subjectId\":\"" + change + "\"}");
        Assert.True(submitted.Status == 200 && submitted.Json!["ok"]!.GetValue<bool>(), submitted.ToString());
        Assert.Equal("Submitted. Nobody is asked here: the change tool authorizes this change.", submitted.Json!["summary"]!.GetValue<string>());
        Assert.Empty(host.Get<IRecordStore>().Query(RowQuery.For("decision").Where("subjectChangeRequest", change)));
        return change;
    }

    // The change tool's report as its step sends it to the record endpoint.
    public static string Report(string change, string key, string state = "authorized", string reportedOn = "2026-11-23T08:50:00Z", string? number = ChangeNumber, string extra = "")
    {
        return "{\"idempotencyKey\":\"" + key + "\",\"changeRequestId\":\"" + change + "\",\"state\":\"" + state + "\",\"evidenceUrl\":\"" + ChangeUrl + "\""
            + (number == null ? string.Empty : ",\"externalChangeNumber\":\"" + number + "\"") + ",\"reportedOn\":\"" + reportedOn + "\"" + extra + "}";
    }

    // A person's attestation on the change page (record_change_authorization on the person entry).
    public static string Attestation(string change, string key, string state = "authorized")
    {
        return "{\"changeRequestId\":\"" + change + "\",\"state\":\"" + state + "\",\"evidenceUrl\":\"" + ChangeUrl + "\",\"externalChangeNumber\":\"" + ChangeNumber
            + "\",\"idempotencyKey\":\"" + key + "\",\"note\":\"Authorized by the change board in the change tool.\"}";
    }

    // The change page's linked authorization block, as a person reads it.
    public static async Task<JsonNode> Linked(ProductTestHost host, Persona persona, string change)
    {
        HttpCall page = await host.Post("/api/get_change_request", persona, "{\"changeRequestId\":\"" + change + "\"}");
        Assert.True(page.Status == 200, page.ToString());
        return page.Json!["data"]!["authorization"]!;
    }

    // The authorization facts stored on the change.
    public static int Facts(ProductTestHost host, string change)
    {
        return host.Get<IRecordStore>().Query(RowQuery.For("evidence-link").Where("subjectChangeRequest", change)).Count(l => l.Text("linkKind") == "itsm-authorization");
    }
}
