# fixtures

One JSON file per case at `fixtures/<operation>/<case>.json` (document 25, section 10). Fictional data only. Each file validates against `config/schema/fixture.schema.json`, but the replay records in `fixtures/replay/`, which validate against `config/schema/replay-record.schema.json` (section "fixtures/replay" below).

## Run them

```
cd src
dotnet engine/Product.Engine.Cli/bin/Release/net10.0/Product.Engine.Cli.dll run-fixtures fixtures
```

`node tools/ci.mjs` runs the same command as the `fixtures` check. The test project runs them too.
The runner needs no test framework. It prints PASS, FAIL or SKIP per fixture. Every operation is built, so no fixture is skipped.

How a fixture is judged:

1. The file must match the fixture schema, and `case` must match the file name.
2. The operation runs. An operation that is not built is skipped, not failed (today every operation is built).
3. `expected.outcome` must equal the outcome word.
4. `expected.payload` is matched as a subset, or exactly with `payloadMatch: exact`.
5. `expected.reasons` is matched by code, plus severity, entity, ref and ruleId when given. `reasonsMatch: exact` allows no other reason.
6. `expected.trace` is matched by entity, key and role. `traceMatch: includes` (the default) asks for at least these rows; `exact` allows no other row. Order does not matter.
7. `ruleIds` must hold: in a failing case (OP-09 `invalid`; rebase `conflict` or `invalid`) each listed rule reports an error; in a passing case (OP-09 `valid`; rebase `same-base` or `rebased`) none does.

## OP-09 fixtures

The case names start with the rule they break, such as `v07-retired-reference`. A case that ends in `-allowed` or `-valid` shows that the rule passes.

What the snapshot can be:

| Form | Meaning |
|---|---|
| `presetKey` and `overlays` | A full preset and overlays from `config/presets` or `fixtures/presets`. Overlays apply in order |
| `bundle` | A small snapshot written inline |
| `operations` | Draft operations applied after the preset or bundle. The preset alone is then the active version for the diff |
| `raw` | Any document. A raw patch document (`manifest.kind` patch) is a draft applied to `input.activeSnapshot`. Use it for a broken patch the fixture schema would refuse as inline operations, such as a bad key |

`input.mode` is `preset-build` (the default, V44 on), `draft` (a working set: every row gets an origin, and the result compiles to a snapshot) or `activation` (V34 and V42 run). `input.activeSnapshot` is the version to compare with (diff, V08, V16, V33, V34).

The facts OP-09 cannot read from the configuration:

| Field | Rule | Meaning |
|---|---|---|
| `context.asOfUtc` | V28 | The validation date. A workload grant expires at most `workload-grant-max-days` after it |
| `input.baseVersionNumber` | V42 | The version the draft started from. Without it, the raw patch's manifest gives it |
| `input.activeSnapshot.versionNumber` | V34, V42 | The active version (default 1). Without an active snapshot, the base version stands in |
| `facts.rowsInUse` | V08, V16 | Rows that operational records use, as `[{ "entity", "key" }]` |
| `facts.isRebased` | V42 | True when activation rebased the draft onto the active version |
| `facts.approvalRulesVersionNumber` | V34 | The version whose rules created the approvals of the change decision |
| `facts.principals` | V35 | The kind of each directory object, as `[{ "objectId", "principalKind" }]` |
| `facts.snapshotCharacterLimit` | V41 | The binding's limit for one snapshot. Default 1,048,576 (Dataverse) |

A case where a rule only warns ends in `-warning` (V24, V29, V37, and the engine checks `vocabulary.source` and `tier.rows-missing`). Its outcome is `valid`, and `expected.reasons` lists the warning.

### Engine checks beyond V44

Document 25, section 5.11 lists engine checks that have a reason code but no V-ID yet. Their issues carry no `ruleId`, so their cases cannot use `ruleIds`. Instead the case name starts with the reason code, dots written as dashes, and the case carries the tag `engine-check`. A test checks that each engine check has a failing case that reports its code and a passing case (ending in `-valid`) that does not.

| Reason code | Severity | Failing case | Passing case |
|---|---|---|---|
| `role.config-admin` | error | `role-config-admin-second-role` | `role-config-admin-valid` |
| `standard-model.type` | error | `standard-model-type-emergency` | `standard-model-type-valid` |
| `standard-model.condition-kind` | error | `standard-model-condition-kind-unknown` | `standard-model-condition-kind-valid` |
| `vocabulary.source` | warning | `vocabulary-source-missing-row-warning` | `vocabulary-source-valid` |
| `tier.rows-missing` | warning | `tier-rows-missing-gates-and-cadences-only-warning` | `tier-rows-missing-four-tiers-valid` |

`tier.rows-missing` is a proposal of the build (document 21, B21-12), not one of document 25's checks: a tier has none of the tier-scoped rows a lower tier has (approval rules, decision rights, documentation and gate requirements, separation rules, and an answer to a tier question that implies it). V23 already reports the gate policies a new tier lacks and V29 its review cadences, so the check leaves those out. It compares with lower tiers only, so the lowest tier may ask nothing of its own, and it never warns on a shipped preset.

`snapshot.schema-unsupported`, the fifth engine check, belongs to the snapshot compiler. The core tests cover it.

## Rebase fixtures

`fixtures/rebase/` holds the cases of document 21, section 4.5: a draft started from one version, and another version is active now. The operation name `rebase` and its outcome words are proposals of the fixture schema.

| Field | Meaning |
|---|---|
| `snapshot` | The active version, with its `versionNumber` |
| `input.baseSnapshot` | The version the draft started from, with its `versionNumber` |
| `input.draft` | The draft patch. Its manifest names the base version |
| `facts`, `context.asOfUtc` | The OP-09 facts the revalidation reads, as for OP-09 |

| Outcome | Meaning |
|---|---|
| `same-base` | The draft starts from the active version. Validated again in activation mode; it may activate |
| `rebased` | The base moved and no operation overlaps. The operations were re-applied to the active version and the result is valid. The payload holds the patch as applied, the updated diff and `diffChanged` |
| `invalid` | No overlap, but the result fails OP-09, so it cannot activate |
| `conflict` | An operation touches a row that changed in between. Refused with V42 (`config.base-moved`), one reason per overlapping row |
| `invalid-input` | The request cannot be judged, such as a base version above the active one |

What an operation touches: its own entity and key; the rows a wildcard row of that key expanded into; for a child operation, its parent row; for an upsert of a parent, the child rows its values name; for a retire of a parent, every child row. Everything after the first goes beyond the literal wording of section 4.5. Each makes the rebase refuse more, never merge more.

## OP-01 to OP-05 fixtures

`fixtures/op-01` to `fixtures/op-05` hold the cases of document 25, sections 5.3 to 5.7 (part 1). The runner sends each through `OperationJson` in the engine core, the same wire path an adapter uses.

| Folder | Operation | Cases | Outcomes in the cases | Reason codes the cases expect |
|---|---|---|---|---|
| `op-01` | Evaluate tier | 15 | computed, incomplete, invalid-input, unavailable | `tier.incomplete`, `tier.proposed-lower`, `tier.question-options`, `tier.no-applicable-questions`, `snapshot.hash-mismatch`, `input.unknown-key`, `input.malformed` |
| `op-02` | Resolve required approvals | 24 | required, engine-accept, refused, invalid-input, unavailable | `decision.engine-accepted`, `standard-model.does-not-qualify`, `rule-group.ambiguous`, `approval-rule.consultation-only`, `decision-right.accountable`, `setting.locked-changed`, `input.required`, `input.unknown-key` |
| `op-03` | Evaluate approval status | 31 | satisfied, pending, rejected, expired, invalid-input, unavailable | every `approval.*` code of the approver kind rule and the separation test, `approval-rule.zero-count`, `input.required` |
| `op-04` | Evaluate gate decision | 30 | not-applicable, allow, warn, stop, allow-with-exception, invalid-input, unavailable | the four flag codes `gate.*`, `gate.emergency-exception`, `approval.separation-flagged`, `gate-policy.missing`, `gate-policy.coverage`, `gate-policy.emergency-rule`, `input.required`, `input.unknown-key` |
| `op-05` | Check change window | 11 | inside, outside, no-window, invalid-input | `window.outside`, `window.none`, `input.malformed` |

