using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Product.Azure.Host;
using Xunit;

namespace Product.Azure.Tests;

// The demo data is fictional, row by row (claim C-006): in every seed file a demo install loads, each ID is one of the
// made-up IDs, each link points at an example.org address, and no text holds an email address. Names cannot be checked
// this way: the author made them up.
public sealed class DemoEstateContentTests
{
    private static readonly Regex Id = new("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.CultureInvariant);
    private static readonly Regex Link = new("\\b(?:https?|ftp)://([^/\\s?#\"]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Mail = new("[\\w.+-]+@[\\w-]+(?:\\.[\\w-]+)+", RegexOptions.CultureInvariant);

    [Theory]
    [InlineData("demo-estate.json", "rows", 900)]
    [InlineData("demo-history.json", "rows", 100)]
    [InlineData("demo-inventory.json", "items", 1)]
    [InlineData("demo-personas.json", "personas", 10)]
    [InlineData("demo-binding.patch.json", null, 0)]
    public void EveryRowHoldsOnlyMadeUpIdsExampleLinksAndNoEmailAddress(string file, string? list, int atLeast)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Adapter, "seed", file)));
        if (list != null)
        {
            Assert.True(document.RootElement.GetProperty(list).GetArrayLength() >= atLeast);
        }

        var wrong = new List<string>();
        foreach ((string path, string text) in Texts(document.RootElement, file))
        {
            wrong.AddRange(Id.Matches(text).Where(m => !MadeUp(m.Value)).Select(m => path + ": the ID " + m.Value));
            wrong.AddRange(Link.Matches(text).Where(m => !Host(m).EndsWith(".example.org", StringComparison.OrdinalIgnoreCase)).Select(m => path + ": the link to " + Host(m)));
            wrong.AddRange(Mail.Matches(text).Select(m => path + ": the address " + m.Value));
        }

        Assert.Empty(wrong);
    }

    // A made-up ID: one under the demo's own prefix, or an all-zero one such as an environment ID in a resource ID.
    private static bool MadeUp(string id) => ProductDemo.IsFictionalId(id) || id.StartsWith("00000000-0000-0000-0000-", StringComparison.Ordinal);

    // The host without a port or a name before an @, so neither hides another host.
    private static string Host(Match link) => link.Groups[1].Value.Split('@').Last().Split(':')[0];

    // Every string of the file, member names included, with its path.
    private static IEnumerable<(string Path, string Text)> Texts(JsonElement node, string path)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.String:
                yield return (path, node.GetString()!);
                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (JsonElement item in node.EnumerateArray())
                {
                    foreach ((string, string) found in Texts(item, path + "[" + index + "]"))
                    {
                        yield return found;
                    }

                    index++;
                }

                break;
            case JsonValueKind.Object:
                foreach (JsonProperty member in node.EnumerateObject())
                {
                    yield return (path, member.Name);
                    foreach ((string, string) found in Texts(member.Value, path + "." + member.Name))
                    {
                        yield return found;
                    }
                }

                break;
        }
    }
}
