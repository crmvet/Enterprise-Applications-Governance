using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Product.Engine.Testing;
using Xunit;

namespace Product.Engine.Runtime.Tests;

// The reserved key check (ReservedFormAtStart) against real collations: a witness of the stores' weights (document 25,
// B25-27's residual and B25-28). The check reads a key through compatibility decompositions, while a store that ignores
// case and accents compares through its collation's weights, so a code point the collation equates with a letter of a
// reserved form, but whose decomposition does not give that letter, would let a key the store treats as a reserved form
// pass the check. For every code point a collation equates with a piece of a reserved form (1 to 3 characters, such as
// "c", "st" or "er|"), each key that puts the code point in place of that piece in a form must be refused; for every
// code point the collation gives no weight, the keys that put it inside each form must be refused.
//
// Two witnesses: .NET's own collation (the invariant culture's CompareInfo, ignoring case, marks, width and kana type),
// computed on every run, so CI reads ICU on net10.0 and NLS on net48 on Windows; and the SQL Server collations, read
// once from a real store into the CSV files of the CollationWitness folder (CollationWitnessFile, and the folder's
// README).
//
// A miss is one of three kinds. A printable ASCII code point (U+0020 to U+007E) is carried, never a pass and never a
// fix: the check reads printable ASCII as itself, so no reading of the check could refuse the key; each one must be
// listed in CarriedPrintableAscii, so a new one fails the test until it is recorded. A code point listed in
// NotYetFolded is a known miss, carried: today, the marks that repeat or lengthen the character before them, which the
// fold table must not take up. Any other miss fails the test.
public sealed class ReservedKeyCollationTests
{
    private const CompareOptions Options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreWidth | CompareOptions.IgnoreKanaType;

    // Printable ASCII misses, recorded and carried. None on .NET's ICU or NLS collation at the first run (2026-12-02).
    private static readonly IReadOnlyDictionary<int, string> CarriedPrintableAscii = new Dictionary<int, string>();

    // The known misses the fold table has not taken up, each with the piece its collation equates it with. The first
    // run of the .NET witness (2026-12-02) missed 340 code points (the union of ICU on net10.0 and NLS on net48), and
    // the SQL Server witness (2026-12-02) missed 22 readings of letters; the fold table (ReservedKeyFold) took up all
    // of them. An entry leaves this list when the check reads it as its piece
    // (EveryCodePointNotYetFoldedIsStillMissedByTheCheck fails until then), so the list only shrinks, unless a new
    // witness read records a carried miss, as the SQL Server read did for the 18 marks below.
    private static readonly (string Reading, int[] CodePoints)[] NotYetFolded =
    {
        // Carried from the SQL Server witness (2026-12-02): 18 marks that each repeat or lengthen the character before
        // them in the collation, so the witness's frame (N'a' + the code point + N'b') reads each as "a", the
        // character before it there. That they repeat the character before them is inferred from what the marks are
        // and from this one frame, not measured; a second frame, such as N'c' + the code point + N'b', would measure
        // it. Folding them as "a" would be wrong; a check that reads such a mark as the character before it needs a
        // design of its own, carried. No shipped store compares keys ignoring case and accents (the Azure SQL store
        // compares them under a binary collation), so the miss is latent. The Arabic shadda (U+0651) and its isolated
        // and medial presentation forms (U+FE7C, U+FE7D): the version 80 collations. The iteration marks U+3005,
        // U+3031, U+3032, U+309D and U+309E (all three collations), and U+3033 to U+3035, U+303B and U+A015
        // (Latin1_General_100_CI_AI_SC). The prolonged sound marks U+30FC and U+FF70 and the katakana iteration marks
        // U+30FD and U+30FE (all three), and the katakana double hyphen U+30A0 (Latin1_General_100_CI_AI_SC).
        ("a", new[]
        {
            0x0651, 0x3005, 0x3031, 0x3032, 0x3033, 0x3034, 0x3035, 0x303B, 0x309D, 0x309E, 0x30A0, 0x30FC, 0x30FD,
            0x30FE, 0xA015, 0xFE7C, 0xFE7D, 0xFF70,
        }),
    };

    private readonly ITestOutputHelper output;

    public ReservedKeyCollationTests(ITestOutputHelper output)
    {
        this.output = output;
    }

    // Every piece of 1 to 3 characters of every reserved form, as the form spells it, each once.
    internal static IReadOnlyList<string> Pieces()
    {
        var pieces = new List<string>();
        foreach (string form in EngineRuntime.ReservedKeyPrefixes)
        {
            for (int length = 1; length <= 3; length++)
            {
                for (int i = 0; i + length <= form.Length; i++)
                {
                    string piece = form.Substring(i, length);
                    if (!pieces.Contains(piece))
                    {
                        pieces.Add(piece);
                    }
                }
            }
        }

        return pieces;
    }

