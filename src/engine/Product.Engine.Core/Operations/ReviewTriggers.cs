using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Reasons;
using Product.Engine.Core.Snapshots;

namespace Product.Engine.Core.Operations;

// One review type the counted tier answers name (C10 Triggers Json), for the configured review trigger (document 23, P04
// step 1; document 25, B25-26).
public sealed class TriggeredReview
{
    public TriggeredReview(string reviewTypeKey, IEnumerable<TierAnswer> answers, string? dueReviewId, bool skipped)
    {
        ReviewTypeKey = reviewTypeKey ?? throw new ArgumentNullException(nameof(reviewTypeKey));
        Answers = new ReadOnlyCollection<TierAnswer>((answers ?? throw new ArgumentNullException(nameof(answers))).OrderBy(a => a.QuestionKey, StringComparer.Ordinal).ToList());
        DueReviewId = dueReviewId;
        Skipped = skipped;
    }

    public string ReviewTypeKey { get; }

    // The counted answers that name the review type, by question key.
    public IReadOnlyList<TierAnswer> Answers { get; }

    // A review of this type still due on the application: it is reused and nothing new is written.
    public string? DueReviewId { get; }

    // The review type is retired or unknown in the configuration in force: no review of it opens (review.trigger-skipped).
    public bool Skipped { get; }

    // True when the trigger opens a new review of this type.
    public bool Opens => !Skipped && DueReviewId == null;
}

// The configured review trigger (document 23, P04 step 1; document 21, C10 Triggers Json and C24 Review Type): when a
// decision that fixes an application's tier answers is accepted, each review type a counted answer names opens one review
// of that type, unless one is still due. Answers count as OP-01 counts them: an answer to an active question that applies
// to the application kind, with an active answer option. The runtime and the guard both read the plan, so the IDs the
// runtime gives the new reviews match the reviews the guard opens.
public static class ReviewTriggers
{
    // Every review type the counted answers name, sorted by key. answersJson is the tier assessment's Answers Json (a list
    // of { questionKey, answerKey }); dueReviews are the application's due reviews, each with its id and reviewType.
    public static IReadOnlyList<TriggeredReview> Plan(ConfigurationSnapshot snapshot, string? applicationKindKey, JsonTreeNode? answersJson, IEnumerable<JsonTreeNode>? dueReviews)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        var byType = new SortedDictionary<string, List<TierAnswer>>(StringComparer.Ordinal);
        foreach (TierAnswer answer in Counted(snapshot, applicationKindKey, answersJson))
        {
            SnapshotRow option = SnapshotRead.Find(snapshot, "tier-answer-option", answer.KeyPath)!;
            foreach (string type in SnapshotRead.Strings(SnapshotRead.Node(option, "triggers"), "reviewTypeKeys"))
            {
                if (!byType.TryGetValue(type, out List<TierAnswer>? answers))
                {
                    answers = new List<TierAnswer>();
                    byType.Add(type, answers);
                }

                if (!answers.Any(a => a.KeyPath == answer.KeyPath))
                {
                    answers.Add(answer);
                }
            }
        }

