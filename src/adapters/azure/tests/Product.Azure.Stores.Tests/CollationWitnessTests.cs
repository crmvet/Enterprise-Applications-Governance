using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Product.Engine.Runtime;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The SQL Server half of the reserved key check's collation witness (document 25, B25-28). The engine reads a key
// through compatibility decompositions; a store that ignores case and accents compares keys through its collation's
// weights. This case reads three SQL Server collations once, from a real database, into the CSV files the engine test
// ReservedKeyCollationTests checks (src/engine/tests/Product.Engine.Runtime.Tests/CollationWitness, whose README gives
// the format): for every code point from U+0000 to U+10FFFF but the surrogates, the piece of a reserved form (1 to 3
// characters, such as "c", "st" or "er|") the collation equates it with, or nothing (no weight at all).
//
// Opt-in: it needs PRODUCT_TEST_SQLSERVER (any database; it reads no table and writes none) and
// PRODUCT_COLLATION_WITNESS_OUT (the folder it writes the files into). It is in a collection of its own with the trait
// Store=SqlServerWitness, so CI and every Store=SqlServer run leave it out. The files are copied into the engine's
// folder by hand, and the engine test runs over them before they are kept.
[Collection(CollationWitnessCollection.Name)]
[Trait("Store", "SqlServerWitness")]
public sealed class CollationWitnessTests
{
    public const string OutVariable = "PRODUCT_COLLATION_WITNESS_OUT";

    private readonly ITestOutputHelper _output;

    public CollationWitnessTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void EachCollationIsReadIntoAWitnessFile()
    {
        string? connectionString = Environment.GetEnvironmentVariable(SqlServerTarget.ConnectionVariable);
        string? folder = Environment.GetEnvironmentVariable(OutVariable);
        Assert.SkipUnless(
            !string.IsNullOrWhiteSpace(connectionString) && !string.IsNullOrWhiteSpace(folder),
            "Set " + SqlServerTarget.ConnectionVariable + " to a SQL Server database and " + OutVariable + " to a folder to read the collation witness.");
        Directory.CreateDirectory(folder!);
        IReadOnlyList<string> readings = CollationWitness.Readings();

        using var connection = new SqlConnection(connectionString);
        connection.Open();
        string serverVersion = Scalar(connection, "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ProductVersion'));");
        foreach (string collation in CollationWitness.Collations)
        {
            Stopwatch watch = Stopwatch.StartNew();
            CollationWitness.RequireCollationName(collation);

            // The collation must be real and must ignore case and accents, or the file would prove nothing.
            int version;
            using (SqlCommand check = connection.CreateCommand())
            {
                check.CommandText = "SELECT CASE WHEN @accented COLLATE " + collation + " = N'E' THEN 1 ELSE 0 END, CASE WHEN N'a' COLLATE " + collation
                    + " = N'b' THEN 1 ELSE 0 END, CONVERT(int, COLLATIONPROPERTY(N'" + collation + "', 'Version'));";
                check.Parameters.Add(new SqlParameter("@accented", System.Data.SqlDbType.NVarChar, 1) { Value = "é" });
                using SqlDataReader reader = check.ExecuteReader();
                Assert.True(reader.Read());
                Assert.Equal(1, reader.GetInt32(0));
                Assert.Equal(0, reader.GetInt32(1));
                Assert.False(reader.IsDBNull(2), collation + " is not a collation of this server.");
                version = reader.GetInt32(2);
            }

            var found = new SortedDictionary<int, List<string>>();
            var together = new SortedDictionary<string, int>(StringComparer.Ordinal);
            string query = CollationWitness.Query(collation, readings);
            for (int first = 0; first <= CollationWitness.LastCodePoint; first += CollationWitness.ChunkSize)
            {
                using SqlCommand command = connection.CreateCommand();
                command.CommandText = query;
                command.CommandTimeout = 1200;
                command.Parameters.Add(new SqlParameter("@first", System.Data.SqlDbType.Int) { Value = first });
                command.Parameters.Add(new SqlParameter("@last", System.Data.SqlDbType.Int) { Value = first + CollationWitness.ChunkSize - 1 });
                using SqlDataReader reader = command.ExecuteReader();

                // The first result: code points whose frame was not built as sent. Never any.
                Assert.True(reader.Read());
                Assert.Equal(0L, reader.GetInt64(0));
                Assert.True(reader.NextResult());
                while (reader.Read())
                {
                    int cp = reader.GetInt32(0);
                    string reading = readings[reader.GetInt32(1)];
                    if (!found.TryGetValue(cp, out List<string>? equal))
                    {
                        found.Add(cp, equal = new List<string>());
                    }

                    equal.Add(reading);
                }
            }

            foreach (List<string> equal in found.Values.Where(e => e.Count > 1))
            {
                string all = string.Join(" and ", equal.Select(Shown));
                together[all] = together.TryGetValue(all, out int seen) ? seen + 1 : 1;
            }

            // A plain letter, its upper case and a letter with a mark read as the letter in every one of these collations.
            Assert.Contains("c", found[0x0063]);
            Assert.Contains("c", found[0x0043]);
            Assert.Contains("c", found[0x00E7]);

            var comments = new List<string>
            {
                collation + " (collation version property " + version.ToString(CultureInfo.InvariantCulture) + "), read from SQL Server " + serverVersion + " on "
                    + DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " by the store suite's CollationWitnessTests.",
                "Each code point is compared inside a frame: N'a' + the code point + N'b' = N'a' + the piece + N'b' (a supplementary one as its pair).",
                "A code point equal to more than one reading is written once for each, so ranges of different readings may overlap.",
            };
            comments.AddRange(together.Select(t => "Equal to more than one reading: " + t.Key + ", " + t.Value.ToString(CultureInfo.InvariantCulture) + " code points."));
            IReadOnlyList<CollationWitnessRange> ranges = CollationWitness.AllRanges(found, readings);
            string path = Path.Combine(folder!, collation + ".csv");
            File.WriteAllText(path, CollationWitness.FileText(comments, ranges), new UTF8Encoding(false));
            _output.WriteLine(collation + ": " + found.Count.ToString(CultureInfo.InvariantCulture) + " code points with a reading, " + found.Count(f => f.Value.Contains(string.Empty)).ToString(CultureInfo.InvariantCulture)
                + " of them with no weight, " + ranges.Count.ToString(CultureInfo.InvariantCulture) + " ranges, " + together.Values.Sum().ToString(CultureInfo.InvariantCulture)
                + " code points equal to more than one reading, " + watch.Elapsed.TotalSeconds.ToString("0", CultureInfo.InvariantCulture) + " s, written to " + path + ".");
        }
    }

