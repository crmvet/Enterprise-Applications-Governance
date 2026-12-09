using System;
using System.Collections.Generic;
using System.Linq;
using Product.Azure.Stores.SqlServer;
using Product.Engine.Core.Canonical;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The escape of a unique text key on Azure SQL (PromotedColumn.StoredText), offline. SQL Server pads the shorter of two
// strings with spaces before it compares them, under a binary collation and in a unique index too, so the store appends
// U+FFFF to a unique key that ends in a space or in U+FFFF. The conformance case
// UniqueKeysThatDifferOnlyInCaseAMarkOrATrailingSpaceNeverCollide runs the same keys through every store.
public sealed class UniqueKeyEscapeTests
{
    private const char Escape = PromotedColumn.PaddingEscape;

    private static PromotedColumn RequestKey => EntityCatalog.Embedded.Get("audit-entry").Promoted.Single(p => p.JsonName == "requestKey");

    [Fact]
    public void OnlyTheUniqueTextKeysAreEscaped()
    {
        string[] escaped = EntityCatalog.Embedded.Entities
            .SelectMany(e => e.Promoted.Where(p => p.EscapesPadding).Select(p => e.Key + "." + p.JsonName))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        // Wave 8 (W8-01-5) adds state-snapshot.snapshotDay: a unique text key like the others. Wave 10 (W10-06) adds the
        // three columns of fix-request's open item, so "x" and "x " stay two items on Azure SQL.
        Assert.Equal(new[] { "audit-entry.requestKey", "configuration-set-version.configurationSet", "deployment-record.idempotencyKey", "fix-request.itemEntity", "fix-request.itemId", "fix-request.signalKey", "state-snapshot.snapshotDay" }, escaped);

        PromotedColumn actorKind = EntityCatalog.Embedded.Get("audit-entry").Promoted.Single(p => p.JsonName == "performedByActorKind");
        Assert.Equal("person ", actorKind.StoredText("person "));
    }

    [Fact]
    public void AKeyThatEndsInASpaceOrInTheEscapeGainsOneEscape()
    {
        PromotedColumn key = RequestKey;
        Assert.Equal("k", key.StoredText("k"));
        Assert.Equal(" k", key.StoredText(" k"));
        Assert.Equal("k " + Escape, key.StoredText("k "));
        Assert.Equal("k  " + Escape, key.StoredText("k  "));
        Assert.Equal("k" + Escape + Escape, key.StoredText("k" + Escape));
        Assert.Equal(" " + Escape, key.StoredText(" "));
        Assert.Equal(string.Empty, key.StoredText(string.Empty));

        // The row's JSON keeps the key as sent; only the column's value is escaped.
        JsonTreeNode columns = CanonicalJson.Parse("{\"requestKey\":\"k \"}");
        Assert.Equal("k ", key.ValueOf(columns));
        Assert.Equal("k " + Escape, key.StoredValueOf(columns));
        Assert.Equal("k", key.StoredValueOf(CanonicalJson.Parse("{\"requestKey\":\"k\"}")));
        Assert.Null(key.StoredValueOf(CanonicalJson.Parse("{\"requestKey\":\"\"}")));
    }

    // Two stored values that SQL Server's padding equates are equal once their trailing spaces are trimmed. Over every
    // string of up to five characters from "k", a space and U+FFFF, no two keys are equal that way once escaped, and no
    // escaped key ends in a space.
    [Fact]
    public void NoTwoEscapedKeysAreEqualUnderPadding()
    {
        var keys = new List<string> { string.Empty };
        var level = new List<string> { string.Empty };
        for (int length = 1; length <= 5; length++)
        {
            level = level.SelectMany(s => new[] { s + "k", s + " ", s + Escape }).ToList();
            keys.AddRange(level);
        }

        var padded = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in keys.Where(k => k.Length > 0))
        {
            string stored = RequestKey.StoredText(key);
            Assert.False(stored.EndsWith(" ", StringComparison.Ordinal), "\"" + key + "\" is stored with a trailing space.");
            string trimmed = stored.TrimEnd(' ');
            Assert.False(padded.TryGetValue(trimmed, out string? other), "\"" + key + "\" and \"" + other + "\" would be one key.");
            padded.Add(trimmed, key);
        }

        Assert.Equal(363, padded.Count);
    }

    // The length check counts the escaped form, so the column never receives a value longer than it holds, and a read
    // compares the column only when the escaped value fits it, with the escaped value.
    [Fact]
    public void TheLengthCheckAndTheReadsCountTheEscapedForm()
    {
        PromotedColumn key = RequestKey;
        string atLimit = new string('r', 399) + " ";
        string over = new string('r', 400) + " ";
        Assert.False(key.IsTooLong(CanonicalJson.Parse("{\"requestKey\":\"" + new string('r', 400) + "\"}")));
        Assert.False(key.IsTooLong(CanonicalJson.Parse("{\"requestKey\":\"" + new string('r', 398) + " \"}")));
        Assert.True(key.IsTooLong(CanonicalJson.Parse("{\"requestKey\":\"" + atLimit + "\"}")));
        Assert.True(key.IsTooLong(CanonicalJson.Parse("{\"requestKey\":\"" + over + "\"}")));
        Assert.Null(key.ValueOf(CanonicalJson.Parse("{\"requestKey\":\"" + atLimit + "\"}")));

        EntityInfo audit = EntityCatalog.Embedded.Get("audit-entry");
        string spaced = new string('r', 398) + " ";
        Assert.Same(key, SqlServerRowDatabase.ReadColumn(audit, "requestKey", new[] { spaced }));
        Assert.Null(SqlServerRowDatabase.ReadColumn(audit, "requestKey", new[] { atLimit }));
        Assert.Null(SqlServerRowDatabase.ReadColumn(audit, "requestKey", new[] { "k", atLimit }));
        Assert.Equal(spaced + Escape, SqlServerRowDatabase.ComparedValue(key, spaced));
        Assert.Equal(atLimit, SqlServerRowDatabase.ComparedValue(null, atLimit));
        Assert.Contains("[RequestKey] = @p0", SqlServerRowDatabase.QueryText(audit, new[] { new KeyValuePair<string, string>("requestKey", "k ") }));
    }
}
