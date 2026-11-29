using System;
using System.Collections.Generic;
using System.Linq;
using Product.Engine.Configuration.Json;
using Product.Engine.Configuration.Model;
using Product.Engine.Configuration.Validation.Rules;
using Product.Engine.Core.Reasons;

namespace Product.Engine.Configuration.Validation.Checks;

// Engine check tier.rows-missing (a proposal of the build, document 21, B21-12), a warning: a tier has none of the tier-scoped
// rows a lower tier has. Tiers are configuration rows, and the engine runs any number of them, but a tier added alone
// borrows nothing from the others. V23 already reports the gate policies it lacks (an error) and V29 the review cadences
// (a warning); this check names the rest, so a configuration admin learns what a new tier needs before submit:
// approval rules, decision rights, documentation requirements, gate requirements, separation rules, and an answer to a
// tier question that implies it (without one, OP-01 never computes the tier from answers).
// The comparison is with lower tiers only: a higher tier usually asks more than a lower one, and the lowest tier may ask
// nothing of its own (Balanced's tier 1 has no approval rule of its own). Rows with no tier apply at every tier and never
// count here. A warning never blocks a draft.
public sealed class TierRowsMissingCheck : EngineCheck, IContentRule
{
    public static readonly TierRowsMissingCheck Instance = new();

    // The tier-scoped entities the check reads, with the field that names the tier, in the order the message lists them.
    private static readonly (string Entity, string Field, string Plural)[] Scoped =
    {
        ("approval-rule", "tierKey", "approval rules"),
        ("decision-right", "tierKey", "decision rights"),
        ("documentation-requirement", "tierKey", "documentation requirements"),
        ("gate-requirement", "tierKey", "gate requirements"),
        ("separation-rule", "tierKey", "separation rules"),
        ("tier-answer-option", "impliedTierKey", "tier answers that imply it"),
    };

    private TierRowsMissingCheck()
        : base(ReasonCodes.TierRowsMissing, "A tier has the tier-scoped rows its lower tiers have")
    {
    }

    public void Check(ValidationContext context, ValidationIssues issues)
    {
        ConfigurationContent content = context.Content;
        var tiers = new List<(ContentRow Row, decimal Rank)>();
        foreach (ContentRow tier in RowFacts.Active(content, "tier"))
        {
            // V12 reports a tier without a whole-number rank.
            if (RowFacts.TryNumber(JsonNodes.Get(tier.Node, "rank"), out decimal rank))
            {
                tiers.Add((tier, rank));
            }
        }

        if (tiers.Count < 2)
        {
            return;
        }

        // For each entity: how many active rows name each tier.
        var named = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        foreach ((string entity, string field, string _) in Scoped)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ContentRow row in RowFacts.Active(content, entity))
            {
                if (entity == "tier-answer-option" && RowFacts.FindActive(content, "tier-question", row.ParentKey) == null)
                {
                    continue;
                }

                string? tierKey = RowFacts.Text(row, field);
                if (tierKey != null)
                {
                    counts[tierKey] = counts.TryGetValue(tierKey, out int n) ? n + 1 : 1;
                }
            }

            named[entity] = counts;
        }

        foreach ((ContentRow tier, decimal rank) in tiers.OrderBy(t => t.Rank))
        {
            var lacks = new List<string>();
            foreach ((string entity, string _, string plural) in Scoped)
            {
                Dictionary<string, int> counts = named[entity];
                if (counts.ContainsKey(tier.KeyPath))
                {
                    continue;
                }

                // The nearest lower tier that has rows of this entity.
                ContentRow? lower = tiers.Where(t => t.Rank < rank && counts.ContainsKey(t.Row.KeyPath)).OrderByDescending(t => t.Rank).Select(t => t.Row).FirstOrDefault();
                if (lower != null)
                {
                    lacks.Add(plural + " (tier " + Q(lower.KeyPath) + " has " + counts[lower.KeyPath] + ")");
                }
            }

            if (lacks.Count == 0)
            {
                continue;
            }

            // The tier is named by its label, as people read it (QA of wave 5); a tier without one by its key.
            string name = RowFacts.Text(tier, "label") is string label && label.Trim().Length > 0 ? label.Trim() : "Tier " + Q(tier.KeyPath);
            issues.Add(Issue(
                name + " has none of these rows of its own, which a lower tier has: " + string.Join(", ", lacks)
                + ". Add the rows the tier needs (a copy of the lower tier's rows is a start), and an answer that implies it, or retire the tier."
                + " Gate policies (V23) and review cadences (V29) are checked on their own.",
                "tier",
                tier.KeyPath,
                tier.Pointer));
        }
    }
}