    private static string Scalar(SqlConnection connection, string sql)
    {
        using SqlCommand command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string Shown(string reading)
    {
        return reading.Length == 0 ? "no weight" : "\"" + reading + "\"";
    }
}

// The witness's offline parts, which CI runs: the pieces, the query text, the ranges and the file text.
public sealed class CollationWitnessFormatTests
{
    [Fact]
    public void ThePiecesAreEveryOneToThreeCharacterPieceOfTheReservedFormsOnce()
    {
        IReadOnlyList<string> readings = CollationWitness.Readings();
        Assert.Equal(string.Empty, readings[0]);
        Assert.Equal(readings.Count, readings.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(new[] { "c", "a", "l" }, readings.Skip(1).Take(3));
        foreach (string form in EngineRuntime.ReservedKeyPrefixes)
        {
            for (int length = 1; length <= 3; length++)
            {
                for (int i = 0; i + length <= form.Length; i++)
                {
                    Assert.Contains(form.Substring(i, length), readings);
                }
            }
        }

        Assert.All(readings.Skip(1), r => Assert.True(r.Length >= 1 && r.Length <= 3 && r.IndexOf(',') < 0 && r.IndexOf('\'') < 0, r));
        Assert.All(readings.Skip(1), r => Assert.Contains(EngineRuntime.ReservedKeyPrefixes, f => f.IndexOf(r, StringComparison.Ordinal) >= 0));
    }

    // The query frames every code point, sends a supplementary one as its surrogate pair, compares both sides in the
    // named collation, and returns one row per code point and reading that are equal.
    [Fact]
    public void TheQueryFramesEachCodePointInTheNamedCollation()
    {
        string sql = CollationWitness.Query("Latin1_General_100_CI_AI_SC", CollationWitness.Readings());
        Assert.Contains("CAST(N'a' + CASE WHEN [cp] < 65536 THEN CAST(NCHAR([cp]) AS nvarchar(2)) ELSE COALESCE(CAST(NCHAR([cp]) AS nvarchar(2)), "
            + "CAST(NCHAR(55296 + ([cp] - 65536) / 1024) AS nvarchar(1)) + CAST(NCHAR(56320 + ([cp] - 65536) % 1024) AS nvarchar(1))) END + N'b' AS nvarchar(8)) COLLATE Latin1_General_100_CI_AI_SC AS [f]", sql);
        Assert.Contains("CAST([s] AS nvarchar(8)) COLLATE Latin1_General_100_CI_AI_SC AS [s]", sql);
        Assert.Contains("(0, N'ab'), (1, N'acb'), (2, N'aab'), (3, N'alb')", sql);
        Assert.Contains("(@first + [i] < 55296 OR @first + [i] > 57343)", sql);
        Assert.Contains("SELECT COUNT_BIG(*) FROM [framed] WHERE [f] IS NULL OR DATALENGTH([f]) <> CASE WHEN [cp] < 65536 THEN 6 ELSE 8 END;", sql);
        Assert.Contains("SELECT [framed].[cp], [p].[r] FROM [framed] INNER JOIN [p] ON [framed].[f] = [p].[s] ORDER BY [framed].[cp], [p].[r];", sql);
        Assert.Equal(2, Regex.Matches(sql, "WITH \\[d\\]").Count);
        Assert.Equal(17, (CollationWitness.LastCodePoint + 1) / CollationWitness.ChunkSize);

        Assert.Throws<ArgumentException>(() => CollationWitness.Query("Latin1_General_CI_AI; DROP TABLE x", CollationWitness.Readings()));
        Assert.Throws<ArgumentException>(() => CollationWitness.Query("Latin1_General_CI_AI", new[] { string.Empty, "a,b" }));
    }

    // Neighbors with one reading merge into one range, a range steps over the surrogates (the engine's reader skips them),
    // and the text is the header, the comments and one line per range in upper-case hex of 4 to 6 digits.
    [Fact]
    public void TheRangesMergeNeighborsWithOneReadingAndStepOverTheSurrogates()
    {
        var found = new SortedDictionary<int, string>
        {
            { 0x0000, string.Empty }, { 0x0001, string.Empty }, { 0x0008, string.Empty },
            { 0x0043, "c" }, { 0x0044, "d" }, { 0x0063, "c" }, { 0x00E7, "c" }, { 0x00E8, "c" },
            { 0xD7FE, string.Empty }, { 0xD7FF, string.Empty }, { 0xE000, string.Empty },
            { 0x1D400, "er|" }, { 0x10FFFF, string.Empty },
        };

        IReadOnlyList<CollationWitnessRange> ranges = CollationWitness.Ranges(found);
        string text = CollationWitness.FileText(new[] { "Fixture, read on a fixed day." }, ranges);
        Assert.Equal(
            "# Fixture, read on a fixed day.\n"
            + "first,last,reading\n"
            + "0000,0001,\n"
            + "0008,0008,\n"
            + "0043,0043,c\n"
            + "0044,0044,d\n"
            + "0063,0063,c\n"
            + "00E7,00E8,c\n"
            + "D7FE,E000,\n"
            + "1D400,1D400,er|\n"
            + "10FFFF,10FFFF,\n",
            text);

        Assert.Throws<ArgumentException>(() => CollationWitness.Ranges(new SortedDictionary<int, string> { { 0xD800, string.Empty } }));

        // A code point equal to more than one reading is written once for each, so no reading but the first is lost.
        var both = new SortedDictionary<int, List<string>>
        {
            { 0x0041, new List<string> { string.Empty } }, { 0x0042, new List<string> { string.Empty, "c" } },
            { 0x0043, new List<string> { "c" } }, { 0x0044, new List<string> { "c", "a" } }, { 0x0045, new List<string> { string.Empty } },
        };
        string bothText = CollationWitness.FileText(Array.Empty<string>(), CollationWitness.AllRanges(both, CollationWitness.Readings()));
        Assert.Equal("first,last,reading\n0041,0042,\n0042,0044,c\n0044,0044,a\n0045,0045,\n", bothText);
        Assert.Throws<ArgumentException>(() => CollationWitness.AllRanges(new SortedDictionary<int, List<string>> { { 0x0041, new List<string> { "zz" } } }, CollationWitness.Readings()));
        Assert.Throws<ArgumentException>(() => CollationWitness.FileText(new[] { "two\nlines" }, ranges));
    }
}

// The pieces, the query and the file format of the collation witness.
internal static class CollationWitness
{
    public const int ChunkSize = 0x10000;
    public const int LastCodePoint = 0x10FFFF;