How these cases are built:

- **The snapshot** is a preset (with overlays and inline operations) or a bundle, composed as a working set and compiled, as activation leaves it in force. It is **not validated first**, so a case can hold a broken configuration and prove that the engine refuses and reports it (`unavailable`) instead of falling back (document 25, rule 10). OP-05 reads no configuration: its snapshot is `{ "none": true }`.
- **`input` and `facts`.** `input` is what the caller sends; `facts` is what the adapter fetches (document 25, section 3.3). The runner joins the two into the operation's wire input, and refuses a field given in both. The fixture schema keeps each field on its side: OP-02 `standardChange` (the OP-12 result); OP-03 `requiredApprovals`, `records`, `parties` and `acceptedExceptionDecisionTypeKeys`; OP-04 `allowedRouteKeys` and `change` (with the OP-14 result as `linkedAuthorization`). OP-01 and OP-05 fetch nothing. The core's wire readers are as strict as the schema: an unknown field is `input.malformed`.
- **Context.** `configurationVersion` and `snapshotHash` default to the compiled snapshot's. A case that gives another hash is refused with `snapshot.hash-mismatch`.
- **Error outcomes** follow document 25, section 7: `invalid-input` (an `input.*` code), `refused` (a rule refuses the request as asked: `standard-model.does-not-qualify`), and `unavailable` (a broken configuration at run time). Their payload is empty.
- **Two cases are unit tests instead,** because the fixture schema rightly refuses the broken value as an inline operation: a Minimum Count of 0 on an approval rule in OP-02 (`OperationTests.AZeroMinimumCountForcedIntoASnapshotIsRefusedAtRunTime`), and an unreadable snapshot schema version (the compiler; core tests). OP-03 has a zero-count fixture, because there the requirement arrives as a fact.
- **Working defaults.** Cases resting on an open question list it in `workingDefaults`: 4 (the instructing admin accepts their own AI's draft), 7 (AI-only code approvals) and 8 (the locked list).

## OP-06, OP-07, OP-10 and OP-11 fixtures

`fixtures/op-06`, `op-07`, `op-10` and `op-11` hold the cases of document 25, sections 5.8, 5.9 and 5.12 (part 2). They run the same way as the part 1 cases: through `OperationJson`, with `input` and `facts` joined by the runner and the snapshot compiled but not validated.

| Folder | Operation | Cases | Outcomes in the cases | Reason codes the cases expect |
|---|---|---|---|---|
| `op-06` | Evaluate documentation completeness | 23 (17 answers, 6 refusals) | complete, incomplete, invalid-input, unavailable | `documentation.missing`, `documentation.draft`, `documentation.stale`, `input.malformed`, `input.unknown-key`, `ref.unresolved`, `snapshot.hash-mismatch` |
| `op-07` | Evaluate gate readiness | 17 (13 answers, 4 refusals) | ready, not-ready, invalid-input, unavailable | the four `gate.requirement-*` codes, `gate.not-ready`, `input.required`, `input.unknown-key`, `snapshot.hash-mismatch` |
| `op-10` | Walk impact | 21 (15 answers, 6 refusals) | walked, invalid-input, unavailable | `impact.cycle-detected`, `impact.depth-capped`, `input.malformed`, `input.required`, `input.unknown-key`, `setting.required` |
| `op-11` | Compute due dates and reminders | 20 (14 answers, 6 refusals) | computed, invalid-input, unavailable | `review.no-cadence`, `reminder.no-rule`, `input.contract-value-unknown`, `input.malformed`, `input.required`, `input.unknown-key`, `rule-group.ambiguous` |

What each side holds:

| Operation | `input` (the caller) | `facts` (the adapter) |
|---|---|---|
| OP-06 | `applicationKindKey`, `tierKey` (absent while the application has no tier), `lifecycleStageKey` | `links`: the Document Links (O19). `status` is draft, current or stale; missing is computed, and a stored missing is refused |
| OP-07 | `gateKey`, `tierKey` (absent while there is no tier), `applicationKindKey` | `acceptedDecisionTypeKeys`, `documentation` (the OP-06 result, passed as it came), `doneReviewTypeKeys`, and two proposals: `assignedOwnerRoleKeys` (for owner-assigned) and `triggeredGateRequirementKeys` (C10 Triggers Json) |
| OP-10 | exactly one of `startApplicationId` and `startComponentId` (a proposal, after document 24, tool 7), `direction`, `maxDepth` | `edges`: the Dependency rows (O04), each to one application or one component |
| OP-11 | `subjectKind`, `dueOnUtc`, `doneOnUtc`, and for a review `reviewTypeKey` and `tierKey` | none |

Notes on the cases:

- **Missing is computed** (working default, 28 issue 16). `missing-computed-without-link` has no link at all, and the requirement is missing. `stored-missing-invalid-input` proves a stored missing is refused. The fixture schema allows `missing` in a link only so that case can exist.
- **The best link** is the newest link tied to the requirement, else the newest of the document type, by Last Updated On, then Last Checked On, then the smaller ID (`tied-link-wins-over-newer`, `newest-of-type-when-not-tied`, `tier-change-reuses-link-of-other-requirement`).
- **Stale** means stored current and past Last Checked On plus Freshness Days. A link never checked counts from Last Updated On, and a current link with neither date counts as stale (`never-checked-counts-from-update`, `current-without-dates-is-stale`): both are proposals.
- **The walk** is breadth first per direction, so a node is listed once per direction at its shortest depth, ties to the smaller ID. A loop is a real cycle among the nodes the walk saw, not just a node met twice: a diamond is no loop (`shortest-path-wins`). `truncatedAtDepth` says more lay beyond the depth; `impact.depth-capped` names the setting when the setting, not the request, set the depth.
- **Reminders** come from every active C26 rule of the subject kind, on whole UTC days: the first reminder Lead Days before the due date, repeats every Repeat Days, and the escalation on Escalate After Days past it, which replaces a reminder that falls on the same day. For a review, the cadence's lead and escalate days replace the rule's (`escalate-cadence-overrides-rule`). `reminderNumber` counts the rule's steps, so flows key on item, rule and number. Only today's actions are listed; `nextActionOnUtc` says when the next one falls.
- **Working defaults.** Four OP-07 cases count a current gate-relevant document and list question 9.

Three broken configurations are unit tests in `OperationPart2Tests.cs`, because the fixture schema rightly refuses them as inline operations: a gate requirement with two targets (`ref.exactly-one`), a stage without a stage rank (`shape.schema`) and a negative lead days (`value.range`).

## OP-12, OP-13 and OP-14 fixtures

`fixtures/op-12`, `op-13` and `op-14` hold the cases of document 25, sections 5.13 to 5.15 (part 3). They run the same way as the part 1 and part 2 cases: through `OperationJson`, with `input` and `facts` joined by the runner and the snapshot compiled but not validated.

| Folder | Operation | Cases | Outcomes in the cases | Reason codes the cases expect |
|---|---|---|---|---|
| `op-12` | Evaluate a standard change | 32 (27 answers, 5 refusals) | qualifies, does-not-qualify, invalid-input, unavailable | `standard-model.qualifies`, `standard-model.condition-not-met`, `standard-model.condition-as-reported`, `standard-model.not-approved`, `standard-model.type`, `standard-model.no-candidate` (proposed), `input.unknown-key`, `input.required`, `input.malformed`, `snapshot.hash-mismatch` |
| `op-13` | Compare a gap check result | 52 (43 answers, 9 refusals) | compared, invalid-input, unavailable | `gap-check.partial-run`, `gap-check.as-reported`, `gap-check.item-ignored`, `input.unknown-key`, `input.malformed`, `input.required`, `snapshot.hash-mismatch` |
| `op-14` | Evaluate linked-mode authorization | 27 (24 answers, 3 refusals) | authorized, not-authorized, not-applicable, invalid-input, unavailable | `authorization.number-only`, `authorization.no-evidence`, `authorization.ai-not-counted`, `authorization.not-attester`, `authorization.wrong-source`, `authorization.revoked`, `authorization.reported-later` (proposed), `input.unknown-key`, `input.malformed`, `snapshot.hash-mismatch` |

What each side holds:

| Operation | `input` (the caller) | `facts` (the adapter) |
|---|---|---|
| OP-12 | `changeTypeKey`, `standardChangeModelKey` (the model the requester names) | `change` (StandardChangeFacts: `tierRank`, `targetStageKeys`, `affectedApplicationCount`, `componentKindKeys`, `windowMinutes`, `statedConditionKeys`) and `models` (each candidate model's `approvedByDecisionStatus`) |
| OP-13 | `gapCheckRunId`, `coveredEstateKeys`, `coveredComponentKindKeys` (optional: a subset of the covered kinds), `isFinalPage`, `isLiveQuery` (a proposal), `items` (each may list `listedOwnerObjectId`, the owner Microsoft lists; an agent of Microsoft's agent registry also `listsOwner`, `agentIdentityId` and `appId`, wave 11) | `components` (O03 in covered estates and kinds, with `ownerObjectIds` when the adapter read the application's owners), `claims` (O23 for the keys in play, with the proposed `timesSeen` and `lastSeenRunId`), `seenThisRun` |
| OP-14 | `changeManagementMode`, `hasExternalChangeNumber` | `facts` (the Authorization Facts, with the proposed `attestedByThePerson`: the person wrote the attestation themselves on the change page, D-38) and `attesterRoleKeys` (a C29 role or a C28 owner role) |

Notes on the cases:

- **Condition kinds.** Each of the six kinds has a passing case (`<kind>-met`, at the limit) and a failing case (`<kind>-not-met`), each on a model with that one condition. A fact the change does not state never meets a condition (`unstated-facts-never-meet-conditions`): an empty target or component list cannot be shown to stay inside the allowed keys.
- **The approving decision.** A model whose Approved By Decision is proposed or superseded, has no status given, or names no decision never qualifies (`model-approval-*`, `model-without-approving-decision-never-qualifies`). An emergency change type never qualifies (`emergency-change-type-never-qualifies`), known by Allows Authorization After as in the engine check.
- **Which model.** A named model is the only one tried (`named-model-wins`, `named-model-fails-others-not-tried`); otherwise the first qualifying model by key wins and the others drop out (`first-by-key-when-none-named`). A named model of another change type, or a retired one, is no candidate (`standard-model.no-candidate`). The C21 Tier column is tested as one more max-tier-rank condition with no index (`model-tier-column-limits-tier`).
- **The claim lifecycle.** The Claim Key is `<finding kind>|<source type>|<External Id>`, with source type and External Id lowercased. A second run raises Times Seen, a later page of the same run does not (`second-run-raises-times-seen`, `same-run-later-page-keeps-times-seen`); a dismissed or claimed claim is updated and keeps its status, because an update carries no status (`dismissed-claim-stays-dismissed`, `claimed-claim-stays-claimed`). Vanished claims come only on the final page, never for a retired, URL-only, uncovered or already seen component. `plan-holds-no-inventory-copy` matches the whole plan exactly: only component IDs for registered items and only stored claim fields for new claims.
- **The owner comparison.** For a matched item that lists an owner, the plan's `componentOwners` says only whether that owner differs from the component's `ownerObjectIds`, never who it is (`listed-owner-differs-from-register` matches the whole plan exactly, tag `invariant`). An owner among the owners agrees, deputies included (`listed-owner-among-owners-agrees`), and object IDs compare without case (`listed-owner-in-another-case-agrees`). An item that lists no owner, and a component whose owners were not read, compare nothing, so the flag and the date stay (`no-listed-owner-compares-nothing`, `owners-not-read-compares-nothing`); an empty owner list is an application with no owners, so any listed owner differs (`application-without-owners-differs`). A group assignment matches only its own object ID (`group-assignment-matches-only-itself`). A listed owner that is not a GUID is refused (`listed-owner-not-guid-invalid-input`).
- **Microsoft's agent registry** (wave 11, C-104). The registry is the estate `microsoft-365-agent-registry`, and it alone holds the kind `microsoft-365-agent`: an agent listed in another estate, or an app listed in the registry, is ignored with a reason per kind (`registry-kind-outside-its-estate-ignored`), and each estate's final page raises vanished claims only for its own kind, even for a component the adapter sent in the run's estate (`registry-final-page-vanishes-agents-only`, `power-platform-final-page-keeps-agents`). An agent matches a component by package ID, then agent identity, then app ID, stopping at the first that finds one (`registry-item-matches-agent-identity`, `registry-item-matches-app-id`, `registry-match-order-package-id-first`); one that matches nothing opens an unregistered claim that stores none of the three (`registry-unregistered-agent-new-claim`). `listsOwner` says whether the source lists any owner, and goes to every component the item names by any of its IDs, while only the first match is stamped (`registry-owner-state-reaches-every-matched-component`, tag `invariant`): false plans `listsOwner` false with no Owner Differs (`registry-lists-no-owner-flags-component`, tag `invariant`), a group alone counts as an owner and is never compared (`registry-group-owner-counts-as-owner`), and a listed person is compared as before (`registry-user-owner-compared`); two items that reach one component merge their answers (`two-items-merge-owner-answers`). An item cannot say it lists no owner and name one (`lists-no-owner-with-listed-owner-invalid-input`).
- **Linked authorization.** A recorded number alone never authorizes (`external-number-alone-not-authorized`, tag `invariant`). The latest counting fact decides, and at the same moment a removal wins (`same-moment-removal-wins`). Every failed test of a fact is listed, in a fixed order: AI, evidence, source, attester (`every-failed-test-is-listed`). A fact an AI client or agent identity recorded never counts and never revokes (`ignored-later-fact-does-not-revoke`). A fact dated after the evaluation moment never authorizes (`future-dated-authorization-does-not-count`; `authorization.reported-later`, proposed), so a clock that runs ahead or a forged date cannot outrank a cancellation; a removal dated later still removes (`future-dated-cancellation-still-removes`), because the engine never guesses in favor.
- **Hand-over.** `op-02/standard-change-op-12-payload-as-is` and `op-04/linked-op-14-payload-as-is` (and `linked-op-14-number-only-missing-approval`) pass the OP-12 and OP-14 results on unchanged: OP-02 and OP-04 now take the whole payload.
- **Working defaults.** OP-12 cases list question 8 (the locked list) and, for the condition kinds, question 1. OP-14 cases about the ITSM step list question 12 (the step is a workload holding the proposed authorization-reporter role).

Some cases are unit tests in `OperationPart3Tests.cs` instead, because the fixture schema rightly refuses them inline: an unknown condition kind (`standard-model.condition-kind`), four malformed conditions and a model with no conditions (`json.schema`), a model whose Tier does not exist (`ref.unresolved`), six inventory items that each carry a property a claim does not store, Microsoft's own `ownerId` and `createdBy` among them (`input.malformed`), a listed owner in three GUID forms (accepted, and one principal with the register's owner) and three values that are not GUIDs (refused), and a Source Type Hint shared by two kinds (the item is ignored, never guessed).

## OP-08 fixtures (the write guard)

`fixtures/op-08` holds the cases of document 25, section 5.10: G-01 to G-17, the approver kind rule, the erasure effect, the delete policy of document 22, section 2.5, and RA-06 of document 26, plus the history classes of document 22, section 2.3 and the column check. They run through `OperationJson` like the other evaluation operations. 338 cases: 147 allowed, 157 refused, 33 invalid-input, 1 unavailable. The four tagged `dependency-shape` (document 25, B25-13) hold the O04 rules: one target, never its own application, and an ended dependency never changes. Twelve of them (the `g06-person-` cases, D-38) hold the person path of G-06: a person's own answer passes only with the approval answer check's basis, for that same person acting directly as a user, on the pending record the check judged, with the answer it judged, naming themselves as approver, with no run link. The 40 cases tagged `hardening-1` (10 allowed, 25 refused, 5 invalid-input) hold 17 adversarial probes of the write guard and a case for every history class. The 22 cases tagged `hardening-2` (10 allowed, 8 refused, 4 invalid-input) hold a second set of adversarial probes and an allowed case beside each rule, so each fix is shown to refuse no more than it should. The 26 cases tagged `return-subject` (16 allowed, 7 refused, 3 invalid-input; document 25, B25-26) hold the return to the draft after a rejection, and the 12 tagged `status-move` the transition table of O07 and O11.

What each side holds:

| Side | Fields |
|---|---|
| `input` (the caller) | `entity` (the entity key, such as `decision` or `tier`), `operation` (create, update or delete), `rowId`, `after` (the changed columns, lowerCamelCase, configuration references as keys), `idempotencyKey`, and `nestedEffect` (a proposal: the engine effect an engine-nested write belongs to, set by the adapter next to the engine-nested marker) |
| `facts` (the adapter) | `before` (the pre-image columns the rules read), `configurationSetKind` (G-02), `bindingPrincipalKind` (G-12), `acceptance` (G-17: `approvals-satisfied` with the OP-03 outcome, `engine-accept` with the OP-02 outcome and condition, or `bootstrap` with `noVersionExists`), `gateReadiness` (G-14: the OP-07 payload, passed on unchanged), `priorRequestHash` (G-15), `approverPrincipalReference` (G-06: the Principal Reference of an approval outcome's Approver, `principalKind` and `isErased`, a proposal) and `approvalAnswer` (G-06, the person path: the approval answer check the runtime ran, `checkOutcome` and `responderPrincipalId`, a proposal; D-38) and `subject` (the update-subject effect of an accepted decision: the subject rows as the store holds them, `application`, `intake`, `changeRequest`, `tierAssessment`, `owners` and `dueReviewIds`, and `newRowIds` for the rows it creates, a proposal; document 25, B25-8; for a rejection also `configurationDraft` and `changeDeployed`, B25-26; for the configured review trigger also `dueReviews` and `personDay`, B25-26) and `parent` (the change request of an Affected Application deleted, a proposal; B25-26) and `changeAuthorization` (what the change authorization step read for a linked change's authorization fact: `changeRequestId`, `changeManagementMode`, `changeExternalNumber`, `reportedExternalNumber`, `attesterRoleKeys` and `attesterHoldsRole`, a proposal; B25-26) |
| `context.actor` | Who writes. `isEngineNested` marks the engine's own writes; a caller that names `nestedEffect` without the marker is refused as invalid input |

The payload is the WritePlan: `allowed`, `requestHash` (the hash the adapter stores with the idempotency key), `isReplay`, `isNoOp` (a proposal), `refusals` (each code with its guard rule), `setColumns` (stamps, meaning copies, forced statuses), `removedColumns` (a proposal: caller values in columns the engine computes) and `effects` (kind, entity, operation, rowId or key, columns).

`ruleIds` is judged for OP-08 as for OP-09: a refused case must report a refusal of every guard rule it lists (the reason catalog maps the code to the rule), and an allowed case must report none of them.

| Rule | Cases (prefix) | What they show |
|---|---|---|
| G-01 | `g01-` | A configuration admin, a person with no role, an AI client and an engine effect other than activation are refused; activation's nested writes (row and version) are allowed |
| G-02 | `g02-` | A preset's row never changes, not even in activation |
| G-03 | `g03-`, `g01-activation-updates-tier-allowed` | A key never changes; a changed shipped row becomes local |
| G-04 | `g04-` | Activation never deletes a configuration row; a person's delete is refused by G-01 and G-04 together |
| G-05 | `g05-` | A final decision never changes or goes away; the supersede-decision effect may set Superseded By |
| G-06 | `g06-`, `approver-kind-` | Only the approval runner holding the approval writer role writes an outcome, and only once (the same outcome again is a no-op); an answer that is not from a person signed in as a user is stored as recommendation only. The engine's own writes (`g06-engine-`): it creates an Approval Record only with the pending outcome (the request and every restart; a create without an outcome is invalid input), then writes only expired or cancelled, only once, on a pending record (the same outcome again is a no-op, another on a final record is refused), and never a responder column (Approver, its kinds and meaning, Typed Reason, Responded On, Channel, Flow Run Url, Approver Holds Required Role), with or without an outcome. It never names Outcome Meaning: the guard writes it from the outcome (G-10). The approval runner writes its answer only with an outcome, and nothing else; no other caller writes any O10 column, not even one G-09 would drop |
| G-07 | `g07-` | Audit entries and versions never change |
| G-08 | `g08-` | AI-created rows start as draft or proposed whatever status they name; an AI update never reaches accepted, registered, approved, completed or done (a review, B25-12); an AI client may submit an intake (question 9) |
| G-09 | `g09-` | Caller stamps are replaced, computed flags are dropped, and columns only an engine effect writes (owner assignments, Decided On) are refused (`engine.effect-only`, proposed) |
| G-10 | `g10-` | An unknown, retired or foreign status is refused |
| G-11 | `g11-` | A link kind of another category, a URL off the kind's pattern, and a URL that may carry a secret (`link.forbidden-url`, proposed, from the `forbidden-url-patterns` setting) are refused |
| G-12 | `g12-` | Inside activation, a binding to a user is refused and a binding to a group allowed |
| G-13 | `g13-` | Tier and stage change only through the update-subject effect, with the Tier Decision; a new application starts at the first lifecycle stage |
| G-14 | `g14-` | A gate decision is not accepted while OP-07 says not ready, and needs the OP-07 payload |
| G-15 | `g15-` | The same request with the same key from the same caller is a replay; another request with that key from that caller is a conflict. A key answers only the caller that sent it (document 25, B25-26) |
| G-16 | `g16-` | Only a configuration admin (directly or through an AI client) works on a draft; a submitted draft is frozen; the draft status is the engine's; activation marks it activated |
| G-17 | `g17-` | Acceptance only by the accept-decision effect: after OP-03 satisfied, for a locked-list entry (question 8), or for the bootstrap of version 1; a configuration change decision accepted plans the activation of its draft, and a superseding decision the supersede-decision effect |
| Erasure | `erasure-`, `erased-`, `principal-` | A platform admin (a person, question 9) erases: the label becomes "former user", Is Erased is set, the object ID is kept unless the adapter passes a tombstone, and the Audit Entry holds IDs, never the label. An erased principal stays erased and keeps its label |
| Deletes | `delete-`, `evidence-link-update-refused` | A draft row is deleted only by its creator; an intake or change request a decision names (Triage Decision, Authorization Decision) never, not even as a draft sent back; an Affected Application only while its change request is a draft, by the change's creator (`facts.parent`, B25-26); a link only within `link-undo-minutes`; everything else is never deleted, and an Evidence Link never changes |
| Class A | `class-a-`, `evidence-link-update-refused`, `g07-` | The history class comes from the logical model (`model/logical-model.json`, compiled into the engine). C02, O20 and O24 are inserted once and never updated or deleted, by any writer, the engine included. C02 and O24 keep their G-07 codes; O20 refuses with `record.append-only` and `record.delete-not-allowed` (proposed) |
| Class F | `class-f-`, `g05-`, `g16-` | Frozen once final, for every writer, the engine included (`record.final`, proposed). O14 is final at insert (a correction is a new record with Corrects Record in its insert); O13 too, apart from its fill-once columns, which the model marks and which fill once while empty; O08 once Tier Decision is set; O22 once Finished On is set; O10 once Outcome Meaning leaves pending (only Counts Toward Requirement from the engine, and the same outcome again, remain); O09 keeps G-05 (only Superseded By from the supersede-decision effect) and C46 keeps G-16. An update with no columns is refused on a final row too, because it would still restamp it |
| Class E and M | `class-e-`, `class-m-` | Updated in place: a dependency is ended with a date; a portfolio changes its description |
| Withdraw | `withdraw-` | A proposed decision is withdrawn only by its proposer (Created By Principal) or its decider, in person or through an AI client acting for them (document 22, section 8.1; `decision.withdraw-not-allowed`, proposed) |
| Registration status | `register-status-` | The registration status is engine-written (document 26, sections 5.3 and 6.2): a request sets only draft, or archives a draft; registered, and any move away from registered, come only from the update-subject effect of an accepted decision (`engine.effect-only`) |
| Update-subject | `subject-`, `proposed-changes-` | An accepted decision changes its subject in the same transaction (document 25, B25-8): an intake registers or creates the application and completes, rejects or keeps the request; a change authorization schedules or rejects the change; a tier, autonomy level or ownership decision writes what its Proposed Changes Json names; a Next Lifecycle Stage moves the stage, and a retired stage cancels due reviews. What no longer applies is skipped with `subject.change-skipped`; missing subject facts are invalid input. A caller's Proposed Changes Json holds only its decision type's member, with active keys. A rejected decision changes nothing but itself (`subject-rejected-go-live-changes-nothing`), unless it is the submit's own decision (the next row). The 40 cases are tagged `update-subject`; two more (tag `intake-business-owner`, document 25, B25-10) make the business owner an intake names the owner of the application it registers, or skip them when a linked application has one |
| Return to the draft | `subject-rejected-`, `status-move-engine-returns-` | The engine's rejection of the decision a request's submit opened sends the request back in the same transaction (document 25, B25-26), checked on both sides: an intake request (its Triage Decision) or a change request (its Authorization Decision) goes back from submitted to draft; a submitted configuration draft (its Change Decision) is discarded with Discard Reason `rejected`. The writes are update-subject writes, then one Audit Entry `subject-returned` naming the decision, the rows and who the work goes back to. Another decision about the record (a priority decision, a PMO's decline proposal), a change a deployment record names or with a result, and a subject no longer submitted are left as they are, with `subject.change-skipped`; the rejection is still written. Tag `return-subject` |
| Request status moves | `status-move-` | One transition table for O07 and O11 (B25-26): rejected, completed, withdrawn and cancelled are final for every writer (`record.final`); a caller moves draft to submitted, an open request to withdrawn, and a change in progress (or a submitted one whose type Allows Authorization After, or one in linked mode) to completed; the update-subject effect moves an open request to in progress, completed or rejected, and submitted or in progress back to draft. Any other move is `engine.effect-only`. Tag `status-move` |
| Linked change authorization | `change-authorization-`, `change-mode-`, `status-move-person-submits-linked-change-`, `status-move-person-completes-linked-change-` | A linked change's authorization fact (document 25, OP-14 and B25-26): an Evidence Link with link kind `itsm-authorization` and the three Authorization columns, written only by the change authorization step with `facts.changeAuthorization` (`engine.effect-only` without it, for the reserved link kind alone, and for an engine write). The change tool's step needs a pipeline workload with the authorization reporter grant (`actor.workload-grant-missing`); an attestation needs a person on their own entry holding an attester role now (`change.attester-not-in-role`); an AI client or a person posing as the step is `change.authorization-source`; a built-in change is `change.not-linked`, and another change's number, or none from the change tool's step, `change.external-number-mismatch`. An attestation is judged by the separation rules for change authorization (`change.attester-separation`), and an owner who can no longer act does not attest. A linked change is submitted with no decision and closed from submitted, and keeps its mode (`change.mode-fixed`); the engine sets the mode from the application's portfolio path (`facts.applicationChangeMode`) and refuses a move to an application of the other mode (fix round 1 of wave 5). Tag `linked-change` |
| Configured review trigger | `subject-tier-`, `subject-intake-accept-opens-`, `review-opened-by-`, `review-tier-answer-trigger-` | A tier decision about a registered application, or an accepted intake that registers one, plans one `open-review` effect per review type its counted tier answers name (C10 Triggers Json; document 25, B25-26), with Trigger `tier-answer-trigger`, Due On the person's day plus `review-request-due-days`, a Description naming the question and answer labels, and a `review-triggered` Audit Entry. A due review of the type is reused (`foundOpen`), a retired type is skipped with `review.trigger-skipped`, a draft application opens nothing, and a missing ID is invalid input. Only the open-review effect writes the Trigger tier answer trigger (`review-opened-by-open-review-effect-allowed`, `review-tier-answer-trigger-by-person-refused`). Tag `review-trigger` |
| Record numbers | `record-number-` | A caller never writes a Record Number: OP-08 drops it on a create or an update, with `engine.column-overwritten` (G-09); the store gives the number (document 25, B25-9). Tag `record-number` |
| Review done | `review-done-`, `g08-ai-marks-review-done-` | A review is done only with Done On, Reviewer and Outcome Decision (`review.done-incomplete`, proposed), and only once that decision is accepted, of the type its review type records, about its application (`review.outcome-not-accepted`, proposed), read from `facts.reviewOutcome` (invalid input without it). An AI actor never sets done (G-08), and a done review stays done (`record.final`). Document 25, B25-12. Tag `review-done` |
| AI-only code approval | `g09-ai-only-code-approval-` | Is AI Only Code Approval is an engine-computed flag of O14 like the other three: a caller's value is dropped (G-09) and the runtime stores OP-04's (document 22, B22-10). Tag `ai-only-code-approval` |
| Exception fields | `exception-` | Exception Standard and Exception Review On belong to an exception decision; another type, or a review date that is not a date, is invalid input (document 25, B25-11). Tag `exception-fields` |
| Gate-relevant documents | `g08-ai-marks-`, `g08-person-marks-` | An AI actor never marks a Document Link current when its document type has Current Needs Person (RA-03; question 9); a person may, and so may an AI actor for a type without it |
| Platform columns | `g09-platform-`, `delete-link-with-future-created-on-refused` | Id, Created On, Created By, Modified On and Modified By are platform-supplied (document 22, section 2.1.1): a value given is dropped and listed in `removedColumns`; a link whose Created On is later than now cannot be deleted, because its undo window cannot be counted |
| Facts | `facts-` | A meaning copy or draft status in the pre-image outside its contract list (such as `Accepted`) is invalid input, never read as not final |
| Estates Covered | `estates-covered-` | O22 Estates Covered is a list of distinct estate keys, never inventory items (document 22, sections 2.2 and 9.1) |
| Columns | `columns-` | Every column a write names is a column of its entity in the logical model, in its exact lowerCamelCase form, for the operational entities, C02 and C46 (`input.unknown-column`, proposed, invalid input before any rule runs). `Status` for `status` or `RespondedOn` for `respondedOn` can no longer pass G-06, G-08 or G-17 unjudged. Live configuration rows carry the bundle's field names and change only inside activation (G-01), so they are not checked against the list, but a model column in another case (`Key` for `key`) is still invalid input |
| Callers | `agent-identity-write-refused`, `unknown-entity-`, `nested-effect-`, `missing-after-`, `configuration-set-kind-missing-`, `snapshot-hash-mismatch-` | Agent identities never write (RA-06); bad input is refused; a broken context is unavailable |

## Activation and bootstrap fixtures

`fixtures/activate` holds the cases of document 25, section 6.4, step 5, and `fixtures/bootstrap` those of document 21, section 4.8. They run through the configuration assembly (`ConfigurationActivator`), like rebase. The operation names `activate` and `bootstrap`, their outcome words and their inputs are proposals of the fixture schema.

| Folder | Fields | Outcomes in the cases |
|---|---|---|
| `activate` (11) | `snapshot` is the active version with its `versionNumber`; `input.baseSnapshot` and `input.draft` as for rebase, plus `configurationDraftId`, `draftStatus`, `resultingVersionNumber`, `changeDecisionId`, `changeDecisionStatus`, `instructedByPrincipalId`; `facts` are the OP-09 facts of the revalidation; `context.asOfUtc` is the validation date passed to OP-09 (V28) and the published-on date; the actor must be engine-nested | activated, discarded, already-activated, refused, invalid-input |
| `bootstrap` (10) | `snapshot` is `{ "none": true }` (no version in force); `input.presetKey`, `input.overlays`, `input.noVersionExists`, `input.hasInstallRights` (a proposal: the platform states the install rights, because no product role is bound yet), `input.clientBinding` (the client binding patch's operations, applied after the presets so version 1 binds the roles; document 21, B21-5 and B21-12) and `facts.principals` (the principal kinds V35 reads) | bootstrapped, invalid, refused, invalid-input |

Notes on the cases:

- **The validation date reaches V28.** `grant-too-long-at-activation-discarded` and `grant-within-limit-at-activation-activated` activate the same draft with a workload grant that expires on 2027-11-30: on 2026-11-22 the grant runs 373 days and the draft is discarded; on 2026-12-15 it runs 350 days and version 2 is created.
- **A draft that cannot activate is discarded,** with the reason `rebase conflict` or `invalid at activation`, kept as evidence, and no version is created (C46 Discard Reason). The decision stays accepted. What follows for that decision is still an open point.
- **Activation is not callable** (`not-engine-nested-refused`), follows only an accepted decision and a submitted draft, and is a no-op for a draft already activated (`already-activated-replay`).
- **A row is never deleted.** A row the new version retires is written retired (`retired-row-written-as-retire`).
- **The bootstrap rule.** Version 1 is accepted directly by the person behind the call (directly or through an AI client), only while no version exists and only with install rights. Its change summary names the presets and the rows each entity starts with, instead of one line per row.

## Proposal right fixtures

`fixtures/proposal-right` holds the cases of the check of who may propose a decision (document 24, tool 17, and the Tool Policy row `save-decision-proposal`; B24-5). The check runs through the core's `ProposalRightsOperation` wire form. The operation name `proposal-right`, its outcome words and its fields are proposals of the fixture schema.

| Folder | Fields | Outcomes in the cases |
|---|---|---|
| `proposal-right` (10) | `input` is the decision type and the scope OP-02 reads (`tierKey`, `lifecycleStageKey`, `changeTypeKey`, `applicationKindKey`, `targetStageKey`, `portfolioPath`), as the runtime derives it from the decision's subject; `facts.roleKeys` are the product roles the person behind the call holds now, and `facts.ownerRoleKeys` the owner roles they hold now on the subject's application (a deputy too) | allowed, refused, invalid-input, unavailable |

Notes on the cases:

- **The letters that propose** are responsible, accountable and consulted (a judgment call of the build: the design names R and C, and Balanced gives most decision types only an accountable row). Informed and supports never propose (`coe-baseline-informed-business-owner-refused`).
- **The groups resolve as OP-02 resolves the accountable letter:** the single most specific matching group wins and broader groups drop out (`tier-3-change-consulted-business-owner-allowed`, `tier-3-emergency-business-owner-refused`).
- **A role key is not an owner role** (`role-key-is-not-an-owner-role-refused`): an owner letter needs an owner assignment on the subject's application.
- **A refusal names who may propose** in its payload (`holders`) and reports `decision.propose-not-allowed` (proposed). No matching group is a broken configuration (`decision-right.accountable`, unavailable).

`engine/tests/Product.Engine.Configuration.Tests/ProposalRightTests.cs` adds, over every shipped selection, every decision type, every tier (and none) and every change type: exactly one accountable holder is listed, each listed holder alone may propose, nobody with no role may, and no informed or supports row is listed.

## Approval answer fixtures

`fixtures/approval-answer` holds the cases of the check a person's own answer to an approval request passes before the engine writes it (D-38; document 26, AN-01 and AN-02 as D-38 rewrites them; document 24, tool 52 and B24-6). The check runs through the core's `ApprovalAnswerOperation` wire form. The responder is the fixture context's actor, never a field of the input. The operation name `approval-answer`, its outcome words and its fields are proposals of the fixture schema.

| Folder | Fields | Outcomes in the cases |
|---|---|---|
| `approval-answer` (28) | `input` is what the person sends: `approvalRecordId`, `answer` (approve or reject) and `hasReason`; `facts` are what the runtime fetches: the `record` (outcome meaning, approval rule or decision right, the role or owner role it asks for, consultation, Expires On), the `decisionStatus`, the `scope` the separation rules match (decision type, tier, target stage), the `parties` (as for OP-03), `acceptedExceptionDecisionTypeKeys`, the `ownerRoleKeys` the person holds now on the decision's application (a deputy too), the decision's `earlierAnswers`, and `responderCannotAct` (document 25, B25-26: a person who can no longer act answers no by-name or owner role request, `approval.answer-cannot-act`, proposed; the four cases tagged `owner-leave`) | allowed, refused, invalid-input |

Notes on the cases:

- **Eligible:** a role holder (`role-holder-approves-allowed`), an owner role holder (`owner-role-holder-approves-allowed`), a typed reason where the rule asks (`rule-asks-typed-reason-given-allowed`), a consultation (`consultation-answer-allowed`, recorded and never counted), and a flagged deployer (`deployer-answer-is-flagged-allowed`, with `approval.separation-flagged`).
- **Not asked** (`approval.answer-not-asked`): a role the person does not hold, and a product role that is not the owner role on this application.
- **Already answered** (`approval.answer-already-given`): the record holds an answer, or the person's approval already counts for the same requirement.
- **Expired or closed:** a pending record past its Expires On and an expired record (`approval.answer-expired`); a cancelled record and a decision no longer proposed (`approval.answer-closed`).
- **Separation** (`approval.answer-separation`): self-approval at tier 3 in Balanced is refused (`no-self-approval-tier-3`), and the same self-approval at tier 2 passes (D-40).
- **Not a person** (`approval.answer-person-only`): an AI client, an agent user and the approval runner.
- **Typed reason** (`approval.answer-reason-required`, invalid-input on the field `reason`): a rejection without one, and an approval where the rule asks for one.

## Data taxonomy fixtures (slice 2)

The data taxonomy's engine cases (`docs/architecture/data-taxonomy.md`; D-41 records the choices). `data-taxonomy.gen.mjs` writes all 117 of them; run it from `src/` with `node fixtures/data-taxonomy.gen.mjs`
after a change, and check the files in. Most cases run on Balanced with the worked tree of the data fixtures as inline
operations: People, Payroll (restricted, AI use never), Bank details; Field operations, Safety findings (restricted),
Parts catalog; Commercial, Contracts, Supplier contracts; Customers, Client accounts. The V-rule cases use the overlay
`data-domains-starter`. The worked rules of the design carry the tag `worked-rule`.

| Folder | Operation | Cases | What each side holds |
|---|---|---|---|
| `op-15` | Resolve data domain | 12 | `input.domainKey`; `facts.ownerAssignments` (O06 rows as `{ assignmentId, ownerRoleKey, principalId, isDeputy, deputyForId, startOn, endOn }` with exactly one of `dataDomainKey`, `dataLocationId`, `applicationId`) and `facts.principals` (`{ principalId, directoryState, leavesOn, isErased, leaveConfirmed }`; `leaveConfirmed` false is a reported leave nobody with the right confirmed, which counts for nothing, document 25, B25-26). The three cases tagged `owner-leave` show the confirmed leave date from its day, a leave still ahead and an unconfirmed leave |
| `op-16` | Evaluate data use | 14 | `input`: `subjectKind` (data-use or data-mapping), `domainKey`, `reachesAi`, `isDeidentified`, `origin`, `locationId`, `locationStageKey` and the application's scope; `facts`: the owner facts, `decisions` (`{ decisionId, decisionTypeKey, statusMeaning, outcomeKey, decidedOn, judgedClassificationRank, judgedRule, approvalsGiven }`), `mappedAtLocation` (DC-11) and `sensitivityAnswerKey` (DC-09). The outcome is the state (`docs/architecture/data-taxonomy.md`, The decision state) |
| `op-17` | Run data checks | 19 | `input.scope` (`domainKey`, `includeSubtree`, `applicationId`, `locationId`, `principalId`); `facts`: owners, principals, `locations`, `mappings`, `uses`, `applications` and `decisions`. One case per check DC-01 to DC-14, a clean estate, two scopes and the mode off |
| `op-02` | Resolve required approvals | 11 | The scope fields `subjectKind`, `classificationKey`, `aiUse`, `dataDomainLevelKey` and `dataTaxonomyChange`; a requirement names its `ownerSubject` |
| `op-07` | Evaluate gate readiness | 9 | `facts.dataUses` (`{ declaredCount, holdsNoBusinessData, undecidedCount, retentionOpenCount }`) for the kinds `data-uses-declared` and `data-uses-decided` |
| `op-08` | Guard a write | 25 | `facts.dataFacts` (`locationStageKey`, `parentLocation`, `deploymentTargetStageKey`, `decisionSubject`). Prefixes `g18-` to `g25-`, a passing and a refusing case per rule. G-25 is D-41, question 7, as the product owner changed it: a use or copy whose rule is never is refused when saved, for a person (`g25-person-saves-never-use-refused`) and an AI client (`g25-ai-saves-never-use-refused`) alike, and can always be ended |
| `op-09` | Validate a configuration set | 30 | Prefixes `v49-` to `v60-`, a passing and a failing case per rule; V53 and V59 are warnings, V50 also warns |

`ruleIds` reaches V60 and G-25. `engine/tests/Product.Engine.Runtime.Tests/DataTaxonomyRuntimeTests.cs` adds the runtime
cases: a restricted AI use asks the domain owner by name and the security reviewer, an inherited owner answers below,
the never rule refuses a person and an AI client and writes nothing, the design gate reads the data uses, an ownership
decision about a domain writes a domain owner, and the data checks find the gaps.

## Generated checks

The invariants of document 25, section 10 that these operations carry are generated over every shipped preset in `engine/tests/Product.Engine.Configuration.Tests/OperationTests.cs`: an AI or workload actor never counts; no decision outside the locked list is accepted without a card; a consultation never counts; a recorded external change number alone never authorizes; a missing gate policy never falls back; a more serious answer never lowers the tier; Enforce never stops for window or path alone; the same input gives the same answer. The matching fixtures carry the tag `invariant`.

For part 2, `OperationPart2Tests.cs` adds: over every shipped selection, kind, tier (and none) and stage, OP-06 computes every applicable requirement as missing with no link and complete with fresh links; over every gate, OP-07 is ready with every fact met and not ready with none exactly when a requirement applies; 150 generated graphs check OP-10 against a separate breadth-first search and a separate loop check, in any edge order; every shipped review cadence gives OP-11's next due date; and a day-by-day run around a due date shows one first reminder, one escalation and rising reminder numbers for each subject kind.

For the write guard, `WriteGuardTests.cs` adds: over every shipped selection, every status of the five entities with a draft or proposed meaning, created by an AI client, starts as draft or proposed and is marked AI created, and an AI update to an accepted, registered, approved or completed status is refused; over every full preset, every configuration entity, every operation, six kinds of caller and every engine effect but activation, no write outside activation changes a configuration row, and activation writes but never deletes; every combination of actor kind, principal kind, role and marker is refused an approval outcome except the approval runner as a service principal or managed identity; over every shipped selection and every effect (or none), an engine-nested write never sets a responder column, alone or with any outcome, on a create or an update, and the engine creates an Approval Record only pending, closes a pending one only as expired or cancelled, and on a final one writes the same outcome as a no-op and refuses any other; over every shipped selection, every actor kind row and principal kind, an answer counts only from a person signed in as a user, else it is stored as recommendation only; every write an activation plans passes the guard as an engine-nested write of its effect kind and is refused without the marker; activation is deterministic and a replay changes nothing; the bootstrap gives version 1 for every shipped selection, with the hash of the selection compiled as a working set, and its decision passes the guard only while no version exists; and an erasure's plan never carries the erased label.

For the second set of probes, `WriteGuardTests.cs` adds: over every shipped selection, every document type and every status meaning current, an AI client's update to current is refused exactly when the type has Current Needs Person, and a person's is allowed; an update with no columns on a final row of every class F entity is refused from every writer; and for every entity whose columns are checked, each platform-supplied column, on a create or an update, by a person or the engine, is refused with the write or dropped, never set. `OperationPart3Tests.cs` adds to the OP-14 combinations a pipeline fact dated one second after the evaluation moment: an authorized one never changes the answer and is listed as `authorization.reported-later`; a cancelled one still removes the authorization.

For part 3, `OperationPart3Tests.cs` adds: each max condition kind qualifies exactly up to its limit (every limit 0 to 5 against every fact 0 to 6) and each list kind exactly when every stated key is allowed (every subset of four keys against every allowed subset); the same model is picked in every fact order; over every shipped selection, no change type qualifies without a client's model, and with one, the OP-12 payload passed through the wire makes OP-02 accept a standard change or refuse it; 40 generated scenarios of five runs each, split into one to three pages with an overlapping item, apply each OP-13 plan to a small store and check one claim per key, Times Seen equal to the runs that saw the item, no status ever changed by the engine, no vanished claim before the final page, and a replayed plan that changes nothing; 200 generated pages give the OP-13 owner comparison a separate computation gives (owners absent, empty or some of five people, listed owners in either letter case or none), and the plan never holds a listed or register owner ID; a retired component is never compared; and every set of up to three authorization facts from a pool of fourteen, in every order, with and without a number, gives OP-14's answer as a separate computation does, with no order effect, and an added AI fact never changes it. Over every shipped selection with the linked overlay, the OP-14 payload passed through the wire decides OP-04's missing-approval flag, and a number alone leaves the approval missing at every level but off.

For the design invariants, `InvariantTests.cs` gives every invariant of document 25, section 10 a generated test over every shipped selection (22 today), cataloged as INV-01 to INV-11 in `engine/Product.Engine.Testing/Invariants/DesignInvariants.cs`. A test carries `[Invariant("INV-nn")]`, and `EveryDesignInvariantHasAGeneratedTest` fails if an invariant has none. New: INV-01 (an approved answer from every actor and principal kind but a person signed in as a user never counts, over every OP-02 scope with cards, with people as the control), INV-02 (no caller and no effect but accept-decision stores accepted, and accept-decision only on a satisfied OP-03 or a locked-list engine-accept, with the gate ready), INV-03 (shipped consultations, and any requirement passed as one, never count), INV-04 (a winning refuse rule refuses every answer of the person it names), INV-05 (OP-14 and OP-04 with a number alone or with only facts that never count), INV-06 (every gate policy retired, and each one retired alone, in memory), INV-07 (every application kind, others low and high), INV-09 (the lock false, retired or not true, in all three modes, and in activation) and INV-11 (fresh compiles, text round trips with members reversed, and a replay with no difference). Marked from earlier slices: INV-01 and INV-02 (`WriteGuardTests`, `OperationTests`), INV-08 (`EnforceNeverStopsForWindowOrPathAlone`) and INV-10 (`NoWriteOutsideActivationChangesAConfigurationRow`, now over every shipped selection, not only the four full presets).

## fixtures/replay

Replay records for the replay tool of document 25, section 9 (`engine/Product.Engine.Testing/Replay/ReplayTool.cs`), one per file, checked against `config/schema/replay-record.schema.json`, not the fixture schema. The fixture runner skips any folder named `replay`. A record holds the snapshot version (as in a fixture), the context (without a version or hash: those come from the loaded snapshot), the request (the caller's input and the fetched facts as one wire input) and the recorded result (for OP-08, the write plan).

```
cd src
dotnet engine/Product.Engine.Cli/bin/Release/net10.0/Product.Engine.Cli.dll replay fixtures/replay
dotnet engine/Product.Engine.Cli/bin/Release/net10.0/Product.Engine.Cli.dll replay fixtures/replay/op-04-enforce-stops.json --snapshot config/build/balanced.bundle.json
dotnet engine/Product.Engine.Cli/bin/Release/net10.0/Product.Engine.Cli.dll capture <record.json> --out <file>
```

The replay loads the version (or the bundle `--snapshot` names, such as a C02 Content Json export, with `--version`), evaluates the request again and reports every difference: `snapshot-hash`, `configuration-version`, `engine-version`, `outcome`, `payload` (by JSON pointer), `reasons` and `trace` (row by row). `--ignore-messages` leaves the reason sentences out. A record passes with no difference; a fixture with `expectedDifferences` passes when it finds exactly those kinds. `capture` evaluates a record's request and writes the record with its recorded result. `node tools/ci.mjs` runs the folder as the `replay` check.

| Records | What they show |
|---|---|
| `op-01-tier-computed`, `op-02-go-live-cards`, `op-03-ai-answer-not-counted`, `op-04-enforce-stops`, `op-05-inside-window`, `op-08-ai-accept-refused`, `op-08-ai-create-forced-proposed`, `op-14-number-alone` | True records, each made from a fixture (such as `op-04/enforce-check-stops-missing-approval.json`) and captured: the replay gives the same answer |
| `op-04-recorded-verdict-tampered` | A stored stop changed to allow: outcome, payload and reasons differ |
| `op-08-recorded-plan-tampered` | A stored write plan that says accepted: the payload differs at the two status columns |
| `op-02-other-version-loaded` | A result made with version 2, replayed against version 1: snapshot hash and version differ |
| `op-03-other-engine-version` | Recorded by engine 0.0.9: only the engine version differs |
| `op-14-recorded-reason-dropped` | The number-only warning left out: the reasons differ |
| `op-01-recorded-trace-changed` | The deciding row recorded as only matched: one trace row differs |

`ReplayTests.cs` also turns every evaluation fixture (OP-01 to OP-08, OP-10 to OP-14) into a record, captures it and replays it with no difference, and shows that the same version loaded from an exported bundle replays the same.

## fixtures/presets

Fictional presets that only fixtures use. Never shipped.

| Preset | Kind | Why |
|---|---|---|
| `fixture-overlay-a` | overlay | Lists `fixture-overlay-b` in `conflictsWith`, for V43 |
| `fixture-overlay-b` | overlay | The other half of the V43 conflict |
| `fixture-overlay-c` | overlay | Conflicts with nothing, for the passing V43 case |
| `fixture-four-tiers` | overlay | Adds Tier 4 at rank 4 to Balanced, with a copy of every row tier 3 has (approval rules, decision rights, documentation and gate requirements, gate policies, review cadences and the separation rule) and two answers that imply it. Overlays apply after wildcards expand, so each wildcard row has its own tier 4 row |
| `fixture-two-tiers` | full, extends `balanced` | Retires tier 3 and moves its rows to tier 2: a tier 3 row with a tier 2 twin is retired and the twin takes its stricter values, any other tier 3 row moves to tier 2, and every answer that implied tier 3 implies tier 2 |

`tier-presets.gen.mjs` writes the two tier presets from Balanced's tier 3 rows; run it from `src/` with `node fixtures/tier-presets.gen.mjs` when Balanced's tier rows change. The number of tiers is the client's choice, so neither ships: the shipped presets keep three tiers and the 44 selections the build checks.

`tools/schema-map.json` checks them with the preset schemas, not the fixture schema.

## The wave 2 leftovers (2026-11-24, document 25, B25-18)

| Folder | Cases | What they show |
|---|---|---|
| `op-02` | 5 changed | The five intake cases carry Balanced's consent of the named business owner (`intake-business-owner-consent`). A consent never stands for the group's counting rule: the lowest-tier case stays engine-accept with the consent as its one requirement, and the accountable card stays beside it at tier 2 |
| `op-08` | 1 changed, 1 new | `facts.subject.intakeOwnerConsented`: the accepted intake assigns the named business owner only with it (`subject-intake-accept-assigns-named-business-owner-allowed`), and skips them without it (`subject-intake-business-owner-without-consent-skipped`, tag `intake-owner-consent`) |
| `op-09` | 1 new | `v20-consent-without-approval-allowed`: V20 lets a consent rule stand on a type without Requires Approval |
| `replay` | 14 refreshed | The new Balanced hash, and the drafted by stamps (Drafted By Client App, Drafted For Principal) on an AI client's create |

## Wave 5: linked change mode and the configured review trigger (document 25, B25-26)

| Folder | Cases | What they show |
|---|---|---|
| `op-08` | 26 new | The linked change rows above (14, tag `linked-change`) and the configured review trigger (12, tag `review-trigger`) |
| `op-08`, `op-14` | 13 new, fix round 1 of wave 5 | The engine-set mode (4, `change-mode-`), the attester's separation (3), the owner who cannot act (1), the change tool's report without a number (1), the upgrade draft kept as the engine planned it (2, `g16-admin-`), and OP-14 rule 5a (2, `attestation-after-a-step-report-`, `attestation-removal-after-a-step-report-`) |
| `op-14` | 9 changed, one of them renamed | The fact field `answeredOnConfirmationCard` is `attestedByThePerson` (D-38: the person attests on the change page, as an approval answer is written on the decision page); `attestation-not-on-card-not-counted` is `attestation-not-by-the-person-not-counted` |
| `replay` | 12 refreshed | The new Balanced hash (the link kind `itsm-authorization` and the adopted `authorization-reporter` role) and the hash of Balanced with the linked overlay. Each record's `snapshotHash` was replaced with the hash the replay reports; nothing else changed |

## Wave 5: four and two tiers, Microsoft's evidence link kinds, the install and the upgrade

| Folder | Cases | What they show |
|---|---|---|
| `op-09` | 9 new | Four tiers valid in preset build, draft and activation mode, and two tiers valid in preset build and draft mode (`four-tiers-*`, `two-tiers-*`, tag `tiers`); a tier added alone (`v23-tier-added-alone`: V23 refuses its nine missing gate policies, V29 warns about four review types, `tier.rows-missing` names the rest); the engine check's two cases; and the link kinds `purview-audit-record` and `defender-finding` with patterns that compile (`v40-microsoft-evidence-link-kinds-valid`) |
| `op-01`, `op-02`, `op-03`, `op-07`, `op-12` | 3, 3, 2, 2 and 2 new | With four tiers: an answer that implies Tier 4 computes it, and a tier 3 answer stays tier 3; a tier decision and a normal change at Tier 4 ask the tier 4 rules; the tier 4 separation rule refuses self-approval; the go-live gate at Tier 4 needs the tier 4 rows; a model with max-tier-rank 3 refuses a Tier 4 change, and one whose Tier column is Tier 4 qualifies it. With two tiers: an answer that implied tier 3 computes tier 2, and a tier 2 change goes to the change manager |
| `bootstrap` | 2 new | The client binding patch binds the roles in version 1 (document 21, B21-5 and B21-12), and a binding to a user fails V35 with nothing created |
| `upgrade` | 4, a new folder and operation | The upgrade planner (document 21, section 4.9; B21-12): the release adds the two link kinds and their tool values; one case per row of the section's table; the fallback by Origin when no seed was kept; and the same seed, which proposes nothing |
| `op-08` | 4 new | The upgrade draft (document 26, B26-23): the engine creates it with the draft reason `upgrade`; a person with that reason, the engine without it, and the engine submitting with it are refused (G-16, `config.upgrade-engine-only`) |
| `op-08` | 9 new, wave 8 | The daily State Snapshot (O28, W8-01-2, tag `state-snapshot`): the engine's own nested write of the `state-snapshot` operation (`input.engineOperation`) is allowed; a person, an AI client, an engine write of another effect or of no operation, and a nested write acting for a person are refused (`snapshot.engine-only`); an update and a delete are refused as class A (`record.append-only`, `record.delete-not-allowed`); the operation named outside a nested write is invalid input |
| `replay` | 12 refreshed | The new Balanced hash, and the hash of Balanced with the linked overlay, after the two link kinds and two tool values (document 21, B21-12). Each record's `snapshotHash` was replaced with the hash the replay reports; nothing else changed |
| `replay`, `bootstrap` | 12 refreshed, 1 changed, wave 8 | The new Balanced hash, and the hash of Balanced with the linked overlay, after the setting `health-thresholds` (W8-05-7, shipped as `{}`): each record's `snapshotHash` was replaced with the hash the replay reports, and `client-binding-binds-roles-bootstrapped` writes one row more (659) |

## Wave 11: Microsoft's agent registry in the gap check (C-104)

| Folder | Cases | What they show |
|---|---|---|
| `op-13` | 13 new | The registry estate and its kind, the match order, `listsOwner` and the agent's own IDs, as above under "Microsoft's agent registry" (two of them after the review of wave 11). Finished On is no OP-13 field: `AgentRegistryGapCheckTests` shows it stays empty after the first estate of a two-estate run |
| `upgrade` | 1 new | `release-adds-the-agent-registry-planned`: the release adds the estate `microsoft-365-agent-registry` and the component kind `microsoft-365-agent`, and an install from the older seed gets an upgrade draft with the two additions and nothing else |
| `replay`, `bootstrap` | 12 refreshed, 1 changed | The new Balanced hash, and the hash of Balanced with the linked overlay, after the two rows: each record's `snapshotHash` was replaced with the hash the replay reports, and `client-binding-binds-roles-bootstrapped` writes two rows more (661) |

### fixtures/upgrade

The operation `upgrade` and its outcome words are proposals of the fixture schema. `snapshot` is `{ "none": true }`. `input.oldSeed`, `input.newSeed` and `input.workingSet` are seed sources: a preset selection composed as a working set (every row origin shipped), less the rows `withoutRows` names, then `clientBinding` and `operations`, whose rows become origin local; or a `bundle`. `input.oldSeed` may be `{ "none": true }`: no seed was kept, and the planner reads Origin. `input.baseVersionNumber` is the version in force. The outcome is `planned` when the plan proposes a change and `unchanged` when it proposes none; the payload is the plan (`comparedBy`, `counts`, `updates`, `additions`, `conflicts`, `noLongerShipped`) with the upgrade draft's patch document under `patch`.
