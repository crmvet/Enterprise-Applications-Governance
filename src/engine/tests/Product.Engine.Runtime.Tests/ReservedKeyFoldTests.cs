using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Product.Engine.Core;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Ports;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// The reserved key fold table (ReservedKeyFold; document 25, B25-28): each code point a real collation equates with a
// piece of a reserved form, though its decomposition does not give that piece, reads as that piece in the reserved key
// check, and still reads as nothing too. One case per entry of the table (a code point and one of its readings), so a
// code point or a reading the table gains gets its own test. The table is static: it holds no printable ASCII (that
// reads as itself) and no surrogate (a lone surrogate keeps reading as nothing, so the reserved form's words still win
// over the lone surrogate's).
public sealed class ReservedKeyFoldTests
{
    public static IEnumerable<object[]> Entries()
    {
        return ReservedKeyFold.Entries.Select(e => new object[] { e.Key.ToString("X4", CultureInfo.InvariantCulture), e.Value });
    }

    // Every key that puts the code point in place of its piece, at every place a reserved form spells the piece, is
    // refused as that form; and every key that puts it inside a form is refused too (it may still read as nothing).
    [Theory]
    [MemberData(nameof(Entries))]
    public void AFoldedCodePointReadsAsItsPieceAndAsNothing(string hex, string reading)
    {
        int codePoint = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        string text = char.ConvertFromUtf32(codePoint);
        Assert.Contains(reading, ReservedKeyFold.ReadingsOf(codePoint) ?? Array.Empty<string>());

        string[] asPiece = ReservedKeyCollationTests.KeysOf(text, reading).ToArray();
        Assert.NotEmpty(asPiece);
        foreach (string key in asPiece.Concat(ReservedKeyCollationTests.KeysOf(text, string.Empty)))
        {
            Assert.True(EngineRuntime.ReservedFormAtStart(key) != null, "Not refused: " + Escaped(key));
            Assert.True(EngineRuntime.ReservedFormAtStart(key + "x") != null, "Not refused: " + Escaped(key) + "x");
        }
    }

    // The table holds 362 entries over 356 code points: the 340 code points of the .NET witness's first run, and the 22
    // readings of the SQL Server witness, 16 of them new code points and 6 a second reading of a code point the table
    // held (U+0283, U+0285 and U+0286 as "s" and "e"; U+1D10 and U+1D53 as "c" and "o"; U+1D97 as "c" and "e"). Every
    // reading is a piece of a reserved form, no code point holds one reading twice, and no entry is printable ASCII or
    // a surrogate. The readings the table returns are read-only, even cast back to a list.
    [Fact]
    public void TheTableHoldsOnlyPiecesAndNoPrintableAsciiOrSurrogate()
    {
        IReadOnlyList<string> pieces = ReservedKeyCollationTests.Pieces();
        KeyValuePair<int, string>[] entries = ReservedKeyFold.Entries.ToArray();
        Assert.Equal(362, entries.Length);
        Assert.Equal(356, entries.Select(e => e.Key).Distinct().Count());
        Assert.Equal(entries.Length, entries.Select(e => e.Key + " " + e.Value).Distinct().Count());
        Assert.Equal(
            new[] { 0x0283, 0x0285, 0x0286, 0x1D10, 0x1D53, 0x1D97 },
            entries.GroupBy(e => e.Key).Where(g => g.Count() > 1).Select(g => g.Key).OrderBy(k => k).ToArray());
        Assert.Equal(new[] { "e", "s" }, ReservedKeyFold.ReadingsOf(0x0283)!.OrderBy(r => r, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "c", "e" }, ReservedKeyFold.ReadingsOf(0x1D97)!.OrderBy(r => r, StringComparer.Ordinal).ToArray());
        IList<string> readOnly = Assert.IsAssignableFrom<IList<string>>(ReservedKeyFold.ReadingsOf(0x0283));
        Assert.False(readOnly is string[]);
        Assert.True(readOnly.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => readOnly[0] = "x");
        foreach (KeyValuePair<int, string> e in entries)
        {
            string at = "U+" + e.Key.ToString("X4", CultureInfo.InvariantCulture);
            Assert.True(pieces.Contains(e.Value), at + " reads as \"" + e.Value + "\", which is no piece of a reserved form.");
            Assert.False(e.Key >= 0x20 && e.Key <= 0x7E, at + " is printable ASCII.");
            Assert.False(e.Key >= 0xD800 && e.Key <= 0xDFFF, at + " is a surrogate.");
            Assert.InRange(e.Key, 0, 0x10FFFF);
        }

        for (int cp = 0x20; cp <= 0x7E; cp++)
        {
            Assert.Null(ReservedKeyFold.ReadingsOf(cp));
        }

        for (int cp = 0xD800; cp <= 0xDFFF; cp++)
        {
            Assert.Null(ReservedKeyFold.ReadingsOf(cp));
        }
    }

