using System;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [TestCase("second-inserted", Description = "Updates the second-inserted version and leaves the first version unchanged.")]
    [TestCase("missing-exact-version", Description = "Rejects a missing exact version even when a sibling version is active.")]
    [TestCase("deleted-exact-version", Description = "Rejects a deleted exact version even when a sibling version is active.")]
    [TestCase("deleted-sibling", Description = "Updates an active exact version when a sibling version is deleted.")]
    [TestCase("single-version", Description = "Updates the only stored version of the control.")]
    [TestCase("legacy-active", Description = "Updates a legacy control whose IsDeleted field is absent.")]
    public async Task ControlUpdateTargetsOnlyTheExactActiveVersion(string scenario)
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var application = Guid.NewGuid().ToString("N");
        var controls = database.GetCollection<BsonDocument>(settings.ControlsCollectionName);
        var targetVersion = scenario == "single-version" ? "1.0" : "2.0.0.0";
        var first = NewControl(application, "field", "1.0", "First", scenario == "deleted-sibling");
        first.Add("CustomSiblingField", "leave-unchanged");
        await repository.AddControl(first);
        if (scenario != "single-version" && scenario != "missing-exact-version")
        {
            var second = NewControl(application, "field", targetVersion, "Second", scenario == "deleted-exact-version");
            second.Add("CustomTargetField", "preserve");
            if (scenario == "legacy-active")
            {
                second.Remove("IsDeleted");
                second.Add("LastUpdated", new DateTime(2019, 1, 2, 3, 4, 5, DateTimeKind.Utc));
                second.Add("Revision", 1);
                await controls.InsertOneAsync(second);
            }
            else
            {
                await repository.AddControl(second);
            }
        }

        var originalTimestamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await controls.UpdateOneAsync(
            Builders<BsonDocument>.Filter.Eq("ApplicationId", application) & Builders<BsonDocument>.Filter.Eq("Version", targetVersion),
            Builders<BsonDocument>.Update.Set("LastUpdated", originalTimestamp));
        var scope = Builders<BsonDocument>.Filter.Eq("ApplicationId", application) & Builders<BsonDocument>.Filter.Eq("ControlId", "field");
        var before = await controls.Find(scope).ToListAsync();

        var update = NewControl(application, "field", targetVersion, "Renamed");
        update["ControlImage"] = "preview-updated.png";
        update["GroupName"] = "Updated group";
        update["ControlDetails"] = new BsonDocument("Locator", new BsonDocument("Css", "#renamed"));

        var shouldUpdate = scenario == "second-inserted" || scenario == "deleted-sibling" || scenario == "single-version" || scenario == "legacy-active";
        if (shouldUpdate)
            await repository.UpdateControl(update);
        else
        {
            var error = Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateControl(update));
            Assert.That(error.Message, Does.Contain($"version '{targetVersion}'").And.Contain("does not exist or is deleted"));
        }

        var stored = await controls.Find(scope).ToListAsync();
        if (!shouldUpdate)
        {
            Assert.That(stored, Has.Count.EqualTo(scenario == "missing-exact-version" ? 1 : 2));
            Assert.That(stored, Is.EqualTo(before));
            return;
        }

        var target = stored.Single(document => document["Version"] == targetVersion);
        Assert.Multiple(() =>
        {
            Assert.That(target["ControlName"].AsString, Is.EqualTo("Renamed"));
            Assert.That(target["ControlImage"].AsString, Is.EqualTo("preview-updated.png"));
            Assert.That(target["GroupName"].AsString, Is.EqualTo("Updated group"));
            Assert.That(target["ControlDetails"]["Locator"]["Css"].AsString, Is.EqualTo("#renamed"));
            Assert.That(target["LastUpdated"].ToUniversalTime(), Is.GreaterThan(originalTimestamp));
            Assert.That(target["Revision"].AsInt32, Is.EqualTo(2));
            if (scenario == "second-inserted")
                Assert.That(target["CustomTargetField"].AsString, Is.EqualTo("preserve"));
        });
        foreach (var siblingBefore in before.Where(document => document["Version"].AsString != targetVersion))
            Assert.That(stored.Single(document => document["Version"] == siblingBefore["Version"]), Is.EqualTo(siblingBefore));
    }

    [TestCase("", Description = "Rejects empty input for both control creation and update.")]
    [TestCase("{invalid", Description = "Rejects malformed JSON for both control creation and update.")]
    public void ControlWritesRejectMalformedDocuments(string payload)
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        Assert.ThrowsAsync<ArgumentException>(() => repository.AddControl(payload));
        Assert.ThrowsAsync<ArgumentException>(() => repository.UpdateControl(payload));
    }

    [TestCase(false, Description = "Marks unreferenced control versions deleted while preserving sibling controls and other applications.")]
    [TestCase(true, Description = "Blocks individual deletion when referenced and keeps the subsequent application-wide delete scoped to its application.")]
    public async Task ControlDeletionChecksReferencesAndKeepsOtherApplicationsIntact(bool referenced)
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var application = Guid.NewGuid().ToString("N");
        var otherApplication = $"other-{application}";
        await repository.AddControl(NewControl(application, "shared", "1.0"));
        await repository.AddControl(NewControl(application, "shared", "2.0"));
        await repository.AddControl(NewControl(application, "sibling", "1.0"));
        await repository.AddControl(NewControl(otherApplication, "shared", "1.0"));
        var references = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        await references.AddProjectReferences(Guid.NewGuid().ToString("N"), "1.0", new ProjectReferences
        {
            ControlReferences = [new ControlReference { ApplicationId = referenced ? application : otherApplication, ControlId = "shared", Version = new Version(1, 0) }]
        });

        if (referenced)
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeleteControlAsync(application, "shared"));
        else
            await repository.DeleteControlAsync(application, "shared");

        var controls = database.GetCollection<BsonDocument>(settings.ControlsCollectionName);
        var stored = await controls.Find(Builders<BsonDocument>.Filter.Eq("ApplicationId", application)).ToListAsync();
        Assert.That(stored.Where(item => item["ControlId"] == "shared").Select(item => item["IsDeleted"].AsBoolean),
            Is.EqualTo(new[] { !referenced, !referenced }));
        Assert.That(await repository.IsControlDeleted(application, "sibling"), Is.False);
        Assert.That(await repository.IsControlDeleted(otherApplication, "shared"), Is.False);

        await repository.DeleteAllControlsForApplicationAsync(application);
        Assert.That(await repository.IsControlDeleted(application, "shared"), Is.True);
        Assert.That(await repository.IsControlDeleted(application, "sibling"), Is.True);
        Assert.That(await repository.IsControlDeleted(otherApplication, "shared"), Is.False);
    }

    [Test(Description = "Reads control documents and images by version and deletes one image version without affecting other versions or applications.")]
    public async Task ControlFilesIncludeVersionedDocumentsAndImagesForOnlyTheRequestedIdentity()
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var application = Guid.NewGuid().ToString("N");
        const string control = "field";
        var firstImage = new ControlImageMetaData { ApplicationId = application, ControlId = control, Version = "1.0", FileName = "control.png" };
        var secondImage = new ControlImageMetaData { ApplicationId = application, ControlId = control, Version = "2.0", FileName = "control.png" };
        await repository.AddControl(NewControl(application, control, "1.0", "First"));
        await repository.AddControl(NewControl(application, control, "2.0", "Second"));
        await repository.AddControl(NewControl(application, "unrelated", "1.0"));
        await repository.AddControl(NewControl($"other-{application}", control, "1.0"));
        await repository.AddOrUpdateControlImage(firstImage, [1, 2]);
        await repository.AddOrUpdateControlImage(secondImage, [3, 4]);
        await repository.AddOrUpdateControlImage(new ControlImageMetaData
        {
            ApplicationId = $"other-{application}", ControlId = control, Version = "1.0", FileName = "control.png"
        }, [5]);

        var files = await ReadAllAsync(repository.GetControlFiles(application, control));
        var documents = files.Where(file => file.Type == "ControlFile").ToDictionary(file => file.Version);
        var images = files.Where(file => file.Type == "ControlImage").ToDictionary(file => file.Version);
        Assert.That(documents.Keys, Is.EquivalentTo(new[] { "1.0", "2.0" }));
        Assert.That(images.Keys, Is.EquivalentTo(new[] { "1.0", "2.0" }));
        foreach (var (version, expectedName) in new[] { ("1.0", "First"), ("2.0", "Second") })
        {
            var file = documents[version];
            Assert.That(file.FileName, Is.EqualTo("field.dat"));
            using var json = JsonDocument.Parse(Encoding.UTF8.GetString(file.Bytes).TrimStart('\uFEFF'));
            Assert.That(json.RootElement.GetProperty("ControlName").GetString(), Is.EqualTo(expectedName));
        }
        Assert.That(images["1.0"].Bytes, Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That(images["2.0"].Bytes, Is.EqualTo(new byte[] { 3, 4 }));
        Assert.That(await ReadAllAsync(repository.GetControlFiles(application, "missing")), Is.Empty);

        await repository.DeleteImageAsync(firstImage);
        var remaining = (await ReadAllAsync(repository.GetControlFiles(application, control))).Where(file => file.Type == "ControlImage");
        Assert.That(remaining.Single().Version, Is.EqualTo("2.0"));
        Assert.That((await repository.GetAllControlImagesForApplication($"other-{application}", DateTime.UnixEpoch)).Single().Bytes,
            Is.EqualTo(new byte[] { 5 }));
    }

    [Test(Description = "Returns only controls for the requested application whose update timestamp is strictly after the cutoff.")]
    public async Task ControlChangeFeedUsesAStrictTimestampAndApplicationScope()
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var application = Guid.NewGuid().ToString("N");
        var cutoff = new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        BsonDocument Change(string owner, string control, DateTime updated)
        {
            var document = NewControl(owner, control, "1.0");
            document.Add("LastUpdated", updated);
            return document;
        }
        var controls = database.GetCollection<BsonDocument>(settings.ControlsCollectionName);
        await controls.InsertManyAsync(new[]
        {
            Change(application, "before", cutoff.AddMilliseconds(-1)), Change(application, "boundary", cutoff),
            Change(application, "after", cutoff.AddMilliseconds(1)), Change("unrelated", "other-application", cutoff.AddMilliseconds(1))
        });

        var changes = await repository.GetAllControlsForApplication(application, cutoff);
        var expected = (System.Collections.Generic.IDictionary<string, object>)changes.Single();
        Assert.That(expected["ControlId"], Is.EqualTo("after"));
    }

    private static BsonDocument NewControl(string application, string control, string version, string name = "Control", bool deleted = false) => new()
    {
        { "ApplicationId", application }, { "ControlId", control }, { "Version", version }, { "ControlName", name },
        { "GroupName", "Form" }, { "ControlImage", "control.png" }, { "ControlDetails", new BsonDocument() }, { "IsDeleted", deleted }
    };
}