    // .NET's own collation, every code point from U+0000 to U+10FFFF but the surrogates. A code point equates with a
    // piece when their sort keys are equal (one dictionary lookup each, so the whole range takes seconds), and has no
    // weight when it compares equal to the empty string (on NLS the empty string's sort key is empty, while an ignored
    // code point's is not, so the sort key alone cannot say it). The run time is logged and stays under 30 seconds.
    [Fact]
    public void EveryCodePointACollationEquatesWithAReservedLetterReadsAsThatLetter()
    {
        CompareInfo compare = CultureInfo.InvariantCulture.CompareInfo;
        string library = RuntimeInformation.FrameworkDescription + ", collation version "
            + compare.Version.FullVersion.ToString(CultureInfo.InvariantCulture);

        // The collation must be real. In the invariant globalization mode "e" with an acute accent and "E" differ, and
        // the witness would prove nothing.
        Assert.Equal(0, compare.Compare("é", "E", Options));

        Stopwatch watch = Stopwatch.StartNew();
        var piecesBySortKey = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (string piece in Pieces())
        {
            string sortKey = SortKeyOf(compare, piece);
            if (!piecesBySortKey.TryGetValue(sortKey, out List<string>? same))
            {
                same = new List<string>();
                piecesBySortKey.Add(sortKey, same);
            }

            same.Add(piece);
        }

        var witness = new List<KeyValuePair<int, string>>();
        int checkedCount = 0;
        for (int cp = 0; cp <= 0x10FFFF; cp++)
        {
            if (cp >= 0xD800 && cp <= 0xDFFF)
            {
                continue;
            }

            checkedCount++;
            string text = char.ConvertFromUtf32(cp);
            if (compare.Compare(text, string.Empty, Options) == 0)
            {
                witness.Add(new KeyValuePair<int, string>(cp, string.Empty));
            }
            else if (piecesBySortKey.TryGetValue(SortKeyOf(compare, text), out List<string>? pieces))
            {
                witness.AddRange(pieces.Select(p => new KeyValuePair<int, string>(cp, p)));
            }
        }

        Misses misses = Check(witness);
        watch.Stop();

        output.WriteLine(library + ": " + Count(checkedCount) + " code points checked, "
            + Count(witness.Count(w => w.Value.Length > 0)) + " equal a piece of a reserved form, "
            + Count(witness.Count(w => w.Value.Length == 0)) + " have no weight, "
            + Count(misses.Count) + " misses, in " + watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s.");
        misses.WriteTo(output);
        misses.AssertOnlyKnown();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "The witness took " + watch.Elapsed + ", more than 30 seconds.");
    }

    // Every line of every CSV in the CollationWitness folder: each SQL Server collation read once from a real store
    // (three, read on 2026-12-02). A folder that holds only its README checks nothing; the .NET witness still runs.
    [Fact]
    public void TheMeasuredCollationsAgreeWithTheCheck()
    {
        string folder = CollationWitnessFile.Folder(SourceRoot.Require(AppContext.BaseDirectory));
        Assert.True(System.IO.File.Exists(System.IO.Path.Combine(folder, "README.md")), "The CollationWitness folder has no README.md: " + folder);

        IReadOnlyList<CollationWitnessFile> files = CollationWitnessFile.ReadFolder(folder, Pieces());
        if (files.Count == 0)
        {
            output.WriteLine("No measured collation in the folder yet.");
        }

        var all = new Misses();
        foreach (CollationWitnessFile file in files)
        {
            var witness = file.Ranges.SelectMany(r => r.CodePoints().Select(cp => new KeyValuePair<int, string>(cp, r.Reading))).ToList();
            Misses misses = Check(witness);
            output.WriteLine(file.Collation + ": " + Count(file.Ranges.Count) + " ranges, " + Count(witness.Count) + " code points, "
                + Count(misses.Count) + " misses.");
            misses.WriteTo(output);
            all.AddAll(misses);
        }

        all.AssertOnlyKnown();
    }

