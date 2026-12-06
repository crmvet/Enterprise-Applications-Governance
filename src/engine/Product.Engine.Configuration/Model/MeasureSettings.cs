using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace Product.Engine.Configuration.Model;

// The measure targets and the slide-back signal thresholds as configuration rows (document 21, section 3.6; document 24,
// B24-22; playbook chapters 17 and 19). Two C04 Setting rows of value type json hold them, so the sponsor's targets and
// the thresholds change through a configuration change and an accepted decision like any other rule:
// - measure-targets: { "<measure key>": <number or null> }. A measure with no member, or null, has no target yet; the
//   playbook says to measure first and then agree a target, so Balanced ships an empty object.
// - signal-thresholds: { "<signal key>": { "<parameter>": <number> } }, the numbers of the signals that have one. A signal
//   with no member keeps the playbook's default.
// - health-thresholds (wave 8, W8-05-7): { "<health signal key>": { "green": <number>, "red": <number> } }, the bounds the
//   health board (get_health) colours a cell by. A signal with no member, or a bound left out, has none: a measure's target
//   from measure-targets stands in for green where the signal is a measure, and no bound is ever hard coded. The presets
//   ship an empty object, as for the targets: measure first, then agree.
// V38 checks the three shapes against the keys below, and get_measures and get_health read them. The keys are the product's
// own (the nine default measures, the ten signals of chapter 17 and the nine health signals), so a typo is refused when the
// draft is validated.
public static class MeasureSettings
{
    public const string TargetsSetting = "measure-targets";

    public const string ThresholdsSetting = "signal-thresholds";

    public const string HealthThresholdsSetting = "health-thresholds";

    // The largest bound a count signal of health-thresholds takes (wave 8 security review S8-01, plan section 13, W8-05-19).
    // get_health scales a count bound by the number of top-level rows for the estate row; no estate holds a million open
    // items of one kind in one portfolio, and the cap keeps that product far inside decimal's range.
    public const decimal HealthCountBoundMax = 1_000_000m;

    // The nine signals of the health board (W8-05-5), in its column order, with the unit and the healthy direction each is
    // judged by: a percent is at most 100; for an "up" signal red sits at or below green, for a "down" signal above it.
    public static readonly IReadOnlyList<string> HealthSignalKeys = new ReadOnlyCollection<string>(new[]
    {
        "owner-coverage", "deputies", "reviews-overdue", "approvals-expiring", "documents-current",
        "share-registered", "flags-open", "owners-leaving", "slide-back-signals",
    });

    public static readonly IReadOnlyDictionary<string, (string Unit, string Healthy)> HealthSignalShapes =
        new ReadOnlyDictionary<string, (string Unit, string Healthy)>(new Dictionary<string, (string Unit, string Healthy)>(StringComparer.Ordinal)
        {
            ["owner-coverage"] = ("percent", "up"),
            ["deputies"] = ("count", "down"),
            ["reviews-overdue"] = ("count", "down"),
            ["approvals-expiring"] = ("count", "down"),
            ["documents-current"] = ("percent", "up"),
            ["share-registered"] = ("percent", "up"),
            ["flags-open"] = ("count", "down"),
            ["owners-leaving"] = ("count", "down"),
            ["slide-back-signals"] = ("count", "down"),
        });

    // The measures get_measures computes, in its order. slide-back-signals counts the signals that fire, so its target is
    // a count (0 means quiet).
    public static readonly IReadOnlyList<string> MeasureKeys = new ReadOnlyCollection<string>(new[]
    {
        "lead-time", "share-registered", "owner-coverage", "decisions-on-time", "standard-change-share",
        "deployments-on-record", "documents-current", "ai-work-accepted", "slide-back-signals",
    });

    // The ten signals of chapter 17, by number.
    public static readonly IReadOnlyList<string> SignalKeys = new ReadOnlyCollection<string>(new[]
    {
        "changes-wait-for-a-meeting", "environments-by-ticket", "gap-check-stale", "registered-late", "configuration-not-kept",
        "unsanctioned-ai", "tool-rebuilt", "no-human-approver", "documents-slipping", "access-drift",
    });

    // The numbers a signal's threshold takes, with the playbook's default for each. Signals that fire on any row have no
    // number; the configuration-not-kept signal reads the configuration-review-days setting.
    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, decimal>> ThresholdDefaults =
        new ReadOnlyDictionary<string, IReadOnlyDictionary<string, decimal>>(new Dictionary<string, IReadOnlyDictionary<string, decimal>>(StringComparer.Ordinal)
        {
            ["changes-wait-for-a-meeting"] = Numbers(("emergencySharePercent", 20m), ("standardShareDropPoints", 10m)),
            ["gap-check-stale"] = Numbers(("days", 30m)),
            ["documents-slipping"] = Numbers(("percent", 20m)),
        });

