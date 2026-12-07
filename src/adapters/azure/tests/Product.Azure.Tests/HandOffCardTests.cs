using Product.Azure.Host;
using Product.Engine.Testing.InMemory;
using Xunit;

namespace Product.Azure.Tests;

// Wave 9 (W9-03-8): the approval runner follows a hand-off as it follows a move. A request handed off (Reassigned From)
// points the card and the outcome route to the request to answer now, through a later move too.
public sealed class HandOffCardTests
{
    [Fact]
    public void TheChainFollowsReassignedFromToTheRequestToAnswerNow()
    {
        var store = new InMemoryStore();
        const string decision = "00000000-0000-4000-8000-000000000901";
        string first = store.Seed("approval-record", "{\"decision\":\"" + decision + "\",\"requiredRole\":\"architect\",\"outcome\":\"approval-cancelled\",\"outcomeMeaning\":\"cancelled\"}");
        string handed = store.Seed("approval-record", "{\"decision\":\"" + decision + "\",\"requiredRole\":\"architect\",\"outcome\":\"approval-pending\",\"outcomeMeaning\":\"pending\",\"reassignedFrom\":\"" + first + "\",\"askedPrincipalsJson\":[\"00000000-0000-4000-8000-000000000212\"]}");
        Assert.Equal(handed, ApprovalRequestCards.MovedTo(store, store.Get("approval-record", first)!));

        // The handed request is canceled and asked again as the rules ask (W9-03-12): the chain goes on to the new one.
        store.Tamper("approval-record", handed, Product.Mcp.Core.Json.Js.Parse("{\"decision\":\"" + decision + "\",\"requiredRole\":\"architect\",\"outcome\":\"approval-cancelled\",\"outcomeMeaning\":\"cancelled\",\"reassignedFrom\":\"" + first + "\"}"));
        string again = store.Seed("approval-record", "{\"decision\":\"" + decision + "\",\"requiredRole\":\"architect\",\"outcome\":\"approval-pending\",\"outcomeMeaning\":\"pending\",\"movedFrom\":\"" + handed + "\"}");
        Assert.Equal(again, ApprovalRequestCards.MovedTo(store, store.Get("approval-record", first)!));
        Assert.Null(ApprovalRequestCards.MovedTo(store, store.Get("approval-record", again)!));
    }
}
