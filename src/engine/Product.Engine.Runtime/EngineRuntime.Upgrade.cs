using System;
using System.Linq;
using Product.Engine.Configuration.Composition;
using Product.Engine.Configuration.Patches;
using Product.Engine.Configuration.Snapshots;
using Product.Engine.Configuration.Upgrades;
using Product.Engine.Configuration.Validation;
using Product.Engine.Core;
using Product.Engine.Core.Canonical;
using Product.Engine.Core.Contract;
using Product.Engine.Core.Operations;
using Product.Engine.Core.Reasons;
using Product.Engine.Runtime.Callers;
using Product.Engine.Runtime.Snapshots;

namespace Product.Engine.Runtime;

public sealed partial class EngineRuntime
{
    // The upgrade draft of a product release (document 21, section 4.9; B21-12). The engine compares
    // the seed the version in force came from, the seed this build ships for the same presets, and the version in force
    // (UpgradePlanner), and proposes the result as one Configuration Draft it creates itself: actor kind engine, draft
    // reason upgrade, validated in draft mode. Nothing is accepted on its own: configuration admins submit and accept the
    // draft like any change, and a client's local changes are kept and listed.
    //
    // Only the engine's own caller (CallerIdentity.Engine, which the host builds in process for its upgrade-configuration
    // command) reaches it; no MCP tool and no route calls it, and the guard refuses the draft reason from any other actor.
    // The seeds are bundles ({ schemaVersion, manifest, entities }) composed as working sets, every row stamped with its
    // origin; oldSeedBundle is null for a store that kept no seed (the compare then reads Origin). A dry run plans and
    // validates, then rolls back. With nothing to change, no draft is created.
    //
    // The payload: { created, configurationDraftId, dryRun, isValid, errorCount, warningCount, changeSummary, plan }.
    public RuntimeOutcome ProposeUpgrade(CallerIdentity caller, JsonTreeNode? oldSeedBundle, JsonTreeNode newSeedBundle, bool dryRun = false)
    {
        if (caller == null)
        {
            throw new ArgumentNullException(nameof(caller));
        }

        if (newSeedBundle == null)
        {
            throw new ArgumentNullException(nameof(newSeedBundle));
        }

        return Run(caller, SnapshotPurpose.Write, call => ProposeUpgradeIn(call, oldSeedBundle, newSeedBundle, dryRun));
    }