    // Keeps NotYetFolded honest: every entry is still a miss of the check, whatever the runtime's collation, since the
    // check reads a code point the same way on every runtime. Once the check reads an entry as its piece, this fails
    // until the entry leaves the list. No entry is printable ASCII (those are carried, never folded) or a surrogate,
    // no reading is anything but a piece of a reserved form, and the list holds the 18 marks the SQL Server witness
    // carried.
    [Fact]
    public void EveryCodePointNotYetFoldedIsStillMissedByTheCheck()
    {
        IReadOnlyList<string> pieces = Pieces();
        var seen = new HashSet<int>();
        foreach ((string reading, int[] codePoints) in NotYetFolded)
        {
            Assert.Contains(reading, pieces);
            foreach (int cp in codePoints)
            {
                Assert.True(seen.Add(cp), "Listed twice: U+" + cp.ToString("X4", CultureInfo.InvariantCulture));
                Assert.False(cp >= 0x20 && cp <= 0x7E, "Printable ASCII is carried, never folded: U+" + cp.ToString("X4", CultureInfo.InvariantCulture));
                Assert.False(cp >= 0xD800 && cp <= 0xDFFF, "A surrogate is never folded: U+" + cp.ToString("X4", CultureInfo.InvariantCulture));
                Assert.True(Check(new[] { new KeyValuePair<int, string>(cp, reading) }).Count == 1, "The check now reads U+"
                    + cp.ToString("X4", CultureInfo.InvariantCulture) + " as \"" + reading + "\": take it out of NotYetFolded.");
            }
        }

        // The 18 carried marks of the SQL Server witness; none is in the fold table.
        Assert.Equal(18, seen.Count);
        Assert.All(seen, cp => Assert.Null(ReservedKeyFold.ReadingsOf(cp)));
    }

    // The reader: comments, the header, ranges with an empty reading and with a piece, and the surrogates inside a
    // range skipped. Every broken file is a FormatException that names the file and the line, never an empty witness.
    [Fact]
    public void TheWitnessFileReaderReadsRangesAndRefusesABrokenFile()
    {
        IReadOnlyList<string> pieces = Pieces();
        CollationWitnessFile file = CollationWitnessFile.Parse(
            "Sample_CI_AI",
            "# a sample\r\nfirst,last,reading\r\n0000,0008,\r\n\r\n0043,0043,c\r\nD7FF,E000,\r\nFB06,FB06,st\r\n1F600,1F600,\r\n",
            pieces);

        Assert.Equal("Sample_CI_AI", file.Collation);
        Assert.Equal(5, file.Ranges.Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8 }, file.Ranges[0].CodePoints());
        Assert.Equal("", file.Ranges[0].Reading);
        Assert.Equal("c", file.Ranges[1].Reading);
        Assert.Equal(new[] { 0xD7FF, 0xE000 }, file.Ranges[2].CodePoints());
        Assert.Equal("st", file.Ranges[3].Reading);
        Assert.Equal(new[] { 0x1F600 }, file.Ranges[4].CodePoints());

        // A code point the collation equates with more than one reading is listed once for each, so ranges of different
        // readings may overlap; each reading counts in the check.
        CollationWitnessFile both = CollationWitnessFile.Parse("Both_CI_AI", "first,last,reading\n0041,0045,\n0043,0043,c\n0043,0044,l\n0046,0046,\n", pieces);
        Assert.Equal(new[] { "", "c", "l", "" }, both.Ranges.Select(r => r.Reading));

        string[] broken =
        {
            "",
            "# only a comment\n",
            "first,last\n",
            "first,last,reading\n0041,0041\n",
            "first,last,reading\n0041,0041,a,b\n",
            "first,last,reading\n41,41,a\n",
            "first,last,reading\nU+0041,0041,a\n",
            "first,last,reading\n004a,004a,\n",
            "first,last,reading\n110000,110000,\n",
            "first,last,reading\n0042,0041,\n",
            "first,last,reading\n0041,0045,\n0045,0046,\n",
            "first,last,reading\n0045,0046,\n0041,0042,\n",
            "first,last,reading\n0041,0041,c\n0041,0041,c\n",
            "first,last,reading\n0041,0045,c\n0043,0043,\n0044,0044,c\n",
            "first,last,reading\n0043,0043,c\n0041,0041,\n",
            "first,last,reading\n0041,0041,x\n",
            "first,last,reading\n0041,0041,A\n",
            "first,last,reading\n0041,0041,call\n",
        };
        foreach (string text in broken)
        {
            FormatException e = Assert.Throws<FormatException>(() => CollationWitnessFile.Parse("Broken", text, pieces));
            Assert.StartsWith("Broken.csv", e.Message, StringComparison.Ordinal);
        }

        // The check against a sample: U+FB06 (the "st" ligature) reads as "st" through its decomposition, a lone
        // control character and an emoji read as nothing, and printable "C" reads as "c".
        Misses misses = Check(file.Ranges.SelectMany(r => r.CodePoints().Select(cp => new KeyValuePair<int, string>(cp, r.Reading))));
        Assert.Equal(0, misses.Count);