    // The problems with a measure-targets value, or none. Each is a sentence that ends with its fix.
    public static IEnumerable<string> TargetProblems(IEnumerable<KeyValuePair<string, decimal?>> members)
    {
        foreach (KeyValuePair<string, decimal?> member in members)
        {
            if (!MeasureKeys.Contains(member.Key, StringComparer.Ordinal))
            {
                yield return "names the measure `" + member.Key + "`, which is not one of " + string.Join(", ", MeasureKeys.Select(k => "`" + k + "`")) + ". Use one of them";
            }
            else if (member.Value.HasValue && member.Value.Value < 0)
            {
                yield return "gives `" + member.Key + "` the target " + member.Value.Value + ". A target is a number of zero or more, or null for no target";
            }
        }
    }

    // The problems with one signal's member of a signal-thresholds value, or none.
    public static IEnumerable<string> ThresholdProblems(string signalKey, IEnumerable<KeyValuePair<string, decimal?>> parameters)
    {
        if (!ThresholdDefaults.TryGetValue(signalKey, out IReadOnlyDictionary<string, decimal>? known))
        {
            yield return "names the signal `" + signalKey + "`, which has no threshold number. Use one of " + string.Join(", ", ThresholdDefaults.Keys.Select(k => "`" + k + "`"));
            yield break;
        }

        foreach (KeyValuePair<string, decimal?> parameter in parameters)
        {
            if (!known.ContainsKey(parameter.Key))
            {
                yield return "gives `" + signalKey + "` the number `" + parameter.Key + "`, which it does not take. Use " + string.Join(" or ", known.Keys.Select(k => "`" + k + "`"));
            }
            else if (!parameter.Value.HasValue || parameter.Value.Value < 0)
            {
                yield return "gives `" + signalKey + "." + parameter.Key + "` no number of zero or more. Give it a number";
            }
        }
    }

    // The problems with one signal's member of a health-thresholds value, or none: a known key, only green and red, each a
    // number of zero or more (a percent at most 100, a count at most HealthCountBoundMax), and red on the unhealthy side of green.
    public static IEnumerable<string> HealthThresholdProblems(string signalKey, IEnumerable<KeyValuePair<string, decimal?>> bounds)
    {
        if (!HealthSignalShapes.TryGetValue(signalKey, out (string Unit, string Healthy) shape))
        {
            yield return "names the health signal `" + signalKey + "`, which is not one of " + string.Join(", ", HealthSignalKeys.Select(k => "`" + k + "`")) + ". Use one of them";
            yield break;
        }

        decimal? green = null;
        decimal? red = null;
        foreach (KeyValuePair<string, decimal?> bound in bounds)
        {
            if (bound.Key != "green" && bound.Key != "red")
            {
                yield return "gives `" + signalKey + "` the bound `" + bound.Key + "`, which it does not take. Use `green` or `red`";
            }
            else if (!bound.Value.HasValue || bound.Value.Value < 0)
            {
                yield return "gives `" + signalKey + "." + bound.Key + "` no number of zero or more. Give it a number";
            }
            else if (shape.Unit == "percent" && bound.Value.Value > 100)
            {
                yield return "gives `" + signalKey + "." + bound.Key + "` the percent " + bound.Value.Value + ". A percent is at most 100";
            }
            else if (shape.Unit == "count" && bound.Value.Value > HealthCountBoundMax)
            {
                yield return "gives `" + signalKey + "." + bound.Key + "` the count " + bound.Value.Value + ". A count bound is at most 1,000,000";
            }
            else if (bound.Key == "green")
            {
                green = bound.Value;
            }
            else
            {
                red = bound.Value;
            }
        }

        if (green.HasValue && red.HasValue)
        {
            if (shape.Healthy == "up" && red.Value > green.Value)
            {
                yield return "gives `" + signalKey + "` red " + red.Value + " above green " + green.Value + ". Higher is healthier for this signal, so red is at or below green";
            }
            else if (shape.Healthy == "down" && red.Value <= green.Value)
            {
                yield return "gives `" + signalKey + "` red " + red.Value + " at or below green " + green.Value + ". Lower is healthier for this signal, so red is above green";
            }
        }
    }

    private static IReadOnlyDictionary<string, decimal> Numbers(params (string Name, decimal Value)[] values)
    {
        return new ReadOnlyDictionary<string, decimal>(values.ToDictionary(v => v.Name, v => v.Value, StringComparer.Ordinal));
    }
}
