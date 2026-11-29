using System;
using Product.Engine.Core.Canonical;

namespace Product.Engine.Core.Operations;

// What the engine knows about whether a person can still act (document 23, P08 step 2; document 25, B25-26): the
// directory state, the leave date and its confirmation, and the erasure, as the Principal Reference (O05) holds them. One
// rule for every owner, so a data owner and an application owner, a request and an answer, are judged alike: OP-15
// (the acting data owner), the approval answer check, the runtime's move of open approvals and the host's runner path.
//
// A person cannot act from their leave date (the first day the deputy acts), once their account is disabled or deleted,
// or once erased. A leave date counts only when it is confirmed: recorded or confirmed by the leaving person or a
// platform admin, as a person. A leave another owner, the data governance lead or an AI client reports waits for that
// confirmation, so nobody can lock a fellow owner out of an approval or move it to a friendlier deputy. A disabled or
// deleted account counts at once, because it comes from the directory. A row an earlier build or the seed wrote names no
// reporter, and reads as confirmed.
public sealed class PrincipalFacts
{
    public PrincipalFacts(string principalId, string? directoryState = null, string? leavesOn = null, bool isErased = false, bool leaveConfirmed = true)
    {
        if (string.IsNullOrEmpty(principalId))
        {
            throw new ArgumentException("The facts name their principal.", nameof(principalId));
        }

        PrincipalId = principalId;
        DirectoryState = string.IsNullOrEmpty(directoryState) ? null : directoryState;
        LeavesOn = string.IsNullOrEmpty(leavesOn) ? null : leavesOn;
        IsErased = isErased;
        LeaveConfirmed = leaveConfirmed;
    }

    // The Entra object ID.
    public string PrincipalId { get; }

    // enabled, disabled, deleted or unknown, as last read from Entra. Null means not read yet, which counts as enabled.
    public string? DirectoryState { get; }

    // O05 Leaves On: the planned leave date (yyyy-MM-dd), confirmed or only reported.
    public string? LeavesOn { get; }

    public bool IsErased { get; }

    // True when the leave date counts: confirmed by the leaving person or a platform admin, or written by an earlier build.
    public bool LeaveConfirmed { get; }

    // A leave date is on record that nobody with the right has confirmed yet: it moves nothing and refuses nobody.
    public bool LeaveAwaitsConfirmation => LeavesOn != null && !LeaveConfirmed;

    // The person cannot act on the day given (yyyy-MM-dd): erased, disabled, deleted, or on or after a confirmed leave date.
    public bool CannotAct(string day)
    {
        if (day == null)
        {
            throw new ArgumentNullException(nameof(day));
        }

        return IsErased || DirectoryState == "disabled" || DirectoryState == "deleted"
            || (LeavesOn != null && LeaveConfirmed && string.CompareOrdinal(Day(LeavesOn), day) <= 0);
    }

    public bool CanAct(string day)
    {
        return !CannotAct(day);
    }

    // Disabled, deleted, erased or with a leave date, confirmed or not: the owner check and DC-04 show it.
    public bool IsInactiveOrLeaving => IsErased || DirectoryState == "disabled" || DirectoryState == "deleted" || LeavesOn != null;

    // The facts of a stored Principal Reference row (O05 columns, lowerCamelCase), for the person whose Entra object ID is
    // principalId. A row that names who reported the leave and nobody who confirmed it holds a leave awaiting confirmation.
    public static PrincipalFacts FromRow(string principalId, JsonTreeNode? row)
    {
        if (row == null || row.Kind != JsonTreeKind.Object)
        {
            return new PrincipalFacts(principalId);
        }

        string? reported = Text(row, "leaveReportedBy");
        string? confirmed = Text(row, "leaveConfirmedBy");
        return new PrincipalFacts(
            principalId,
            Text(row, "directoryState"),
            Text(row, "leavesOn"),
            row.TryGetMember("isErased", out JsonTreeNode? erased) && erased.Kind == JsonTreeKind.True,
            confirmed != null || reported == null);
    }

    // The day part of a date or a date-time.
    internal static string Day(string value)
    {
        return value.Length >= 10 ? value.Substring(0, 10) : value;
    }

    private static string? Text(JsonTreeNode row, string member)
    {
        return row.TryGetMember(member, out JsonTreeNode? value) && value.Kind == JsonTreeKind.String && value.GetString().Length > 0 ? value.GetString() : null;
    }
}
