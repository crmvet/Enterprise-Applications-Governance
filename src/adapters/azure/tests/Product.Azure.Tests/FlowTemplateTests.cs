using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Product.Azure.Host;
using Xunit;

namespace Product.Azure.Tests;

// The approval runner's flow template (src/adapters/azure/flows): the manifest and the three workflows parse; every HTTP
// action calls only the runner's routes (approval and notice) and the approval outcome route on the configured host;
// credentials come only
// from environment variables (the certificate and its password from Key Vault-backed secrets, read with secure inputs
// and outputs); no secret, tenant or client ID is written in a file; and each request body carries exactly the members
// its route takes. Nothing here imports or runs a flow.
public sealed class FlowTemplateTests
{
    private const string BaseUrl = "@{parameters('Approval API base URL ({{prefix}}_ApiBaseUrl)')}";

    private static readonly string[] Routes =
    {
        "/engine/v1/approval-runner/claims",
        "/engine/v1/approval-runner/items/{id}/sent",
        "/engine/v1/approval-runner/items/{id}/release",
        "/engine/v1/approval-records/{id}/outcome",
        "/engine/v1/notice-runner/claims",
        "/engine/v1/notice-runner/items/{id}/sent",
        "/engine/v1/notice-runner/items/{id}/release",
    };

    private static readonly string[] AllowedUrls =
    {
        "https://schema.management.azure.com/providers/Microsoft.Logic/schemas/2016-06-01/workflowdefinition.json#",
        "https://login.microsoftonline.com",
        "https://make.powerautomate.com/environments/",
    };

    private static string Folder => Path.Combine(TestPaths.Adapter, "flows");

