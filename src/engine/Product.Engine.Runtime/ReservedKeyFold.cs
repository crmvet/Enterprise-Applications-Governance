using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Product.Engine.Runtime;

// The reserved key fold table (document 25, B25-28): code points that a real collation, ignoring case, marks, width
// and kana type, equates with a piece of a reserved form ("caller|", "approval-moved|", "due-state|"), while their
// compatibility decomposition does not give that piece. Letters with a stroke, a bar, a hook or a turned form, small
// capitals, modifier and combining letters, parenthesized and negative circled or squared letters, a few symbols, and
// one ASCII control character (U+001D, which NLS equates with "-"). The reserved key check (ReservedFormAtStart) reads
// a code point in this table as each of its readings here, as its decomposition's reading, or as nothing: every
// reading counts, so the table only refuses more keys, never fewer. A code point that two collations equate with two
// different letters is listed in both groups and has both readings.
//
// The table is static and checked into the source, so the check reads every key the same way on every target
// framework and every runtime; it is never computed from a collation at run time. It was built from the first run of
// the .NET witness (ReservedKeyCollationTests, 2026-12-02): the union of ICU on net10.0 and NLS on net48, 340 code
// points. The SQL Server witness (the CSV files of the test project's CollationWitness folder, read on 2026-12-02)
// added 22 readings: 16 new code points and a second reading for 6 the table held. Each entry has its unit test
// (ReservedKeyFoldTests). Printable ASCII (U+0020 to U+007E) is never in the table, since the check reads it as itself,
// and no surrogate is, so a lone surrogate still reads as nothing. A mark that a collation reads as a repeat of the
// character before it is not folded either: the SQL witness's frame reads it as "a" only because "a" comes before it
// (ReservedKeyCollationTests.NotYetFolded).
internal static class ReservedKeyFold
{
    private static readonly Dictionary<int, ReadOnlyCollection<string>> Readings = Build(
        ("-", new[]
        {
            0x001D,
        }),
        ("a", new[]
        {
            0x023A, 0x0250, 0x0251, 0x0252, 0x0363, 0x1D00, 0x1D44, 0x1D8F, 0x1D90, 0x1D9B, 0x1DD3, 0x1DF2, 0x249C,
            0x2C65, 0x2C6D, 0x2C6F, 0x2C70, 0xA79A, 0xA79B, 0xA7C0, 0xA7C1, 0x1F150, 0x1F170,
        }),
        ("c", new[]
        {
            0x0186, 0x0187, 0x0188, 0x023B, 0x023C, 0x0254, 0x0255, 0x0297, 0x0368, 0x1D04, 0x1D10, 0x1D53, 0x1D97,
            0x1D9D, 0x1DD7, 0x23D6, 0x249E, 0xA73E, 0xA73F, 0x1F152, 0x1F172,
        }),
        ("d", new[]
        {
            0x00D0, 0x00F0, 0x0110, 0x0111, 0x018A, 0x018B, 0x018C, 0x018D, 0x0257, 0x02A4, 0x0369, 0x1D05, 0x1D06,
            0x1D6D, 0x1D81, 0x1D91, 0x1D9E, 0x1DD8, 0x1DD9, 0x249F, 0x2699, 0xA779, 0xA77A, 0x1F153, 0x1F173, 0x1F1A5,

            // SQL Server witness, all three collations: d with a tail.
            0x0256,
        }),
        ("e", new[]
        {
            0x018E, 0x018F, 0x01DD, 0x0246, 0x0247, 0x0258, 0x0259, 0x025A, 0x0364, 0x1D07, 0x1D32, 0x1D4A, 0x1D92,
            0x1D95, 0x2094, 0x212E, 0x2140, 0x24A0, 0x26A5, 0x2C78, 0x2C7B, 0x1F154, 0x1F174,

            // SQL Server witness, all three collations: the capital open E, the small open E and its reversed, hooked
            // and closed forms, and the Euler constant.
            0x0190, 0x025B, 0x025C, 0x025D, 0x025E, 0x029A, 0x2107,

            // SQL Server witness, Latin1_General_100_CI_AI_SC only: the modifier reversed open e.
            0x1D9F,

            // SQL Server witness, odd for their shapes, so each was checked on its CSV line. Only the version 80
            // collations (Latin1_General_CI_AI and SQL_Latin1_General_CP1_CI_AI) equate the esh (U+0283) and the esh
            // with a hook and with a curl (U+0285, U+0286) with "e"; Latin1_General_100_CI_AI_SC and .NET equate them
            // with "s", so they are in the "s" group too.
            0x0283, 0x0285, 0x0286,

            // SQL Server witness, odd for their shapes, so each was checked on its CSV line: only
            // Latin1_General_100_CI_AI_SC equates these with "e", and the version 80 collations give them no weight.
            // The capital and small yogh (U+021C, U+021D), the small capital ezh (U+1D23), the ezh with a retroflex
            // hook (U+1D9A), the modifier ezh (U+1DBE), and the open o with a retroflex hook (U+1D97, which .NET
            // equates with "c", so it is in the "c" group too).
            0x021C, 0x021D, 0x1D23, 0x1D97, 0x1D9A, 0x1DBE,
        }),
        ("l", new[]
        {
            0x0141, 0x0142, 0x019A, 0x019B, 0x023D, 0x026B, 0x026C, 0x026D, 0x026E, 0x029F, 0x1D0C, 0x1D85, 0x1DA9,
            0x1DAA, 0x1DAB, 0x1DDD, 0x1DDE, 0x2142, 0x2143, 0x24A7, 0x2C60, 0x2C61, 0x2C62, 0x2FF6, 0xA746, 0xA747,
            0xA748, 0xA749, 0xA780, 0xA781, 0x1F15B, 0x1F17B,
        }),
        ("ll", new[]
        {
            0x1EFA, 0x1EFB,
        }),
        ("m", new[]
        {
            0x019C, 0x026F, 0x0270, 0x0271, 0x036B, 0x1D0D, 0x1D1F, 0x1D5A, 0x1D6F, 0x1D86, 0x1DAC, 0x1DAD, 0x1DDF,
            0x24A8, 0x2C6E, 0xA773, 0xA7FD, 0x1F15C, 0x1F17C,
        }),
        ("o", new[]
        {
            0x00D8, 0x00F8, 0x019F, 0x01A2, 0x01A3, 0x01FE, 0x01FF, 0x0275, 0x0276, 0x0277, 0x0366, 0x1D0F, 0x1D11,
            0x1D12, 0x1D13, 0x1D15, 0x1D16, 0x1D17, 0x1D54, 0x1D55, 0x1DB1, 0x1DED, 0x1DF3, 0x24AA, 0x2C7A, 0xA74A,
            0xA74B, 0xA74C, 0xA74D, 0xA79C, 0xA79D, 0xFE10, 0x107A2, 0x1F15E, 0x1F17E,

            // SQL Server witness, Latin1_General_100_CI_AI_SC only: the small capital open o and the modifier open o.
            // .NET equates both with "c", so they are in the "c" group too.
            0x1D10, 0x1D53,
        }),
        ("p", new[]
        {
            0x01A4, 0x01A5, 0x0278, 0x1D18, 0x1D71, 0x1D7D, 0x1D88, 0x1DB2, 0x1DEE, 0x2118, 0x24AB, 0x2C63, 0x2C77,
            0xA750, 0xA751, 0xA752, 0xA753, 0xA754, 0xA755, 0xA7FC, 0xFE12, 0x1F15F, 0x1F17F, 0x1F18A,

            // SQL Server witness, Latin1_General_100_CI_AI_SC only: the capital wynn, which that collation equates with
            // "p" (the version 80 collations give it no weight).
            0x01F7,
        }),
        ("r", new[]
        {
            0x01A6, 0x024C, 0x024D, 0x0279, 0x027A, 0x027B, 0x027C, 0x027D, 0x027E, 0x027F, 0x0280, 0x0281, 0x02B4,
            0x02B5, 0x02B6, 0x036C, 0x1ACD, 0x1D19, 0x1D1A, 0x1D72, 0x1D73, 0x1D89, 0x1DCA, 0x1DE2, 0x1DE3, 0x24AD,
            0x2C64, 0x2C79, 0xA75A, 0xA75B, 0xA75C, 0xA75D, 0xA775, 0xA776, 0xA782, 0xA783, 0xA7A6, 0xA7A7, 0x1F161,
            0x1F181,
        }),
        ("s", new[]
        {
            0x01A7, 0x01A8, 0x01A9, 0x01AA, 0x023F, 0x0282, 0x0283, 0x0285, 0x0286, 0x1D74, 0x1D8A, 0x1D8B, 0x1D98,
            0x1DB3, 0x1DB4, 0x1DE4, 0x1DE5, 0x24AE, 0x2C7E, 0xA731, 0xA784, 0xA785, 0xA7A8, 0xA7A9, 0xA7D8, 0xA7D9,
            0x1F162, 0x1F182,
        }),
        ("t", new[]
        {
            0x01AB, 0x01AC, 0x01AD, 0x01AE, 0x0236, 0x023E, 0x0287, 0x0288, 0x02A7, 0x02A8, 0x036D, 0x1ACE, 0x1D1B,
            0x1D75, 0x1DB5, 0x1DBF, 0x24AF, 0x2C66, 0xA728, 0xA729, 0xA777, 0xA786, 0xA787, 0x1F163, 0x1F183,
        }),
        ("u", new[]
        {
            0x01B1, 0x0244, 0x0289, 0x028A, 0x0367, 0x1D1C, 0x1D7E, 0x1D7F, 0x1D99, 0x1DB6, 0x1DB7, 0x1DB8, 0x1DF0,
            0x1DF4, 0x24B0, 0x27CC, 0x27CE, 0x27CF, 0xA79E, 0xA79F, 0x1F164, 0x1F184,

            // SQL Server witness, Latin1_General_100_CI_AI_SC only: the modifier sideways u.
            0x1D59,
        }),
        ("v", new[]
        {
            0x01B2, 0x0245, 0x028B, 0x028C, 0x036E, 0x0F33, 0x1D20, 0x1D8C, 0x1DB9, 0x1DBA, 0x1EFC, 0x1EFD, 0x24B1,
            0x2C71, 0x2C74, 0xA75E, 0xA75F, 0x1F165, 0x1F185,
        }));

