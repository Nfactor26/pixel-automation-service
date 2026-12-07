using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Tests.Infrastructure;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public sealed class ApplicationControlWriteCoverageTests
{
    private static readonly RenderArgs<BsonDocument> BsonArgs = new(BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(), BsonSerializer.SerializerRegistry);

    [TestCase(false, Description = "Updates an active control and increments its revision through the application and control ID filter.")]
    [TestCase(true, Description = "Rejects a missing or deleted exact version without updating a sibling.")]
    public async Task ControlUpdateWritesOnlyForExistingActiveControl(bool deleted)
    {
        var controls = Substitute.For<IMongoCollection<BsonDocument>>();
        FilterDefinition<BsonDocument> filter = null;
        UpdateDefinition<BsonDocument> update = null;
        controls.FindOneAndUpdateAsync<BsonDocument>(Arg.Do<FilterDefinition<BsonDocument>>(value => filter = value),
                Arg.Do<UpdateDefinition<BsonDocument>>(value => update = value), Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(deleted ? null : new BsonDocument()));
        var repository = CreateControlRepository(controls, Substitute.For<IMongoCollection<ProjectReferences>>());
        var payload = new BsonDocument
        {
            ["ApplicationId"] = "app", ["ControlId"] = "login", ["Version"] = "2.0.0.0",
            ["ControlName"] = "Login", ["GroupName"] = "Auth", ["ControlImage"] = "image.png",
            ["ControlDetails"] = new BsonDocument("selector", "#login"), ["IsDeleted"] = false
        };

        if (deleted)
        {
            var error = Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateControl(payload));
            Assert.That(error.Message, Does.Contain("version '2.0.0.0'").And.Contain("does not exist or is deleted"));
        }
        else
        {
            await repository.UpdateControl(payload);
            var rendered = update.Render(BsonArgs).AsBsonDocument;
            var renderedFilter = filter.Render(BsonArgs);
            Assert.Multiple(() =>
            {
                Assert.That(renderedFilter["ApplicationId"].AsString, Is.EqualTo("app"));
                Assert.That(renderedFilter["ControlId"].AsString, Is.EqualTo("login"));
                Assert.That(renderedFilter["Version"].AsString, Is.EqualTo("2.0.0.0"));
                Assert.That(renderedFilter["IsDeleted"]["$ne"].AsBoolean, Is.True);
                Assert.That(rendered["$set"]["ControlName"].AsString, Is.EqualTo("Login"));
                Assert.That(rendered["$set"]["GroupName"].AsString, Is.EqualTo("Auth"));
                Assert.That(rendered["$set"]["ControlImage"].AsString, Is.EqualTo("image.png"));
                Assert.That(rendered["$set"]["ControlDetails"]["selector"].AsString, Is.EqualTo("#login"));
                Assert.That(rendered["$set"].AsBsonDocument.Contains("LastUpdated"), Is.True);
                Assert.That(rendered.Contains("$inc"), Is.True);
            });
        }
        await controls.Received(1).FindOneAndUpdateAsync<BsonDocument>(
            Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<UpdateDefinition<BsonDocument>>(),
            Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>());
        _ = controls.DidNotReceive().CountDocumentsAsync(Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>());
    }

    [TestCase("missing", Description = "Rejects a control update with no version field.")]
    [TestCase("number", Description = "Rejects a numeric BSON version instead of the stored string representation.")]
    [TestCase("", Description = "Rejects an empty version string.")]
    [TestCase("   ", Description = "Rejects a whitespace-only version string.")]
    [TestCase("not-a-version", Description = "Rejects a malformed version string.")]
    public void ControlUpdateRejectsMissingOrInvalidVersionBeforeDatabaseWrite(string versionCase)
    {
        var controls = Substitute.For<IMongoCollection<BsonDocument>>();
        var repository = CreateControlRepository(controls, Substitute.For<IMongoCollection<ProjectReferences>>());
        var payload = new BsonDocument
        {
            ["ApplicationId"] = "app", ["ControlId"] = "login",
            ["ControlName"] = "Login", ["GroupName"] = "Auth", ["ControlImage"] = "image.png",
            ["ControlDetails"] = new BsonDocument(), ["IsDeleted"] = false
        };
        if (versionCase == "number") payload["Version"] = 2;
        else if (versionCase != "missing") payload["Version"] = versionCase;

        var error = Assert.ThrowsAsync<ArgumentException>(() => repository.UpdateControl(payload));

        Assert.That(error.Message, Does.Contain("Control Version is required and must be a valid version string."));
        _ = controls.DidNotReceive().FindOneAndUpdateAsync<BsonDocument>(
            Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<UpdateDefinition<BsonDocument>>(),
            Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>());
        _ = controls.DidNotReceive().CountDocumentsAsync(Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>());
    }

    [TestCase("ApplicationId", Description = "Keeps the application ID whitespace guard on updates.")]
    [TestCase("ControlId", Description = "Keeps the control ID whitespace guard on updates.")]
    public void ControlUpdateKeepsIdentityWhitespaceGuards(string identityField)
    {
        var controls = Substitute.For<IMongoCollection<BsonDocument>>();
        var repository = CreateControlRepository(controls, Substitute.For<IMongoCollection<ProjectReferences>>());
        var payload = new BsonDocument
        {
            ["ApplicationId"] = "app", ["ControlId"] = "login", ["Version"] = "2.0.0.0",
            ["ControlName"] = "Login", ["GroupName"] = "Auth", ["ControlImage"] = "image.png",
            ["ControlDetails"] = new BsonDocument(), ["IsDeleted"] = false
        };
        payload[identityField] = "  ";

        Assert.ThrowsAsync<ArgumentException>(() => repository.UpdateControl(payload));
        _ = controls.DidNotReceive().FindOneAndUpdateAsync<BsonDocument>(
            Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<UpdateDefinition<BsonDocument>>(),
            Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>());
    }

    [TestCase(0, false, Description = "Soft-deletes the requested control when no project references it.")]
    [TestCase(1, true, Description = "Rejects deletion when a project references the control and issues no update.")]
    public async Task ControlDeleteChecksReferencesBeforeSoftDelete(long referenceCount, bool throws)
    {
        var controls = Substitute.For<IMongoCollection<BsonDocument>>();
        var references = Substitute.For<IMongoCollection<ProjectReferences>>();
        FilterDefinition<ProjectReferences> capturedReferenceFilter = null;
        references.CountDocumentsAsync(Arg.Do<FilterDefinition<ProjectReferences>>(filter => capturedReferenceFilter = filter), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(referenceCount);
        FilterDefinition<BsonDocument> capturedControlFilter = null;
        UpdateDefinition<BsonDocument> capturedUpdate = null;
        controls.UpdateManyAsync(Arg.Do<FilterDefinition<BsonDocument>>(filter => capturedControlFilter = filter), Arg.Do<UpdateDefinition<BsonDocument>>(update => capturedUpdate = update), Arg.Any<UpdateOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null)));
        var repository = CreateControlRepository(controls, references);

        if (throws)
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeleteControlAsync("app", "login"));
            await controls.DidNotReceiveWithAnyArgs().UpdateManyAsync(null, null, null, default);
        }
        else
        {
            await repository.DeleteControlAsync("app", "login");
            var update = capturedUpdate.Render(BsonArgs).AsBsonDocument;
            Assert.Multiple(() =>
            {
                Assert.That(capturedControlFilter.Render(BsonArgs)["ApplicationId"].AsString, Is.EqualTo("app"));
                Assert.That(capturedControlFilter.Render(BsonArgs)["ControlId"].AsString, Is.EqualTo("login"));
                Assert.That(update["$set"]["IsDeleted"].AsBoolean, Is.True);
            });
        }
        Assert.That(capturedReferenceFilter.Render(new RenderArgs<ProjectReferences>(BsonSerializer.SerializerRegistry.GetSerializer<ProjectReferences>(), BsonSerializer.SerializerRegistry)).ToJson(), Does.Contain("login"));
    }

    [Test(Description = "Stores the application ID, initial revision, and timestamp, and rejects malformed input.")]
    public async Task ApplicationAddStoresIdentityAndServerFieldsAndRejectsMalformedPayload()
    {
        var applications = Substitute.For<IMongoCollection<BsonDocument>>();
        applications.CountDocumentsAsync(Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>()).Returns(0L);
        var repository = CreateApplicationRepository(applications, Substitute.For<IMongoCollection<ProjectReferences>>());
        const string payload = "{ ApplicationDetails: { ApplicationId: 'web', ApplicationName: 'Portal' }, ApplicationType: 'Web', SupportedPlatforms: ['web'], IsDeleted: false }";

        await repository.AddApplication(payload);

        await applications.Received(1).InsertOneAsync(Arg.Is<BsonDocument>(doc =>
            doc["ApplicationId"].AsString == "web" && doc["Revision"].AsInt32 == 1 && doc.Contains("LastUpdated")),
            Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        Assert.ThrowsAsync<ArgumentException>(() => repository.AddApplication("not-json"));
    }

    [Test(Description = "Persists application details and the delete flag and increments the revision.")]
    public async Task ApplicationUpdateChangesDetailsAndIncrementsRevision()
    {
        var applications = Substitute.For<IMongoCollection<BsonDocument>>();
        applications.CountDocumentsAsync(Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>()).Returns(1L);
        UpdateDefinition<BsonDocument> update = null;
        applications.FindOneAndUpdateAsync<BsonDocument>(Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Do<UpdateDefinition<BsonDocument>>(value => update = value),
                Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>())
            .Returns(new BsonDocument());
        var repository = CreateApplicationRepository(applications, Substitute.For<IMongoCollection<ProjectReferences>>());
        const string payload = "{ ApplicationDetails: { ApplicationId: 'web', ApplicationName: 'Updated' }, IsDeleted: true }";

        await repository.UpdateApplication(payload);

        var rendered = update.Render(BsonArgs).AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(rendered["$set"]["ApplicationDetails"]["ApplicationName"].AsString, Is.EqualTo("Updated"));
            Assert.That(rendered["$set"]["IsDeleted"].AsBoolean, Is.True);
            Assert.That(rendered.Contains("$inc"), Is.True);
        });
    }

    private static ControlRepository CreateControlRepository(IMongoCollection<BsonDocument> controls, IMongoCollection<ProjectReferences> references)
    {
        var settings = TestMongoSettings.Create();
        using var client = new MongoClient("mongodb://127.0.0.1:1");
        var database = new MongoDatabaseHarness().UseDriverMetadata(client.GetDatabase(settings.DatabaseName))
            .AddCollection(controls).AddCollection(references).Database;
        return new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
    }

    private static ApplicationRepository CreateApplicationRepository(IMongoCollection<BsonDocument> applications, IMongoCollection<ProjectReferences> references)
    {
        var database = new MongoDatabaseHarness().AddCollection(applications).AddCollection(references).Database;
        return new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, TestMongoSettings.Create(), database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());
    }
}