        List<JsonTreeNode> due = (dueReviews ?? Enumerable.Empty<JsonTreeNode>()).ToList();
        return byType.Select(t =>
        {
            bool skipped = !ConfigurationKey.IsValid(t.Key) || SnapshotRead.FindActive(snapshot, "review-type", t.Key) == null;
            string? open = skipped ? null : due
                .Where(r => string.Equals(Text(r, "reviewType"), t.Key, StringComparison.Ordinal) && (Text(r, "statusMeaning") ?? "due") == "due")
                .Select(r => Text(r, "id"))
                .Where(id => id != null)
                .OrderBy(id => id, StringComparer.Ordinal)
                .FirstOrDefault();
            return new TriggeredReview(t.Key, t.Value, open, skipped);
        }).ToList();
    }

    // The due date of a review the trigger opens: the person's day (or the UTC day of the moment) plus the setting
    // review-request-due-days, as a requested review falls due (14 days when a configuration lacks the setting).
    public static string DueOn(ConfigurationSnapshot snapshot, DateTime asOfUtc, string? personDay)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        DateTime today = personDay != null && DateTime.TryParseExact(personDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day)
            ? day.Date
            : asOfUtc.Date;
        long days = EngineKeys.ReviewRequestDueDaysDefault;
        SnapshotRow? setting = SnapshotRead.FindActive(snapshot, "setting", EngineKeys.ReviewRequestDueDays);
        JsonTreeNode? value = setting == null ? null : SnapshotRead.Node(setting, "value");
        if (value != null && value.Kind == JsonTreeKind.Number && value.TryGetDecimal(out decimal number))
        {
            days = (long)Math.Max(0m, Math.Min(number, 3650m));
        }

        return today.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    // The review's Description: the question and answer labels that opened it, configuration text only, such as
    // "Opened by the rules: Sensitive data: Restricted."
    public static string Description(ConfigurationSnapshot snapshot, TriggeredReview review)
    {
        if (snapshot == null)
        {
            throw new ArgumentNullException(nameof(snapshot));
        }

        if (review == null)
        {
            throw new ArgumentNullException(nameof(review));
        }

        IEnumerable<string> parts = review.Answers.Select(a =>
            Label(SnapshotRead.Find(snapshot, "tier-question", a.QuestionKey), a.QuestionKey) + ": " + Label(SnapshotRead.Find(snapshot, "tier-answer-option", a.KeyPath), a.AnswerKey));
        return "Opened by the rules: " + string.Join("; ", parts) + ".";
    }

    // The answers OP-01 counts: to an active question that applies to the kind (a question for every kind when the kind is
    // not known), with an active answer option. An answer the configuration does not hold is left out.
    private static IEnumerable<TierAnswer> Counted(ConfigurationSnapshot snapshot, string? kind, JsonTreeNode? answersJson)
    {
        if (answersJson == null || answersJson.Kind != JsonTreeKind.Array)
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonTreeNode item in answersJson.Items)
        {
            string? question = Text(item, "questionKey");
            string? answer = Text(item, "answerKey");
            if (question == null || answer == null || !ConfigurationKey.IsValid(question) || !ConfigurationKey.IsValid(answer) || !seen.Add(question))
            {
                continue;
            }

            SnapshotRow? row = SnapshotRead.FindActive(snapshot, "tier-question", question);
            SnapshotRow? option = SnapshotRead.Find(snapshot, "tier-answer-option", question + "/" + answer);
            if (row == null || option == null || !option.IsActive)
            {
                continue;
            }

            IReadOnlyList<string> kinds = SnapshotRead.Strings(row, "appliesToKindKeys");
            if (kinds.Count > 0 && (kind == null || !kinds.Contains(kind, StringComparer.Ordinal)))
            {
                continue;
            }

            yield return new TierAnswer(question, answer);
        }
    }

    private static string Label(SnapshotRow? row, string fallback)
    {
        string? label = row == null ? null : SnapshotRead.Text(row, "label");
        return string.IsNullOrWhiteSpace(label) ? fallback : label!.Trim();
    }

    private static string? Text(JsonTreeNode node, string member)
    {
        return node.Kind == JsonTreeKind.Object && node.TryGetMember(member, out JsonTreeNode? value) && value.Kind == JsonTreeKind.String && value.GetString().Length > 0 ? value.GetString() : null;
    }
}

public static partial class WriteGuardOperation
{
    private sealed partial class GuardRun
    {
        // ---- The configured review trigger (document 23, P04 step 1; document 25, B25-26) ----