    // "ca", a small l with a stroke and "ler|x": the check read it as "caler|" before the table, while a collation
    // that ignores marks equates it with "caller|x". Now refused as malformed input with the reserved form's words, on
    // a keyed write and on an engine API call, and nothing is written. The esh (U+0283) in place of the "e" of
    // "due-state|" is refused by its second reading, which the version 80 SQL Server collations give it.
    [Fact]
    public void ALetterWithAStrokeInPlaceOfItsLetterIsRefusedWithTheReservedFormsWords()
    {
        Harness h = Harness.Create();
        string decision = h.IntakeDecision(tierTwo: true);
        const string body = "{\"requester\":\"" + Harness.Person1 + "\",\"title\":\"Fixture\",\"need\":\"Fixture need\"}";
        string dump = h.Store.Dump();

        foreach ((string key, string form) in new[]
        {
            ("ca" + Chars(0x0142) + "ler|x", EngineRuntime.CallerKeyPrefix),
            ("c" + Chars(0x0250) + "ller|x", EngineRuntime.CallerKeyPrefix),
            ("ca" + Chars(0x1EFB) + "er|x", EngineRuntime.CallerKeyPrefix),
            ("d" + Chars(0x0289) + "e-state|x", EngineRuntime.DueStateKeyPrefix),
            ("due" + Chars(0x001D) + "state|x", EngineRuntime.DueStateKeyPrefix),
            ("appr" + Chars(0x00F8) + "val-moved|x", EngineRuntime.ApprovalMovedKeyPrefix),
            ("du" + Chars(0x0283) + "-state|x", EngineRuntime.DueStateKeyPrefix),
            ("c" + Chars(0xD83C, 0xDD70) + "ller|x", EngineRuntime.CallerKeyPrefix),
        })
        {
            RuntimeOutcome write = h.Runtime.Write(Harness.AiClientOf1, WriteCommand.Create("intake-request", body, key));
            Assert.True(OperationOutcomes.InvalidInput == write.Outcome, Escaped(key) + ": " + write);
            Reason reason = Assert.Single(write.Reasons, r => r.Code == ReasonCodes.InputMalformed);
            Assert.Equal(EngineRuntime.IdempotencyKeyField, reason.Ref);
            Assert.Contains("may not start with \"" + form + "\"", reason.Message, StringComparison.Ordinal);

            RuntimeOutcome api = h.Runtime.RequestApprovals(Harness.AiClientOf1, decision, key);
            Assert.Equal(OperationOutcomes.InvalidInput, api.Outcome);
            Assert.True(api.HasReason(ReasonCodes.InputMalformed), api.ToString());
        }

        Assert.Equal(dump, h.Store.Dump());
    }

    // A folded code point outside a form's place is a key like any other: "k" with a stroke letter after a whole ASCII
    // word, and a stroke letter that stands for a letter the form does not hold there.
    [Fact]
    public void AFoldedCodePointThatSpellsNoFormIsAKeyLikeAnyOther()
    {
        Assert.Null(EngineRuntime.ReservedFormAtStart("run-" + Chars(0x0142) + "-7"));
        Assert.Null(EngineRuntime.ReservedFormAtStart("ca" + Chars(0x00F8) + "ler|x"));
        Assert.Null(EngineRuntime.ReservedFormAtStart("x" + Chars(0x001D) + "caller"));
        Assert.Null(EngineRuntime.ReservedFormAtStart("ca" + Chars(0x1EFB) + "r|x"));
    }

    // A lone surrogate is never in the table and still reads as nothing, so a form with one inside is refused as that
    // form, and a lone surrogate beside a folded letter changes nothing.
    [Fact]
    public void ALoneSurrogateStillReadsAsNothing()
    {
        Assert.Equal(EngineRuntime.CallerKeyPrefix, EngineRuntime.ReservedFormAtStart("c" + Chars(0xD800) + "aller|x"));
        Assert.Equal(EngineRuntime.CallerKeyPrefix, EngineRuntime.ReservedFormAtStart("ca" + Chars(0x0142, 0xDC00) + "ler|x"));
        Assert.Equal(EngineRuntime.CallerKeyPrefix, EngineRuntime.ReservedFormAtStart("ca" + Chars(0xDBFF, 0x0142) + "ler|x"));
    }

    private static string Chars(params int[] codes) => new string(codes.Select(c => (char)c).ToArray());

    private static string Escaped(string key)
    {
        return string.Concat(key.Select(c => c >= ' ' && c <= '~' ? c.ToString() : "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture)));
    }
}
