using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Product.Engine.Core.Canonical;
using Xunit;

namespace Product.Azure.Stores.Tests;

// The entity catalog is the logical model compiled into the engine core: the same entities, keys, tables, schemas and
// history types as model/generated/column-map.json, which the model generator writes from the same model.
public sealed class EntityCatalogTests
{
    [Fact]
    public void TheCatalogHoldsEveryFirstReleaseEntityWithATableOfItsOwn()
    {
        EntityCatalog catalog = EntityCatalog.Embedded;
        // Wave 8 (W8-01-5) adds O28 State Snapshot; wave 9 (W9-04-11) adds O29 Fix Request: 78 tables, O01 to O29.
        IEnumerable<string> expected = Enumerable.Range(1, 50).Where(n => n != 3).Select(n => "C" + n.ToString("D2"))
            .Concat(Enumerable.Range(1, 29).Select(n => "O" + n.ToString("D2")));
        Assert.Equal(expected, catalog.Entities.Select(e => e.ModelId));
        Assert.Equal(78, catalog.Entities.Count);
        Assert.Equal('M', catalog.Get("fix-request").HistoryClass);
        Assert.Equal(EntityStorage.Temporal, catalog.Get("fix-request").Storage);
        Assert.Equal("ops", catalog.Get("state-snapshot").Schema);
        Assert.Equal('A', catalog.Get("state-snapshot").HistoryClass);
        Assert.False(catalog.TryGet("preset", out _));

        // The data taxonomy (D-37; document 22, B22-14) replaced L01 Data Area with four configuration entities and three
        // operational ones, so data-area is gone from the model and the store has no table for it.
        Assert.False(catalog.TryGet("data-area", out _));
        Assert.False(Product.Engine.Core.Model.LogicalModel.Compiled.TryGet("data-area", out _));
        foreach (string key in new[] { "data-classification", "data-domain-level", "data-domain", "data-platform" })
        {
            Assert.True(catalog.Get(key).IsConfiguration, key);
            Assert.Equal("config", catalog.Get(key).Schema);
        }

        foreach (string key in new[] { "data-location", "data-mapping", "data-use" })
        {
            Assert.False(catalog.Get(key).IsConfiguration, key);
            Assert.Equal("ops", catalog.Get(key).Schema);
            Assert.Equal('E', catalog.Get(key).HistoryClass);
        }

        Assert.Contains("widget", Assert.Throws<InvalidOperationException>(() => catalog.Get("widget")).Message);
        Assert.Equal(catalog.Entities.Count, catalog.Entities.Select(e => e.Table).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void TablesSchemasAndHistoryTypesMatchTheColumnMap()
    {
        using JsonDocument map = JsonDocument.Parse(File.ReadAllText(Path.Combine(Paths.Source, "model", "generated", "column-map.json")));
        var checkedIds = new List<string>();
        foreach (JsonElement entity in map.RootElement.GetProperty("entities").EnumerateArray())
        {
            string id = entity.GetProperty("id").GetString()!;
            string name = entity.GetProperty("name").GetString()!;
            JsonElement azure = entity.GetProperty("azureSql");
            string? history = azure.GetProperty("history").ValueKind == JsonValueKind.String ? azure.GetProperty("history").GetString() : null;
            if (history == null || id == "C03")
            {
                Assert.False(EntityCatalog.Embedded.TryGet(EntityCatalog.EntityKey(name), out EntityInfo? none) && none.ModelId == id);
                continue;
            }

            EntityInfo info = EntityCatalog.Embedded.Get(EntityCatalog.EntityKey(name));
            Assert.Equal(id, info.ModelId);
            Assert.Equal(azure.GetProperty("table").GetString(), info.QualifiedTable);
            Assert.Equal(history, HistoryText(info.Storage));
            checkedIds.Add(id);
        }

        Assert.Equal(EntityCatalog.Embedded.Entities.Select(e => e.ModelId).OrderBy(i => i, StringComparer.Ordinal), checkedIds.OrderBy(i => i, StringComparer.Ordinal));
    }

    [Fact]
    public void HistoryTypesFollowTheHistoryClasses()
    {
        EntityCatalog catalog = EntityCatalog.Embedded;
        Assert.Equal(new[] { "C46", "O08", "O09", "O10" }, catalog.Entities.Where(e => e.Storage == EntityStorage.UpdatableLedger).Select(e => e.ModelId));
        // Wave 8 (W8-01-1): O28 State Snapshot is class A, an append-only ledger table.
        Assert.Equal(new[] { "C02", "O14", "O20", "O24", "O28" }, catalog.Entities.Where(e => e.Storage == EntityStorage.AppendOnlyLedger).Select(e => e.ModelId));
        // Wave 9: O29 Fix Request is class M, a temporal table.
        Assert.Equal(69, catalog.Entities.Count(e => e.Storage == EntityStorage.Temporal));
        Assert.All(new[] { "C47", "C48", "C49", "C50", "O25", "O26", "O27" }, id => Assert.Equal(EntityStorage.Temporal, catalog.Entities.Single(e => e.ModelId == id).Storage));
        Assert.Equal("audit", catalog.Get("audit-entry").Schema);
        Assert.Equal("config", catalog.Get("configuration-draft").Schema);
        Assert.Equal("ops", catalog.Get("approval-record").Schema);
        Assert.Equal("[ops].[ApprovalRecordHistory]", catalog.Get("approval-record").QualifiedHistoryTable);
        Assert.Null(catalog.Get("audit-entry").HistoryTable);
    }

    // Every entity a compiled snapshot holds has a table, so SeedVersion and activation never name a missing one.
    [Fact]
    public void EverySnapshotEntityHasATable()
    {
        foreach (string name in World.Version(1).Snapshot.Entities.Select(e => e.Name))
        {
            EntityInfo info = EntityCatalog.Embedded.Get(name);
            Assert.True(info.IsConfiguration, name);
        }
    }

    // Exactly the unique keys the in-memory store enforces, plus the version pair of C02 and O29's one open request per
    // item, which the row stores hold and the in-memory store leaves to the engine.
    [Fact]
    public void TheUniqueKeysAreTheInMemoryStoresPlusTheVersionPairAndTheOpenFixRequest()
    {
        var unique = EntityCatalog.Embedded.Entities
            .SelectMany(e => e.UniqueColumns.Select(c => e.Key + "." + c.JsonName))
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
        // Wave 8 (W8-01-5): the in-memory store holds state-snapshot.snapshotDay too, one row per UTC day. Wave 10
        // (W10-06): fix-request's signal, item entity and item ID among open requests (EntityInfo.UniqueScope).
        Assert.Equal(new[] { "audit-entry.requestKey", "configuration-set-version.configurationSet", "configuration-set-version.versionNumber", "deployment-record.idempotencyKey", "fix-request.itemEntity", "fix-request.itemId", "fix-request.signalKey", "state-snapshot.snapshotDay" }, unique);
        Assert.Equal(new[] { "fix-request" }, EntityCatalog.Embedded.Entities.Where(e => e.UniqueScope != null).Select(e => e.Key));

        // A closed request is outside the key's scope, so it holds no unique value; an open one holds its item.
        EntityInfo fix = EntityCatalog.Embedded.Get("fix-request");
        Assert.Equal("owner-coverage|business-application|a ", RowJson.UniqueValue(fix, CanonicalJson.Parse("{\"signalKey\":\"owner-coverage\",\"itemEntity\":\"business-application\",\"itemId\":\"a \",\"state\":\"open\"}"), "|"));
        Assert.Null(RowJson.UniqueValue(fix, CanonicalJson.Parse("{\"signalKey\":\"owner-coverage\",\"itemEntity\":\"business-application\",\"itemId\":\"a\",\"state\":\"closed\"}"), "|"));
        Assert.Null(RowJson.UniqueValue(fix, CanonicalJson.Parse("{\"signalKey\":\"owner-coverage\",\"itemEntity\":\"business-application\",\"itemId\":\"a\",\"state\":\"open \"}"), "|"));
        Assert.Null(RowJson.UniqueValue(fix, CanonicalJson.Parse("{\"signalKey\":\"owner-coverage\",\"itemEntity\":\"business-application\",\"itemId\":\"\",\"state\":\"open\"}"), "|"));
        Assert.Null(RowJson.UniqueValue(fix, CanonicalJson.Parse("{\"signalKey\":\"owner-coverage\",\"itemEntity\":\"business-application\",\"itemId\":\"a\"}"), "|"));
        Assert.All(EntityCatalog.Embedded.Entities, e => Assert.Equal(new[] { "PerformedByPrincipalId", "PerformedByActorKind" }, e.Promoted.Take(2).Select(p => p.SqlName)));
    }

    [Fact]
    public void PromotedValuesFollowTheStoredRowReaders()
    {
        EntityInfo set = EntityCatalog.Embedded.Get("configuration-set");
        PromotedColumn inForce = set.Promoted.Single(p => p.JsonName == "isInForce");
        PromotedColumn number = set.Promoted.Single(p => p.JsonName == "currentVersionNumber");
        Assert.Equal(true, inForce.ValueOf(CanonicalJson.Parse("{\"isInForce\":true}")));
        Assert.Equal(false, inForce.ValueOf(CanonicalJson.Parse("{\"isInForce\":1}")));
        Assert.Equal(3, number.ValueOf(CanonicalJson.Parse("{\"currentVersionNumber\":3}")));
        Assert.Null(number.ValueOf(CanonicalJson.Parse("{\"currentVersionNumber\":\"3\"}")));
        Assert.Null(number.ValueOf(CanonicalJson.Parse("{\"currentVersionNumber\":3000000000}")));

        PromotedColumn request = EntityCatalog.Embedded.Get("audit-entry").Promoted.Single(p => p.IsUnique);
        Assert.Null(request.ValueOf(CanonicalJson.Parse("{\"requestKey\":\"\"}")));
        Assert.Equal("k", request.ValueOf(CanonicalJson.Parse("{\"requestKey\":\"k\"}")));
        Assert.True(request.IsTooLong(CanonicalJson.Parse("{\"requestKey\":\"" + new string('k', 401) + "\"}")));
        Assert.Equal("nvarchar(400) COLLATE Latin1_General_BIN2", request.SqlType);
    }

    // O06 Owner Assignment names exactly one subject, and its Subject Kind names that one; an empty kind means the
    // application, so every row written before the data taxonomy passes (document 22, section 2.6 and B22-14).
    [Fact]
    public void AnOwnerAssignmentNamesExactlyOneSubjectOfItsKind()
    {
        SubjectCheck check = EntityCatalog.Embedded.Get("owner-assignment").SubjectCheck!;
        Assert.Equal("OneSubject", check.Name);
        Assert.Equal("subjectKind", check.KindColumn);
        Assert.Equal(new[] { "businessApplication", "subjectDataDomain", "subjectDataLocation" }, check.Subjects.Select(s => s.Value));
        Assert.Null(check.Problem(CanonicalJson.Parse("{\"businessApplication\":\"a\",\"ownerRole\":\"business-owner\"}")));
        Assert.Null(check.Problem(CanonicalJson.Parse("{\"businessApplication\":\"a\",\"subjectKind\":\"business-application\"}")));
        Assert.Null(check.Problem(CanonicalJson.Parse("{\"subjectDataDomain\":\"payroll\",\"subjectKind\":\"data-domain\",\"businessApplication\":null}")));
        Assert.Null(check.Problem(CanonicalJson.Parse("{\"subjectDataLocation\":\"l\",\"subjectKind\":\"data-location\",\"subjectDataDomain\":\"\"}")));
        Assert.Contains("sets 0 of the subject columns", check.Problem(CanonicalJson.Parse("{\"ownerRole\":\"data-owner\"}")));
        Assert.Contains("sets 2 of the subject columns", check.Problem(CanonicalJson.Parse("{\"businessApplication\":\"a\",\"subjectDataDomain\":\"payroll\",\"subjectKind\":\"data-domain\"}")));
        Assert.Contains("but sets subjectDataDomain instead of businessApplication", check.Problem(CanonicalJson.Parse("{\"subjectDataDomain\":\"payroll\"}")));
        Assert.Contains("\"business-application\" but sets subjectDataDomain", check.Problem(CanonicalJson.Parse("{\"subjectDataDomain\":\"payroll\",\"subjectKind\":\"business-application\"}")));
        Assert.Contains("not one of", check.Problem(CanonicalJson.Parse("{\"businessApplication\":\"a\",\"subjectKind\":\"Business Application\"}")));

        // No other entity has a store-level subject check: O09 Decision's subjects stay the engine's (B22-14).
        Assert.Equal(new[] { "owner-assignment" }, EntityCatalog.Embedded.Entities.Where(e => e.SubjectCheck != null).Select(e => e.Key));
    }

    [Fact]
    public void AnEntityKeyIsTheLogicalNameInKebabCase()
    {
        Assert.Equal("approval-record", EntityCatalog.EntityKey("Approval Record"));
        Assert.Equal("tier", EntityCatalog.EntityKey("Tier"));
        Assert.Equal("configuration-set-version", EntityCatalog.EntityKey("Configuration  Set Version"));
    }

    private static string HistoryText(EntityStorage storage)
    {
        switch (storage)
        {
            case EntityStorage.Temporal:
                return "system-versioned temporal table";
            case EntityStorage.UpdatableLedger:
                return "updatable ledger table";
            default:
                return "append-only ledger table";
        }
    }
}