    // Every entry of the table, one per code point and reading, in code point order, then in reading order.
    internal static IEnumerable<KeyValuePair<int, string>> Entries
    {
        get
        {
            var sorted = new List<KeyValuePair<int, string>>();
            foreach (KeyValuePair<int, ReadOnlyCollection<string>> entry in Readings)
            {
                foreach (string reading in entry.Value)
                {
                    sorted.Add(new KeyValuePair<int, string>(entry.Key, reading));
                }
            }

            sorted.Sort((a, b) => a.Key != b.Key ? a.Key.CompareTo(b.Key) : string.CompareOrdinal(a.Value, b.Value));
            return sorted;
        }
    }

    // The readings of a code point in the table (one or two), or null when the table does not hold it. The list is
    // read-only, even cast back to a list, so no caller can change the table for the whole process.
    internal static IReadOnlyList<string>? ReadingsOf(int codePoint)
    {
        return Readings.TryGetValue(codePoint, out ReadOnlyCollection<string>? readings) ? readings : null;
    }

    // A code point listed twice in one group is a mistake in the table, and so fails at once.
    private static Dictionary<int, ReadOnlyCollection<string>> Build(params (string Reading, int[] CodePoints)[] groups)
    {
        var lists = new Dictionary<int, List<string>>();
        foreach ((string reading, int[] codePoints) in groups)
        {
            foreach (int codePoint in codePoints)
            {
                if (!lists.TryGetValue(codePoint, out List<string>? list))
                {
                    list = new List<string>();
                    lists.Add(codePoint, list);
                }

                if (list.Contains(reading))
                {
                    throw new System.InvalidOperationException("The reserved key fold table lists a code point twice with one reading: " + codePoint.ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + ".");
                }

                list.Add(reading);
            }
        }

        var readings = new Dictionary<int, ReadOnlyCollection<string>>(lists.Count);
        foreach (KeyValuePair<int, List<string>> entry in lists)
        {
            readings.Add(entry.Key, System.Array.AsReadOnly(entry.Value.ToArray()));
        }

        return readings;
    }
}