        // After an accepted decision that fixes an application's tier answers: a tier decision about a registered
        // application, or an accepted intake that registers an application with its tier assessment. Each review type a
        // counted answer names opens one review (effect open-review, engine-nested, in the same transaction): Trigger tier
        // answer trigger, due the person's day plus review-request-due-days, routed to the review type's assigned role, as a
        // requested review is. A type with a due review on the application is reused and nothing new is written. A retired or
        // unknown type is skipped with review.trigger-skipped: the engine never falls back to another (document 21, rule
        // 8). Each review the trigger opens or finds open has one Audit Entry, operation review-triggered, naming the
        // decision, the review and the answer keys. Answers on a draft open nothing: only the acceptance does, so an AI
        // client cannot open reviews by answering.
        private void TriggeredReviews(SubjectPlan plan, string type, string outcome)
        {
            JsonTreeNode? assessment = plan.Facts.TierAssessment;
            if (assessment == null)
            {
                return;
            }

            if (type == EngineKeys.TierDecisionType)
            {
                JsonTreeNode? app = plan.Facts.Application;
                if (app == null || !string.Equals(Text(app, "statusMeaning"), "registered", StringComparison.Ordinal))
                {
                    return;
                }

                OpenTriggeredReviews(plan, RowIdOf(app), assessment, Text(app, "applicationKind"));
            }
            else if (type == EngineKeys.IntakeDecisionType && outcome == EngineKeys.IntakeAcceptOutcome)
            {
                string? appId = plan.NewApplicationId ?? plan.RegisteredDraftId;
                if (appId == null)
                {
                    return;
                }

                OpenTriggeredReviews(plan, appId, assessment, Text(plan.Facts.Intake, "proposedKind") ?? Text(plan.Facts.Application, "applicationKind"));
            }
        }

        private void OpenTriggeredReviews(SubjectPlan plan, string appId, JsonTreeNode assessment, string? kind)
        {
            IEnumerable<JsonTreeNode> due = plan.Facts.DueReviews.Where(r => Text(r, "businessApplication") == null || string.Equals(Text(r, "businessApplication"), appId, StringComparison.OrdinalIgnoreCase));
            IReadOnlyList<TriggeredReview> triggered = ReviewTriggers.Plan(_snapshot, kind, assessment.TryGetMember("answersJson", out JsonTreeNode? answers) ? answers : null, due);
            if (triggered.Count == 0)
            {
                return;
            }

            string dueOn = ReviewTriggers.DueOn(_snapshot, _context.AsOfUtc, plan.Facts.PersonDay);
            foreach (TriggeredReview review in triggered)
            {
                JsonTreeNode answerKeys = JsonTreeNode.CreateArray(review.Answers.Select(a => JsonTreeNode.FromString(a.KeyPath)));
                if (review.Skipped)
                {
                    Warn(
                        ReasonCodes.ReviewTriggerSkipped,
                        "The tier answer " + string.Join(", ", review.Answers.Select(a => Quote(a.KeyPath))) + " names review type " + Quote(review.ReviewTypeKey)
                        + ", which is not an active review type in the configuration in force, so no review of it opened.",
                        review.ReviewTypeKey);
                    continue;
                }

                SnapshotRow type = SnapshotRead.FindActive(_snapshot, "review-type", review.ReviewTypeKey)!;
                _trace.Add(new RuleTrace("Review Type", type.KeyPath, RuleTraceRole.Matched));
                if (review.DueReviewId != null)
                {
                    _effects.Add(Audit("review-triggered", "Review", review.DueReviewId, Columns(
                        ("basisDecision", JsonTreeNode.FromString(plan.DecisionId)),
                        ("reviewType", JsonTreeNode.FromString(review.ReviewTypeKey)),
                        ("answers", answerKeys),
                        ("foundOpen", JsonTreeNode.True))));
                    continue;
                }

                string id = plan.NextNewRowId() ?? throw OperationStop.Input(ReasonCodes.InputRequired, "facts.subject.newRowIds must give an ID for each review the tier answers open.");
                _effects.Add(new PlannedEffect(EffectKind.OpenReview, "Review", WriteOperation.Create, id, null, Columns(
                    ("businessApplication", JsonTreeNode.FromString(appId)),
                    ("reviewType", JsonTreeNode.FromString(review.ReviewTypeKey)),
                    ("status", JsonTreeNode.FromString(DefaultStatus("review", "due"))),
                    ("trigger", JsonTreeNode.FromString(EngineKeys.TierAnswerTrigger)),
                    ("dueOn", JsonTreeNode.FromString(dueOn)),
                    ("description", JsonTreeNode.FromString(ReviewTriggers.Description(_snapshot, review))))));
                _effects.Add(Audit("review-triggered", "Review", id, Columns(
                    ("basisDecision", JsonTreeNode.FromString(plan.DecisionId)),
                    ("reviewType", JsonTreeNode.FromString(review.ReviewTypeKey)),
                    ("answers", answerKeys),
                    ("foundOpen", JsonTreeNode.False))));
            }
        }
    }
}