    private static JsonObject Manifest => (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "approval-runner", "solution.json")))!;

    [Fact]
    public void TheManifestAndEveryWorkflowParseAndNothingGeneratedIsCommitted()
    {
        JsonObject manifest = Manifest;
        string[] files = manifest["workflows"]!.AsArray().Select(w => w!["file"]!.GetValue<string>()).ToArray();
        Assert.Equal(new[] { "workflows/pull-approval-requests.json", "workflows/send-card-and-wait.json", "workflows/deliver-notices.json" }, files);
        foreach (string file in files)
        {
            JsonNode workflow = JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, "approval-runner", file)))!;
            Assert.Equal("1.0.0.0", workflow["schemaVersion"]!.GetValue<string>());
            Assert.NotNull(workflow["properties"]!["definition"]!["actions"]);
        }

        Assert.Single(manifest["workflows"]!.AsArray(), w => w!["kind"]!.GetValue<string>() == "child");
        Assert.True(File.Exists(Path.Combine(Folder, "build-solution.mjs")));
        Assert.True(File.Exists(Path.Combine(Folder, "README.md")));
        string[] generated = Directory.GetFiles(Folder, "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(generated);
    }

    [Fact]
    public void EveryHttpActionCallsOnlyTheRunnerAndOutcomeRoutesOnTheConfiguredHost()
    {
        Assert.Equal(new[] { ApprovalRunnerRegistration.ClaimsRoute, ApprovalRunnerRegistration.SentRoute, ApprovalRunnerRegistration.ReleaseRoute }, Routes.Take(3));
        Assert.Equal(new[] { ApprovalRunnerRegistration.NoticeClaimsRoute, ApprovalRunnerRegistration.NoticeSentRoute, ApprovalRunnerRegistration.NoticeReleaseRoute }, Routes.Skip(4));
        int calls = 0;
        foreach ((string file, string name, JsonObject action) in HttpActions())
        {
            calls++;
            JsonObject inputs = action["inputs"]!.AsObject();
            Assert.Equal("POST", inputs["method"]!.GetValue<string>());
            string uri = inputs["uri"]!.GetValue<string>();
            Assert.True(uri.StartsWith(BaseUrl, StringComparison.Ordinal), file + " " + name + " calls " + uri);
            string path = Regex.Replace(uri.Substring(BaseUrl.Length), @"@\{[^}]*\}", "{id}");
            Assert.True(Routes.Contains(path), file + " " + name + " calls " + path);
            Assert.Equal("application/json", inputs["headers"]!["Content-Type"]!.GetValue<string>());
        }

        // Nine in the approval flows, four in the notice flow (wave 10, W10-03).
        Assert.Equal(13, calls);
    }

    [Fact]
    public void CredentialsComeOnlyFromEnvironmentVariablesAndNoSecretIsWritten()
    {
        JsonObject manifest = Manifest;
        var strings = manifest["environmentVariables"]!.AsArray().Where(v => v!["type"]!.GetValue<string>() == "string").Select(v => v!["schemaName"]!.GetValue<string>()).ToList();
        var secrets = manifest["environmentVariables"]!.AsArray().Where(v => v!["type"]!.GetValue<string>() == "secret").Select(v => v!["schemaName"]!.GetValue<string>()).ToList();
        Assert.Equal(new[] { "{{prefix}}_RunnerCertificate", "{{prefix}}_RunnerCertificatePassword" }, secrets);

        foreach ((string file, JsonObject definition) in Definitions())
        {
            Dictionary<string, JsonObject> actions = AllActions(definition).ToDictionary(a => a.Name, a => a.Action);

            // The secrets: read only with the Dataverse action Microsoft documents, from a declared secret variable, with
            // secure inputs and outputs.
            foreach (string reader in new[] { "Get_runner_certificate", "Get_certificate_password" })
            {
                JsonObject action = actions[reader];
                Assert.Equal("PerformUnboundAction", action["inputs"]!["host"]!["operationId"]!.GetValue<string>());
                Assert.Equal("RetrieveEnvironmentVariableSecretValue", action["inputs"]!["parameters"]!["actionName"]!.GetValue<string>());
                Assert.Contains(action["inputs"]!["parameters"]!["item/EnvironmentVariableName"]!.GetValue<string>(), secrets);
                Assert.Equal(new[] { "inputs", "outputs" }, Secure(action));
            }

            foreach ((string _, string name, JsonObject action) in HttpActions().Where(h => h.File == file))
            {
                JsonObject auth = action["inputs"]!["authentication"]!.AsObject();
                Assert.Equal("ActiveDirectoryOAuth", auth["type"]!.GetValue<string>());
                Assert.Equal(new[] { "audience", "authority", "clientId", "password", "pfx", "tenant", "type" }, auth.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
                foreach (string member in new[] { "tenant", "audience", "clientId" })
                {
                    Match parameter = Regex.Match(auth[member]!.GetValue<string>(), @"^@parameters\('(?<name>[^']* \((?<schema>[^)]+)\))'\)$");
                    Assert.True(parameter.Success, name + " " + member);
                    Assert.Contains(parameter.Groups["schema"].Value, strings);
                    Assert.Equal(parameter.Groups["schema"].Value, definition["parameters"]![parameter.Groups["name"].Value]!["metadata"]!["schemaName"]!.GetValue<string>());
                }

                Assert.Equal("@body('Get_runner_certificate')?['EnvironmentVariableSecretValue']", auth["pfx"]!.GetValue<string>());
                Assert.Equal("@body('Get_certificate_password')?['EnvironmentVariableSecretValue']", auth["password"]!.GetValue<string>());
                Assert.Contains("inputs", Secure(action));
            }
        }

        // No secret, ID or foreign address in any file of the template.
        foreach (string path in Directory.GetFiles(Folder, "*.json", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(path);
            Assert.DoesNotMatch(new Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"), text);
            Assert.DoesNotMatch(new Regex("[A-Za-z0-9+/=]{80,}"), text);
            Assert.DoesNotContain("BEGIN", text, StringComparison.Ordinal);
            Assert.DoesNotMatch(new Regex("\"(secret|clientSecret|password)\"\\s*:\\s*\"[^@]"), text);
            Assert.DoesNotContain("client_secret", text, StringComparison.OrdinalIgnoreCase);
            if (!path.EndsWith("solution.json", StringComparison.Ordinal))
            {
                foreach (Match url in Regex.Matches(text, "https://[^\"' ,)]*"))
                {
                    Assert.True(AllowedUrls.Any(a => url.Value.StartsWith(a, StringComparison.Ordinal) && (a.EndsWith("/", StringComparison.Ordinal) || url.Value == a)), Path.GetFileName(path) + " names " + url.Value);
                }
            }
        }
    }

    [Fact]
    public void EachRequestBodyCarriesExactlyTheMembersItsRouteTakes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string file, string name, JsonObject action) in HttpActions())
        {
            string uri = action["inputs"]!["uri"]!.GetValue<string>();
            string[] members = action["inputs"]!["body"]!.AsObject().Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            if (uri.Contains("/notice-runner/", StringComparison.Ordinal))
            {
                if (uri.EndsWith("/claims", StringComparison.Ordinal))
                {
                    Assert.All(members, m => Assert.Contains(m, NoticeRunnerEndpoints.ClaimMembers));
                    seen.Add("notice claims");
                }
                else if (uri.EndsWith("/sent", StringComparison.Ordinal))
                {
                    Assert.Equal(NoticeRunnerEndpoints.SentMembers.OrderBy(m => m, StringComparer.Ordinal), members);
                    seen.Add("notice sent");
                }
                else
                {
                    Assert.EndsWith("/release", uri, StringComparison.Ordinal);
                    Assert.Equal(NoticeRunnerEndpoints.ReleaseMembers.OrderBy(m => m, StringComparer.Ordinal), members);
                    Assert.Contains(action["inputs"]!["body"]!["reason"]!.GetValue<string>(), NoticeRunnerEndpoints.ReleaseReasons);
                    seen.Add("notice release");
                }
            }
            else if (uri.EndsWith("/claims", StringComparison.Ordinal))
            {
                Assert.All(members, m => Assert.Contains(m, ApprovalRunnerEndpoints.ClaimMembers));
                seen.Add("claims");
            }
            else if (uri.EndsWith("/sent", StringComparison.Ordinal))
            {
                Assert.Equal(ApprovalRunnerEndpoints.SentMembers.OrderBy(m => m, StringComparer.Ordinal), members);
                seen.Add("sent");
            }
            else if (uri.EndsWith("/release", StringComparison.Ordinal))
            {
                Assert.Equal(ApprovalRunnerEndpoints.ReleaseMembers.OrderBy(m => m, StringComparer.Ordinal), members);
                Assert.Contains(action["inputs"]!["body"]!["reason"]!.GetValue<string>(), ApprovalRunnerEndpoints.ReleaseReasons);
                seen.Add("release");
            }
            else
            {
                Assert.Equal(ApprovalOutcomeEndpoint.AllowedMembers.OrderBy(m => m, StringComparer.Ordinal), members);
                string key = action["inputs"]!["headers"]![ApprovalOutcomeEndpoint.IdempotencyHeader]!.GetValue<string>();
                Assert.Equal("@{outputs('Item')?['approvalRecordId']}:@{outputs('First_response')?['responder']?['id']}:@{outputs('First_response')?['responseDate']}", key);
                Assert.Equal("@{outputs('First_response')?['responseDate']}", action["inputs"]!["body"]!["respondedOn"]!.GetValue<string>());
                Assert.Equal("@outputs('First_response')?['responder']?['id']", action["inputs"]!["body"]!["approver"]!.GetValue<string>());
                seen.Add("outcome");
            }
        }

        Assert.Equal(new[] { "claims", "notice claims", "notice release", "notice sent", "outcome", "release", "sent" }, seen.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void TheCardAsksOnlyTheResolvedUsersFirstToRespondWithoutReassignment()
    {
        JsonObject child = Definitions().Single(d => d.File.EndsWith("send-card-and-wait.json", StringComparison.Ordinal)).Definition;
        Dictionary<string, JsonObject> actions = AllActions(child).ToDictionary(a => a.Name, a => a.Action);
        JsonObject parameters = actions["Create_an_approval"]["inputs"]!["parameters"]!.AsObject();
        Assert.Equal("CreateAnApproval", actions["Create_an_approval"]["inputs"]!["host"]!["operationId"]!.GetValue<string>());
        Assert.Equal("Basic", parameters["approvalType"]!.GetValue<string>());
        Assert.False(parameters["ApprovalCreationInput/enableReassignment"]!.GetValue<bool>());
        Assert.Equal("@join(variables('AskedUsers'), ';')", parameters["ApprovalCreationInput/assignedTo"]!.GetValue<string>());
        Assert.Equal("@equals(item()?['@odata.type'], '#microsoft.graph.user')", actions["Keep_users_only"]["inputs"]!["where"]!.GetValue<string>());
        Assert.Equal("P27D", actions["Wait_for_an_approval"]["limit"]!["timeout"]!.GetValue<string>());

        // Every connector call uses a connection reference the solution declares.
        JsonObject manifest = Manifest;
        string[] declared = manifest["connectionReferences"]!.AsArray().Select(r => r!["logicalName"]!.GetValue<string>()).ToArray();
        foreach ((string file, JsonObject definition) in Definitions())
        {
            JsonObject workflow = (JsonObject)JsonNode.Parse(File.ReadAllText(file))!;
            JsonObject references = workflow["properties"]!["connectionReferences"]!.AsObject();
            foreach (KeyValuePair<string, JsonNode?> reference in references)
            {
                Assert.Equal("embedded", reference.Value!["runtimeSource"]!.GetValue<string>());
                Assert.Contains(reference.Value["connection"]!["connectionReferenceLogicalName"]!.GetValue<string>(), declared);
            }

            foreach ((string name, JsonObject action) in AllActions(definition).Where(a => a.Action["type"]!.GetValue<string>().StartsWith("OpenApiConnection", StringComparison.Ordinal)))
            {
                Assert.True(references.ContainsKey(action["inputs"]!["host"]!["connectionName"]!.GetValue<string>()), name);
            }

            string[] types = AllActions(definition).Select(a => a.Action["type"]!.GetValue<string>()).Distinct().ToArray();
            Assert.All(types, t => Assert.Contains(t, new[] { "OpenApiConnection", "OpenApiConnectionWebhook", "Http", "Workflow", "Foreach", "If", "Compose", "Select", "Query", "InitializeVariable", "SetVariable", "Response", "Terminate" }));
        }
    }

    // With step-up sign-in on, the claim says delivery link-only (D-38; document 26, B26-17): the child sends each person
    // an email with the decision page link, reports it as sent, and stops. It creates no approval and waits for nothing,
    // and the email body holds only fixed words and the product link.
    [Fact]
    public void ALinkOnlyItemGetsAnEmailWithTheDecisionPageLinkAndNoApproval()
    {
        JsonObject child = Definitions().Single(d => d.File.EndsWith("send-card-and-wait.json", StringComparison.Ordinal)).Definition;
        Dictionary<string, JsonObject> actions = AllActions(child).ToDictionary(a => a.Name, a => a.Action);
        JsonObject check = actions["Check_link_only"];
        Assert.Equal("If", check["type"]!.GetValue<string>());
        Assert.Equal("@equals(outputs('Item')?['delivery'], 'link-only')", check["expression"]!.GetValue<string>());
        Assert.Equal(ApprovalRequestCards.LinkOnlyDelivery, "link-only");
        string[] inside = AllActions(new JsonObject { ["actions"] = JsonNode.Parse(check["actions"]!.ToJsonString()) }).Select(a => a.Name).ToArray();
        Assert.Contains("Send_link_email", inside);
        Assert.Contains("Report_link_sent", inside);
        Assert.Contains("Stop_link_sent", inside);
        Assert.DoesNotContain(inside, n => n.Contains("approval", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("SendEmailV2", actions["Send_link_email"]["inputs"]!["host"]!["operationId"]!.GetValue<string>());
        string body = actions["Send_link_email"]["inputs"]!["parameters"]!["emailMessage/Body"]!.GetValue<string>();
        Assert.Equal(new[] { "@{outputs('Item')?['recordUrl']}" }, Regex.Matches(body, @"@\{[^}]*\}").Select(m => m.Value).ToArray());
        Assert.Equal("Check_link_only", Assert.Single(actions["Create_an_approval"]["runAfter"]!.AsObject()).Key);
    }

    // Power Automate refuses to turn on a flow whose action asks for a secure setting its type does not have (seen
    // 2026-12-10: "InvalidSecureDataConfiguration" on the Compose action Item). Compose, Parse JSON and Response have
    // only Secure Inputs, which also hides their outputs; the control and variable actions have neither. Source:
    // learn.microsoft.com/azure/logic-apps/set-up-security-permissions, "Access to workflow run history".
    [Fact]
    public void Every_secure_setting_is_one_the_action_type_supports()
    {
        string[] noSecureInputs = { "AppendToArrayVariable", "AppendToStringVariable", "DecrementVariable", "Foreach", "If", "IncrementVariable", "InitializeVariable", "Scope", "SetVariable", "Switch", "Terminate", "Until" };
        string[] noSecureOutputs = noSecureInputs.Concat(new[] { "Compose", "ParseJson", "Response", "Wait" }).ToArray();
        foreach ((string file, JsonObject definition) in Definitions())
        {
            foreach ((string name, JsonObject action) in AllActions(definition))
            {
                string type = action["type"]!.GetValue<string>();
                string[] secure = Secure(action);
                Assert.False(secure.Contains("inputs") && noSecureInputs.Contains(type), Path.GetFileName(file) + ": " + name + " (" + type + ") cannot secure its inputs");
                Assert.False(secure.Contains("outputs") && noSecureOutputs.Contains(type), Path.GetFileName(file) + ": " + name + " (" + type + ") cannot secure its outputs; Secure Inputs hides them");
            }
        }
    }

    // Power Automate refuses to turn on a flow with an action note over 256 characters (seen 2026-12-10:
    // "ActionDescriptionTooLong" on Check_link_only, 259).
    [Fact]
    public void Every_action_note_fits_the_256_character_limit()
    {
        foreach ((string file, JsonObject definition) in Definitions())
        {
            foreach ((string name, JsonObject action) in AllActions(definition))
            {
                int length = action["description"]?.GetValue<string>().Length ?? 0;
                Assert.True(length <= 256, Path.GetFileName(file) + ": the note on " + name + " has " + length + " characters; the limit is 256");
            }
        }
    }

    // Wave 10 (W10-03; claim C-094): the notice flow runs every five minutes, signs in with the runner's certificate as
    // the other flows do, claims notices from the notice routes and, for each, finds the addresses of the people and the
    // members of the groups the product names, gives the notice back when nobody has an address, sends it by the channel
    // the product gives (an Outlook email to every address, or a Teams chat message from the Flow bot to each person),
    // then reports it as sent with the run's link, or gives it back when the message failed. The solution declares its
    // Teams connection reference, and the flow names no route outside the product's.
    [Fact]
    public void TheNoticeFlowClaimsSendsByChannelAndReportsEachNotice()
    {
        (string file, JsonObject flow) = Definitions().Single(d => d.File.EndsWith("deliver-notices.json", StringComparison.Ordinal));
        Assert.DoesNotContain("send", Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
        JsonObject trigger = flow["triggers"]!["Every_five_minutes"]!.AsObject();
        Assert.Equal("Recurrence", trigger["type"]!.GetValue<string>());
        Assert.Equal("Minute", trigger["recurrence"]!["frequency"]!.GetValue<string>());
        Assert.Equal(5, trigger["recurrence"]!["interval"]!.GetValue<int>());

        // The three notice routes, and no approval route.
        string[] paths = HttpActions().Where(h => h.File == file)
            .Select(h => Regex.Replace(h.Action["inputs"]!["uri"]!.GetValue<string>().Substring(BaseUrl.Length), @"@\{[^}]*\}", "{id}"))
            .Distinct().OrderBy(p => p, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { ApprovalRunnerRegistration.NoticeClaimsRoute, ApprovalRunnerRegistration.NoticeReleaseRoute, ApprovalRunnerRegistration.NoticeSentRoute }, paths);

        Dictionary<string, JsonObject> actions = AllActions(flow).ToDictionary(a => a.Name, a => a.Action);
        Assert.Equal("@body('Claim_notices')?['data']?['items']", actions["For_each_notice"]["foreach"]!.GetValue<string>());
        Assert.Equal(1, actions["For_each_notice"]["runtimeConfiguration"]!["concurrency"]!["repetitions"]!.GetValue<int>());
        Assert.Equal("@items('For_each_notice')?['recipients']?['principalIds']", actions["For_each_person"]["foreach"]!.GetValue<string>());
        Assert.Equal("@items('For_each_notice')?['recipients']?['groupIds']", actions["For_each_group"]["foreach"]!.GetValue<string>());
        Assert.Equal("UserProfile_V2", actions["Get_person"]["inputs"]!["host"]!["operationId"]!.GetValue<string>());
        Assert.Equal("ListGroupMembers", actions["List_group_members"]["inputs"]!["host"]!["operationId"]!.GetValue<string>());
        Assert.Equal("@equals(item()?['@odata.type'], '#microsoft.graph.user')", actions["Keep_users_only"]["inputs"]!["where"]!.GetValue<string>());

        // No address: the notice goes back with no-address and nothing is sent.
        string[] whenNone = AllActions(new JsonObject { ["actions"] = JsonNode.Parse(actions["Check_an_address"]["actions"]!.ToJsonString()) }).Select(a => a.Name).ToArray();
        Assert.Equal(new[] { "Release_no_address" }, whenNone);
        Assert.Equal("no-address", actions["Release_no_address"]["inputs"]!["body"]!["reason"]!.GetValue<string>());

        // The channel: an Outlook email (Send an email (V2)) to every address, else a Teams chat message from the Flow bot
        // to each user principal name, both with the product's HTML body.
        Assert.Equal("@equals(items('For_each_notice')?['channel'], 'outlook')", actions["Check_channel"]["expression"]!.GetValue<string>());
        Assert.Equal("outlook", NoticeMessages.OutlookChannel);
        JsonObject email = actions["Email_the_notice"]["inputs"]!.AsObject();
        Assert.Equal("SendEmailV2", email["host"]!["operationId"]!.GetValue<string>());
        Assert.Equal("shared_office365", email["host"]!["connectionName"]!.GetValue<string>());
        Assert.Equal("@join(body('Keep_addresses'), ';')", email["parameters"]!["emailMessage/To"]!.GetValue<string>());
        Assert.Equal("@items('For_each_notice')?['subject']", email["parameters"]!["emailMessage/Subject"]!.GetValue<string>());
        Assert.Equal("@items('For_each_notice')?['bodyHtml']", email["parameters"]!["emailMessage/Body"]!.GetValue<string>());
        JsonObject teams = actions["Post_the_notice"]["inputs"]!.AsObject();
        Assert.Equal("PostMessageToConversation", teams["host"]!["operationId"]!.GetValue<string>());
        Assert.Equal("shared_teams", teams["host"]!["connectionName"]!.GetValue<string>());
        Assert.Equal("Flow bot", teams["parameters"]!["poster"]!.GetValue<string>());
        Assert.Equal("Chat with Flow bot", teams["parameters"]!["location"]!.GetValue<string>());
        Assert.Equal("@items('For_each_user_name')", teams["parameters"]!["body/recipient"]!.GetValue<string>());
        Assert.Equal("@body('Keep_user_names')", actions["For_each_user_name"]["foreach"]!.GetValue<string>());
        Assert.Equal("@items('For_each_notice')?['bodyHtml']", teams["parameters"]!["body/messageBody"]!.GetValue<string>());

        // Sent after the channel succeeded, with the run's name and the notice as the message reference and the run's
        // link; given back with send-failed when it failed or timed out.
        Assert.Equal(new[] { "Succeeded" }, actions["Report_notice_sent"]["runAfter"]!["Check_channel"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal("@concat(workflow()?['run']?['name'], ':', items('For_each_notice')?['auditEntryId'])", actions["Report_notice_sent"]["inputs"]!["body"]!["messageRef"]!.GetValue<string>());
        Assert.Equal("@outputs('Run_link')", actions["Report_notice_sent"]["inputs"]!["body"]!["runnerRunUrl"]!.GetValue<string>());
        Assert.Equal(new[] { "Failed", "TimedOut" }, actions["Release_send_failed"]["runAfter"]!["Check_channel"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Equal("send-failed", actions["Release_send_failed"]["inputs"]!["body"]!["reason"]!.GetValue<string>());
        Assert.Equal(new[] { "inputs", "outputs" }, Secure(actions["Claim_notices"]));

        // The solution declares the Teams connection reference (with the prefix) and the flow as automated, not child.
        JsonObject manifest = Manifest;
        Assert.Contains(manifest["connectionReferences"]!.AsArray(), r => r!["logicalName"]!.GetValue<string>() == "{{prefix}}_RunnerTeams"
            && r["connectorId"]!.GetValue<string>() == "/providers/Microsoft.PowerApps/apis/shared_teams");
        JsonNode workflow = manifest["workflows"]!.AsArray().Single(w => w!["key"]!.GetValue<string>() == "deliver-notices")!;
        Assert.Equal("Approval runner: deliver notices", workflow["displayName"]!.GetValue<string>());
        Assert.Equal("automated", workflow["kind"]!.GetValue<string>());
        JsonObject references = ((JsonObject)JsonNode.Parse(File.ReadAllText(file))!)["properties"]!["connectionReferences"]!.AsObject();
        Assert.Equal("{{prefix}}_RunnerTeams", references["shared_teams"]!["connection"]!["connectionReferenceLogicalName"]!.GetValue<string>());
    }

    // ---- Reading the workflows ----

    private static IEnumerable<(string File, JsonObject Definition)> Definitions()
    {
        foreach (string file in Directory.GetFiles(Path.Combine(Folder, "approval-runner", "workflows"), "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return (file, JsonNode.Parse(File.ReadAllText(file))!["properties"]!["definition"]!.AsObject());
        }
    }

    private static IEnumerable<(string File, string Name, JsonObject Action)> HttpActions()
    {
        foreach ((string file, JsonObject definition) in Definitions())
        {
            foreach ((string name, JsonObject action) in AllActions(definition).Where(a => a.Action["type"]!.GetValue<string>() == "Http"))
            {
                yield return (file, name, action);
            }
        }
    }

    // Every action, also inside loops and conditions.
    private static IEnumerable<(string Name, JsonObject Action)> AllActions(JsonObject definition)
    {
        var stack = new Stack<JsonObject>();
        stack.Push(definition["actions"]!.AsObject());
        while (stack.Count > 0)
        {
            foreach (KeyValuePair<string, JsonNode?> entry in stack.Pop())
            {
                JsonObject action = entry.Value!.AsObject();
                yield return (entry.Key, action);
                if (action["actions"] is JsonObject inner)
                {
                    stack.Push(inner);
                }

                if (action["else"]?["actions"] is JsonObject otherwise)
                {
                    stack.Push(otherwise);
                }
            }
        }
    }

    private static string[] Secure(JsonObject action)
    {
        return action["runtimeConfiguration"]?["secureData"]?["properties"]?.AsArray().Select(p => p!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
    }
}
