using System;
using Product.Engine.Runtime.Ports;

namespace Product.Mcp.Core.Protocol;

// A write whose commit the store could not confirm (StoreCommitOutcomeUnknownException): the connection broke during
// the commit, so the change may be saved or not. The MCP core and the host's failure guard answer it as
// upstream_unavailable with these words, never as a plain server failure that says "try again later": a client that
// sends no key and simply sends the change again could write it twice. One constant keeps the two answers the same.
public static class UnknownCommitOutcome
{
    public const string Words = "The server lost its connection while saving this change and cannot tell whether it was saved. Read the record first, or send it again only with the same key.";

    // The words and the request's correlation ID, as the answer's error message.
    public static string Message(string correlationId)
    {
        return Words + " If it is still unclear, give an administrator the correlation ID " + correlationId + ".";
    }

    // True when the failure, or a failure it wraps, is an unknown commit outcome. The chain is read a few levels deep,
    // since a caller may wrap the store's exception (an aggregate, a reflection call).
    public static bool IsIn(Exception? failure)
    {
        for (int depth = 0; failure != null && depth < 8; depth++)
        {
            if (failure is StoreCommitOutcomeUnknownException)
            {
                return true;
            }

            if (failure is AggregateException aggregate && aggregate.InnerExceptions.Count == 1)
            {
                failure = aggregate.InnerExceptions[0];
                continue;
            }

            failure = failure.InnerException;
        }

        return false;
    }
}