        // A printable ASCII code point the sample says has no weight is a carried miss, which fails until it is
        // recorded.
        Misses hyphen = Check(new[] { new KeyValuePair<int, string>('-', string.Empty) });
        Assert.Equal(1, hyphen.Count);
        Assert.Throws<Xunit.Sdk.TrueException>(() => hyphen.AssertOnlyKnown());
    }

    // The witness of one code point and one reading: the code point and the piece the collation equates it with, or
    // empty for no weight. A pair is a miss when any key built from it is not refused.
    internal static Misses Check(IEnumerable<KeyValuePair<int, string>> witness)
    {
        var misses = new Misses();
        foreach (KeyValuePair<int, string> w in witness)
        {
            string codePoint = char.ConvertFromUtf32(w.Key);
            if (KeysOf(codePoint, w.Value).Any(key => EngineRuntime.ReservedFormAtStart(key) == null))
            {
                misses.Add(w.Key, w.Value);
            }
        }

        return misses;
    }

    // The keys that put the code point in place of the piece, at every place each reserved form spells it; for an empty
    // reading, the keys that put it after each form's first character.
    internal static IEnumerable<string> KeysOf(string codePoint, string reading)
    {
        foreach (string form in EngineRuntime.ReservedKeyPrefixes)
        {
            if (reading.Length == 0)
            {
                yield return form.Substring(0, 1) + codePoint + form.Substring(1);
                continue;
            }

            for (int at = form.IndexOf(reading, StringComparison.Ordinal); at >= 0; at = form.IndexOf(reading, at + 1, StringComparison.Ordinal))
            {
                yield return form.Substring(0, at) + codePoint + form.Substring(at + reading.Length);
            }
        }
    }

    private static string SortKeyOf(CompareInfo compare, string text)
    {
        return Convert.ToBase64String(compare.GetSortKey(text, Options).KeyData);
    }

    private static string Count(int n)
    {
        return n.ToString(CultureInfo.InvariantCulture);
    }

    private static bool IsPrintableAscii(int codePoint)
    {
        return codePoint >= 0x20 && codePoint <= 0x7E;
    }

    private static bool NotYetFoldedHolds(int codePoint, string reading)
    {
        return NotYetFolded.Any(n => n.Reading == reading && Array.IndexOf(n.CodePoints, codePoint) >= 0);
    }

    // The pairs the check misses, each code point with every reading it was missed as.
    internal sealed class Misses
    {
        private readonly SortedDictionary<int, SortedSet<string>> missed = new();

        public int Count => missed.Count;

        public void Add(int codePoint, string reading)
        {
            if (!missed.TryGetValue(codePoint, out SortedSet<string>? readings))
            {
                readings = new SortedSet<string>(StringComparer.Ordinal);
                missed.Add(codePoint, readings);
            }

            readings.Add(reading);
        }

        public void AddAll(Misses other)
        {
            foreach (KeyValuePair<int, SortedSet<string>> m in other.missed)
            {
                foreach (string reading in m.Value)
                {
                    Add(m.Key, reading);
                }
            }
        }

        // One line per miss, named for its kind: carried (printable ASCII), not yet folded (a known miss), or missed.
        public void WriteTo(ITestOutputHelper output)
        {
            foreach (KeyValuePair<int, SortedSet<string>> m in missed)
            {
                foreach (string reading in m.Value)
                {
                    output.WriteLine(KindOf(m.Key, reading) + " " + Line(m.Key, reading));
                }
            }
        }

        // Fails on any miss that is neither a recorded printable ASCII miss nor not yet folded.
        public void AssertOnlyKnown()
        {
            string[] unknown = missed
                .SelectMany(m => m.Value.Where(r => KindOf(m.Key, r) == "missed" || KindOf(m.Key, r) == "carried, not recorded").Select(r => Line(m.Key, r)))
                .ToArray();
            Assert.True(unknown.Length == 0, "The reserved key check misses: " + string.Join("; ", unknown));
        }

        private static string KindOf(int codePoint, string reading)
        {
            if (IsPrintableAscii(codePoint))
            {
                return CarriedPrintableAscii.TryGetValue(codePoint, out string? carried) && carried == reading ? "carried" : "carried, not recorded";
            }

            return NotYetFoldedHolds(codePoint, reading) ? "not yet folded" : "missed";
        }

        private static string Line(int codePoint, string reading)
        {
            return "U+" + codePoint.ToString("X4", CultureInfo.InvariantCulture) + " as " + (reading.Length == 0 ? "nothing" : "\"" + reading + "\"");
        }
    }
}
