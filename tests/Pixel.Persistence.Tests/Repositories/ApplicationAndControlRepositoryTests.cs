using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Tests.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public class ApplicationAndControlRepositoryTests
{
    private static readonly RenderArgs<BsonDocument> RenderArgs =
        new(BsonSerializer.SerializerRegistry.GetSerializer<BsonDocument>(), BsonSerializer.SerializerRegistry);

    [Test(Description = "Returns applications that support the requested platform and were updated after the cutoff.")]
    public async Task ApplicationChangeFeedFiltersByPlatformAndUsesAStrictTimestamp()
    {
        var applications = new MongoCollectionHarness<BsonDocument>();
        applications.ReturnFind(
            new BsonDocument { { "ApplicationId", "web" }, { "SupportedPlatforms", new BsonArray { "web", "mobile" } } },
            new BsonDocument { { "ApplicationId", "desktop" }, { "SupportedPlatforms", new BsonArray { "desktop" } } });
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, TestMongoSettings.Create(),
            new MongoDatabaseHarness().AddCollection(applications.Collection).Database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());
        var since = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);

        var result = await repository.GetAllApplications("web", since);

        var application = (IDictionary<string, object>)result.Single();
        Assert.Multiple(() =>
        {
            Assert.That(application["ApplicationId"], Is.EqualTo("web"));
            Assert.That(applications.RenderCapturedFilter()["LastUpdated"]["$gt"], Is.EqualTo(new BsonDateTime(since)));
        });
    }

    [TestCase(false, Description = "Soft-deletes the application and cascades to its controls and prefabs when there are no project references.")]
    [TestCase(true, Description = "Rejects deletion without cascading when a project references the application.")]
    public async Task ApplicationDeletionCascadesOnlyWhenThereAreNoProjectReferences(bool isReferenced)
    {
        var applications = Substitute.For<IMongoCollection<BsonDocument>>();
        var references = Substitute.For<IMongoCollection<ProjectReferences>>();
        var controls = Substitute.For<IControlRepository>();
        var prefabs = Substitute.For<IPrefabsRepository>();
        references.CountDocumentsAsync(Arg.Any<FilterDefinition<ProjectReferences>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(isReferenced ? 1L : 0L);
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, TestMongoSettings.Create(),
            new MongoDatabaseHarness().AddCollection(applications).AddCollection(references).Database, controls, prefabs);

        if (isReferenced)
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeleteAsync("app"));
            await applications.DidNotReceiveWithAnyArgs().FindOneAndUpdateAsync<BsonDocument>(null, null, null, default);
            await controls.DidNotReceive().DeleteAllControlsForApplicationAsync("app");
            await prefabs.DidNotReceive().DeleteAllPrefabsForApplicationAsync("app");
        }
        else
        {
            UpdateDefinition<BsonDocument> update = null;
            applications.FindOneAndUpdateAsync<BsonDocument>(Arg.Any<FilterDefinition<BsonDocument>>(),
                    Arg.Do<UpdateDefinition<BsonDocument>>(value => update = value),
                    Arg.Any<FindOneAndUpdateOptions<BsonDocument, BsonDocument>>(), Arg.Any<CancellationToken>())
                .Returns(new BsonDocument());

            await repository.DeleteAsync("app");

            Assert.That(update.Render(RenderArgs)["$set"]["IsDeleted"].AsBoolean, Is.True);
            await controls.Received(1).DeleteAllControlsForApplicationAsync("app");
            await prefabs.Received(1).DeleteAllPrefabsForApplicationAsync("app");
        }
    }

    [TestCase(false, Description = "Inserts a new control version with an initial revision and timestamp after checking its full identity.")]
    [TestCase(true, Description = "Rejects a duplicate application, control, and version combination without writing.")]
    public async Task ControlAddChecksTheVersionTogetherWithApplicationAndControlIdentity(bool exists)
    {
        var controls = Substitute.For<IMongoCollection<BsonDocument>>();
        FilterDefinition<BsonDocument> filter = null;
        controls.CountDocumentsAsync(Arg.Do<FilterDefinition<BsonDocument>>(value => filter = value),
                Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(exists ? 1L : 0L);
        using var client = new MongoClient("mongodb://127.0.0.1:1");
        var settings = TestMongoSettings.Create();
        var database = new MongoDatabaseHarness().UseDriverMetadata(client.GetDatabase(settings.DatabaseName))
            .AddCollection(controls).Database;
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var control = new BsonDocument { { "ApplicationId", "app" }, { "ControlId", "login" }, { "Version", "2.0" } };

        if (exists)
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddControl(control));
            await controls.DidNotReceiveWithAnyArgs().InsertOneAsync(null, null, default);
        }
        else
        {
            await repository.AddControl(control);
            await controls.Received(1).InsertOneAsync(Arg.Is<BsonDocument>(item =>
                item["Revision"].AsInt32 == 1 && item.Contains("LastUpdated")), Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        }

        var query = filter.Render(RenderArgs);
        Assert.Multiple(() =>
        {
            Assert.That(query["ApplicationId"].AsString, Is.EqualTo("app"));
            Assert.That(query["ControlId"].AsString, Is.EqualTo("login"));
            Assert.That(query["Version"].AsString, Is.EqualTo("2.0"));
        });
    }
}