    public const string Header = "first,last,reading";

    // The collations the witness reads: a version 80 Windows collation, its version 100 form with supplementary
    // characters, and the accent-insensitive form of the SQL collation an Azure SQL database is created with by
    // default, each ignoring case and accents.
    public static readonly IReadOnlyList<string> Collations = new[] { "Latin1_General_CI_AI", "Latin1_General_100_CI_AI_SC", "SQL_Latin1_General_CP1_CI_AI" };

    private static readonly Regex CollationName = new("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    // Every reading a code point may have: first nothing (no weight), then every piece of 1 to 3 characters of every
    // reserved form, each once, in the order the forms spell them: form by form, then by length, then by place. The
    // order decides the order of two ranges that start at the same code point.
    public static IReadOnlyList<string> Readings()
    {
        var readings = new List<string> { string.Empty };
        foreach (string form in EngineRuntime.ReservedKeyPrefixes)
        {
            for (int length = 1; length <= 3; length++)
            {
                for (int i = 0; i + length <= form.Length; i++)
                {
                    string piece = form.Substring(i, length);
                    if (!readings.Contains(piece, StringComparer.Ordinal))
                    {
                        readings.Add(piece);
                    }
                }
            }
        }

        return readings;
    }

    public static void RequireCollationName(string collation)
    {
        if (collation == null || !CollationName.IsMatch(collation))
        {
            throw new ArgumentException("A collation name is letters, digits and underscores.", nameof(collation));
        }
    }

    // One batch for the code points @first to @last (one chunk of 65,536). The code points come from a table of numbers;
    // a supplementary one is sent as its surrogate pair (on a database whose collation supports supplementary characters
    // NCHAR gives the pair itself). Each code point and each reading is framed, N'a' + x + N'b', so SQL Server's padding
    // of trailing spaces gives no false hit, and both frames are compared in the named collation. The first result
    // counts the frames not built as sent (always 0); the second gives every code point and reading that are equal, one
    // row each, so a code point equal to more than one reading comes once for each.
    public static string Query(string collation, IReadOnlyList<string> readings)
    {
        RequireCollationName(collation);
        if (readings.Any(r => r.Length > 3 || r.IndexOf(',') >= 0 || r.IndexOf('\'') >= 0 || r.IndexOf('\n') >= 0))
        {
            throw new ArgumentException("A reading is at most 3 characters, with no comma, quote or line break.", nameof(readings));
        }

        string collate = " COLLATE " + collation;
        string digits = string.Join(", ", Enumerable.Range(0, 16).Select(d => "(" + d.ToString(CultureInfo.InvariantCulture) + ")"));
        string pieces = string.Join(", ", readings.Select((r, i) => "(" + i.ToString(CultureInfo.InvariantCulture) + ", N'a" + r + "b')"));
        string with =
            "WITH [d] AS (SELECT [v] FROM (VALUES " + digits + ") AS [t]([v])),\n"
            + "[n] AS (SELECT [a].[v] * 4096 + [b].[v] * 256 + [c].[v] * 16 + [e].[v] AS [i] FROM [d] AS [a] CROSS JOIN [d] AS [b] CROSS JOIN [d] AS [c] CROSS JOIN [d] AS [e]),\n"
            + "[cps] AS (SELECT @first + [i] AS [cp] FROM [n] WHERE @first + [i] <= @last AND (@first + [i] < 55296 OR @first + [i] > 57343)),\n"
            + "[framed] AS (SELECT [cp], CAST(N'a' + CASE WHEN [cp] < 65536 THEN CAST(NCHAR([cp]) AS nvarchar(2)) ELSE COALESCE(CAST(NCHAR([cp]) AS nvarchar(2)), "
            + "CAST(NCHAR(55296 + ([cp] - 65536) / 1024) AS nvarchar(1)) + CAST(NCHAR(56320 + ([cp] - 65536) % 1024) AS nvarchar(1))) END + N'b' AS nvarchar(8))" + collate + " AS [f] FROM [cps]),\n"
            + "[p] AS (SELECT [r], CAST([s] AS nvarchar(8))" + collate + " AS [s] FROM (VALUES " + pieces + ") AS [t]([r], [s]))\n";
        return "SET NOCOUNT ON;\n"
            + with + "SELECT COUNT_BIG(*) FROM [framed] WHERE [f] IS NULL OR DATALENGTH([f]) <> CASE WHEN [cp] < 65536 THEN 6 ELSE 8 END;\n"
            + with + "SELECT [framed].[cp], [p].[r] FROM [framed] INNER JOIN [p] ON [framed].[f] = [p].[s] ORDER BY [framed].[cp], [p].[r];";
    }

    // The code points and their readings, in ascending order, as ranges: neighbors with one reading merge, and U+D7FF
    // and U+E000 are neighbors, since a surrogate is never compared.
    public static IReadOnlyList<CollationWitnessRange> Ranges(SortedDictionary<int, string> found)
    {
        var ranges = new List<CollationWitnessRange>();
        foreach (KeyValuePair<int, string> item in found)
        {
            if (item.Key < 0 || item.Key > LastCodePoint || (item.Key >= 0xD800 && item.Key <= 0xDFFF))
            {
                throw new ArgumentException("U+" + item.Key.ToString("X4", CultureInfo.InvariantCulture) + " is not a code point the witness compares.", nameof(found));
            }

            CollationWitnessRange? last = ranges.Count == 0 ? null : ranges[ranges.Count - 1];
            if (last != null && string.Equals(last.Reading, item.Value, StringComparison.Ordinal) && Next(last.Last) == item.Key)
            {
                last.Last = item.Key;
            }
            else
            {
                ranges.Add(new CollationWitnessRange(item.Key, item.Value));
            }
        }

        return ranges;
    }

    // Every code point with each reading it equals, as ranges: the ranges of each reading as Ranges makes them, then all
    // of them in order of their first code point, and of the reading's place in readings where two start together.
    public static IReadOnlyList<CollationWitnessRange> AllRanges(SortedDictionary<int, List<string>> found, IReadOnlyList<string> readings)
    {
        var all = new List<CollationWitnessRange>();
        foreach (string reading in readings)
        {
            var one = new SortedDictionary<int, string>();
            foreach (KeyValuePair<int, List<string>> item in found.Where(f => f.Value.Contains(reading)))
            {
                one.Add(item.Key, reading);
            }

            all.AddRange(Ranges(one));
        }

        var place = readings.Select((r, i) => (r, i)).ToDictionary(p => p.r, p => p.i, StringComparer.Ordinal);
        if (found.Values.SelectMany(v => v).Any(r => !place.ContainsKey(r)))
        {
            throw new ArgumentException("A code point equals a reading that is not in readings.", nameof(found));
        }

        return all.OrderBy(r => r.First).ThenBy(r => place[r.Reading]).ToList();
    }

    // The file: each comment as a "#" line, the header, then one line per range. Lines end in "\n".
    public static string FileText(IEnumerable<string> comments, IReadOnlyList<CollationWitnessRange> ranges)
    {
        var text = new StringBuilder();
        foreach (string comment in comments)
        {
            if (comment.IndexOf('\n') >= 0 || comment.IndexOf('\r') >= 0)
            {
                throw new ArgumentException("A comment is one line.", nameof(comments));
            }

            text.Append("# ").Append(comment).Append('\n');
        }

        text.Append(Header).Append('\n');
        foreach (CollationWitnessRange range in ranges)
        {
            text.Append(Hex(range.First)).Append(',').Append(Hex(range.Last)).Append(',').Append(range.Reading).Append('\n');
        }

        return text.ToString();
    }

    private static int Next(int cp)
    {
        return cp == 0xD7FF ? 0xE000 : cp + 1;
    }

    private static string Hex(int cp)
    {
        return cp.ToString("X4", CultureInfo.InvariantCulture);
    }
}

// The code points First to Last (surrogates never among them), each equal to Reading ("" for no weight).
internal sealed class CollationWitnessRange
{
    public CollationWitnessRange(int first, string reading)
    {
        First = first;
        Last = first;
        Reading = reading;
    }

    public int First { get; }

    public int Last { get; set; }

    public string Reading { get; }
}

// The witness reads a whole collation per case, so it runs on its own, one case at a time.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CollationWitnessCollection
{
    public const string Name = "Collation witness";
}
