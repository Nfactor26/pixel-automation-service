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
    [TestCase("missing", Description = "Rejects an update for a missing control and leaves the collection without that control.")]
    [TestCase("active", Description = "Updates the stored name and increments the revision of an active control.")]
    [TestCase("deleted", Description = "Rejects an update for a soft-deleted control and preserves its stored fields.")]
    public async Task ControlUpdateOnlyChangesAnExistingActiveControl(string state)
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var application = Guid.NewGuid().ToString("N");
        var update = NewControl(application, "field", "1.0", "Renamed");
        if (state != "missing")
            await repository.AddControl(NewControl(application, "field", "1.0", "Original", state == "deleted"));

        if (state == "active")
            await repository.UpdateControl(update);
        else
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateControl(update));

        var controls = database.GetCollection<BsonDocument>(settings.ControlsCollectionName);
        var stored = await controls.Find(Builders<BsonDocument>.Filter.Eq("ApplicationId", application)).SingleOrDefaultAsync();
        if (state == "missing")
        {
            Assert.That(stored, Is.Null);
            return;
        }
        Assert.That(stored["ControlName"].AsString, Is.EqualTo(state == "active" ? "Renamed" : "Original"));
        Assert.That(stored["Revision"].AsInt32, Is.EqualTo(state == "active" ? 2 : 1));
        Assert.That(stored["IsDeleted"].AsBoolean, Is.EqualTo(state == "deleted"));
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