    private CallAnswer ProposeUpgradeIn(RuntimeCall call, JsonTreeNode? oldSeedBundle, JsonTreeNode newSeedBundle, bool dryRun)
    {
        if (call.Caller.Entry != CallerEntry.Engine || call.Actor.ActorKind != ActorKindMeaning.Engine)
        {
            throw CallFailure.Of(OperationOutcomes.Refused, ReasonCodes.ConfigUpgradeEngineOnly, "Only the engine proposes an upgrade draft, from the upgrade-configuration command. The caller is " + EngineContract.ActorKindMeanings.ToWire(call.Actor.ActorKind) + ".", "Configuration Draft", null);
        }

        call.DryRun = dryRun;
        CompiledSnapshot active = call.Snapshot;
        UpgradePlan plan;
        try
        {
            plan = UpgradePlanner.Plan(oldSeedBundle, newSeedBundle, active.ContentJson, active.VersionNumber);
        }
        catch (ArgumentException e)
        {
            throw CallFailure.Of(OperationOutcomes.InvalidInput, ReasonCodes.InputMalformed, "The seed bundles cannot be compared: " + e.Message, "Configuration Draft", null);
        }

        call.Results["upgrade-plan"] = plan.ToJson();
        if (!plan.HasChanges)
        {
            return new CallAnswer(RuntimeOutcome.Allowed, null, false, UpgradePayload(plan, null, dryRun, null), dryRun: dryRun);
        }

        ConfigurationPatch patch = ConfigurationPatch.FromDocument(plan.PatchDocument, PatchKind.Draft, "upgrade draft");
        ContentSource inForce = ContentSource.Bundle(active.ContentJson, "version " + active.VersionNumber);
        var facts = new ValidationFacts(
            validatedOn: call.AsOfUtc,
            baseVersionNumber: active.VersionNumber,
            activeVersionNumber: active.VersionNumber,
            approvalRulesVersionNumber: active.VersionNumber,
            principalKinds: PrincipalKinds(call.Tx));
        ValidationOutcome validation = _validator.Validate(new ValidationRequest(
            inForce.WithPatch(patch),
            ValidationMode.Draft,
            inForce,
            null,
            active.ConfigurationSetKey,
            active.VersionNumber + 1,
            facts));
        call.Results["OP-09"] = RuntimeJson.Object(("outcome", JsonTreeNode.FromString(validation.Outcome)), ("payload", validation.Report.ToJson()));
        if (validation.Outcome == OperationOutcomes.InvalidInput)
        {
            ValidationIssue problem = validation.InputProblem ?? new ValidationIssue(null, ReasonCodes.InputMalformed, ReasonSeverity.Error, "The upgrade draft cannot be composed.", null, null, null);
            throw new CallFailure(OperationOutcomes.InvalidInput, new[] { problem.Reason });
        }

        ValidationReport report = validation.Report;
        call.AddReasons(report.Reasons.Where(r => r.Severity != ReasonSeverity.Info).Select(r => r.Severity == ReasonSeverity.Error ? new Reason(r.Code, ReasonSeverity.Warning, r.Message, r.Entity, r.Ref) : r));
        long? expiryDays = SettingNumber(active, "draft-expiry-days");
        JsonTreeNode after = RuntimeJson.Object(
            ("changeJson", plan.PatchDocument),
            ("proposalRationale", JsonTreeNode.FromString(plan.Rationale)),
            ("configurationSet", JsonTreeNode.FromString(active.ConfigurationSetKey)),
            ("draftStatus", JsonTreeNode.FromString(EngineContract.DraftStatusMeanings.ToWire(DraftStatusMeaning.Draft))),
            ("baseVersionNumber", JsonTreeNode.FromInt64(active.VersionNumber)),
            ("validationJson", report.ToJson()),
            ("changeSummary", JsonTreeNode.FromString(string.Join("\n", report.ChangeSummary))),
            ("instructedBy", JsonTreeNode.FromString(call.Actor.PrincipalId)),
            ("expiresOn", expiryDays.HasValue ? JsonTreeNode.FromUtcDateTime(call.AsOfUtc.AddDays(expiryDays.Value)) : null));
        WriteStep step = GuardedWrite(call, new WriteSpec("configuration-draft", WriteOperation.Create)
        {
            After = after,
            Nested = true,
            DraftReason = EngineKeys.UpgradeDraftReason,
        })!;
        JsonTreeNode payload = UpgradePayload(plan, report, dryRun, dryRun ? null : step.RowId);
        WriteAudit(call, active, "Configuration Draft", step.RowId, "configuration-upgrade-proposed", RuntimeJson.Object(
            ("summary", JsonTreeNode.FromString(plan.Summary)),
            ("counts", plan.ToJson().TryGetMember("counts", out JsonTreeNode? counts) ? counts : null),
            ("baseVersionNumber", JsonTreeNode.FromInt64(active.VersionNumber))), null, null);
        return new CallAnswer(RuntimeOutcome.Allowed, dryRun ? null : step.RowId, !dryRun, payload, dryRun: dryRun);
    }

    private static JsonTreeNode UpgradePayload(UpgradePlan plan, ValidationReport? report, bool dryRun, string? draftId)
    {
        return RuntimeJson.Object(
            ("created", JsonTreeNode.FromBoolean(draftId != null)),
            ("configurationDraftId", RuntimeJson.Text(draftId)),
            ("dryRun", JsonTreeNode.FromBoolean(dryRun)),
            ("isValid", report == null ? JsonTreeNode.Null : JsonTreeNode.FromBoolean(report.IsValid)),
            ("errorCount", JsonTreeNode.FromInt64(report?.ErrorCount ?? 0)),
            ("warningCount", JsonTreeNode.FromInt64(report?.WarningCount ?? 0)),
            ("changeSummary", RuntimeJson.Strings(report?.ChangeSummary ?? Array.Empty<string>())),
            ("plan", plan.ToJson()));
    }
}
