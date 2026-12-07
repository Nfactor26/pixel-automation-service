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
    [TestCase(true, Description = "Rejects a deleted control without issuing an update.")]
    public async Task ControlUpdateWritesOnlyForExistingActiveControl(bool deleted)
    {
        var controls = Substitute.For<IMongoCollection<BsonDocument>>();
        controls.CountDocumentsAsync(Arg.Any<FilterDefinition<BsonDocument>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(1L, deleted ? 1L : 0L);
        FilterDefinition<BsonDocument> filter = null;
        UpdateDefinition<BsonDocument> update = null;
        controls.FindOneAndUpdateAsync<BsonDocument>(Arg.Do<FilterDefinition<BsonDocument>>(value => filter = value),
                Arg.Do<UpdateDefinition<BsonDocument>>(value => update = value), Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>())
            .Returns(new BsonDocument());
        var repository = CreateControlRepository(controls, Substitute.For<IMongoCollection<ProjectReferences>>());
        var payload = new BsonDocument
        {
            ["ApplicationId"] = "app", ["ControlId"] = "login", ["Version"] = "1.0",
            ["ControlName"] = "Login", ["GroupName"] = "Auth", ["ControlImage"] = "image.png",
            ["ControlDetails"] = new BsonDocument("selector", "#login"), ["IsDeleted"] = false
        };

        if (deleted)
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateControl(payload));
            await controls.DidNotReceiveWithAnyArgs().FindOneAndUpdateAsync<BsonDocument>(null, null, null, default);
        }
        else
        {
            await repository.UpdateControl(payload);
            var rendered = update.Render(BsonArgs).AsBsonDocument;
            Assert.Multiple(() =>
            {
                Assert.That(filter.Render(BsonArgs)["ApplicationId"].AsString, Is.EqualTo("app"));
                Assert.That(filter.Render(BsonArgs)["ControlId"].AsString, Is.EqualTo("login"));
                Assert.That(rendered["$set"]["ControlName"].AsString, Is.EqualTo("Login"));
                Assert.That(rendered.Contains("$inc"), Is.True);
            });
        }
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
