using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Product.Engine.Runtime.Tests;

// One measured collation's witness: the code points a store's collation equates with a piece of a reserved key form, or
// with nothing, read once from a real store and kept as a CSV file in the CollationWitness folder (its README says how
// the files are made). ReservedKeyCollationTests checks every line of every file against the reserved key check.
//
// The format, one file per collation, named for it (Latin1_General_100_CI_AI_SC.csv):
//   - Lines that start with "#" are comments; blank lines are skipped.
//   - The first other line is the header "first,last,reading".
//   - Every other line is one range: the first and the last code point as 4 to 6 upper-case hex digits with no "U+",
//     and the reading, which is the piece of a reserved form (1 to 3 characters, as the form spells it) that the
//     collation equates every code point of the range with, or empty when the collation gives them no weight at all.
//   - Ranges come in ascending order of their first code point, and two ranges of one reading never overlap. Ranges
//     of different readings may overlap: a collation can equate one code point with more than one reading, and the
//     file lists it once for each. A surrogate code point (D800 to DFFF) inside a range is skipped, since a surrogate
//     alone is not text.
// Anything else is a FormatException that names the file and the line, so a broken file never passes as an empty one.
internal sealed class CollationWitnessFile
{
    public const string Header = "first,last,reading";

    private CollationWitnessFile(string collation, IReadOnlyList<CollationWitnessRange> ranges)
    {
        Collation = collation;
        Ranges = ranges;
    }

    // The collation's name: the file name without ".csv".
    public string Collation { get; }

    public IReadOnlyList<CollationWitnessRange> Ranges { get; }

    // src/engine/tests/Product.Engine.Runtime.Tests/CollationWitness, read from the source tree as the presets are.
    public static string Folder(string sourceRoot)
    {
        return Path.Combine(sourceRoot, "engine", "tests", "Product.Engine.Runtime.Tests", "CollationWitness");
    }

    // Every *.csv in the folder, in ordinal name order. An empty folder (before any store was read) gives none.
    public static IReadOnlyList<CollationWitnessFile> ReadFolder(string folder, IReadOnlyCollection<string> readings)
    {
        return Directory.GetFiles(folder, "*.csv", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.Ordinal)
            .Select(p => Parse(Path.GetFileNameWithoutExtension(p), File.ReadAllText(p), readings))
            .ToArray();
    }

    // Reads one file's text. readings is every reading a line may hold besides empty: the pieces of the reserved forms.
    public static CollationWitnessFile Parse(string collation, string text, IReadOnlyCollection<string> readings)
    {
        var ranges = new List<CollationWitnessRange>();
        bool headerSeen = false;
        int previousFirst = -1;
        var lastOf = new Dictionary<string, int>(StringComparer.Ordinal);
        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (!headerSeen)
            {
                if (!string.Equals(line, Header, StringComparison.Ordinal))
                {
                    throw Broken(collation, i, "the header must be \"" + Header + "\"");
                }

                headerSeen = true;
                continue;
            }

            string[] fields = line.Split(',');
            if (fields.Length != 3)
            {
                throw Broken(collation, i, "a range has three fields");
            }

            int first = CodePoint(collation, i, fields[0]);
            int last = CodePoint(collation, i, fields[1]);
            string reading = fields[2];
            if (first > last)
            {
                throw Broken(collation, i, "the first code point is after the last");
            }

            if (first < previousFirst)
            {
                throw Broken(collation, i, "ranges come in ascending order of their first code point");
            }

            if (lastOf.TryGetValue(reading, out int previousLast) && first <= previousLast)
            {
                throw Broken(collation, i, "two ranges of one reading never overlap");
            }

            if (reading.Length != 0 && !readings.Contains(reading))
            {
                throw Broken(collation, i, "the reading is not empty and not a piece of a reserved form");
            }

            ranges.Add(new CollationWitnessRange(first, last, reading));
            previousFirst = first;
            lastOf[reading] = last;
        }

        if (!headerSeen)
        {
            throw new FormatException(collation + ".csv has no header line \"" + Header + "\".");
        }

        return new CollationWitnessFile(collation, ranges);
    }

    private static int CodePoint(string collation, int line, string field)
    {
        if (field.Length < 4 || field.Length > 6 || field.Any(c => !((c >= '0' && c <= '9') || (c >= 'A' && c <= 'F'))))
        {
            throw Broken(collation, line, "a code point is 4 to 6 upper-case hex digits");
        }

        int value = int.Parse(field, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        if (value > 0x10FFFF)
        {
            throw Broken(collation, line, "a code point is at most 10FFFF");
        }

        return value;
    }

    private static FormatException Broken(string collation, int line, string why)
    {
        return new FormatException(collation + ".csv, line " + (line + 1).ToString(CultureInfo.InvariantCulture) + ": " + why + ".");
    }
}

// The code points first to last (surrogates skipped), each of which the collation equates with Reading.
internal readonly struct CollationWitnessRange
{
    public CollationWitnessRange(int first, int last, string reading)
    {
        First = first;
        Last = last;
        Reading = reading;
    }

    public int First { get; }

    public int Last { get; }

    public string Reading { get; }

    public IEnumerable<int> CodePoints()
    {
        for (int cp = First; cp <= Last; cp++)
        {
            if (cp < 0xD800 || cp > 0xDFFF)
            {
                yield return cp;
            }
        }
    }
}
