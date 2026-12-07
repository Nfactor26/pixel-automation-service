using Microsoft.Extensions.Logging;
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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public sealed class ProjectScopedRepositoryTests
{
    [Test(Description = "Checks the requested prefab ID and the soft-delete flag together.")]
    public async Task PrefabsRepository_IsPrefabDeleted_UsesIdAndSoftDeleteFlag()
    {
        var collection = Substitute.For<IMongoCollection<PrefabProject>>();
        FilterDefinition<PrefabProject> captured = null;
        collection.CountDocumentsAsync(
                Arg.Do<FilterDefinition<PrefabProject>>(filter => captured = filter),
                Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(1L));
        var database = new MongoDatabaseHarness().AddCollection(collection).Database;
        var repository = new PrefabsRepository(Substitute.For<ILogger<PrefabsRepository>>(), TestMongoSettings.Create(), database,
            Substitute.For<IPrefabFilesRepository>(), Substitute.For<IReferencesRepository>());

        Assert.That(await repository.IsPrefabDeleted("prefab-a"), Is.True);
        var rendered = captured.Render(new RenderArgs<PrefabProject>(BsonSerializer.SerializerRegistry.GetSerializer<PrefabProject>(), BsonSerializer.SerializerRegistry));
        Assert.That(rendered["ProjectId"].AsString, Is.EqualTo("prefab-a"));
        Assert.That(rendered["IsDeleted"].AsBoolean, Is.True);
    }

    [Test(Description = "Rejects deletion when a project references the prefab.")]
    public async Task PrefabsRepository_DeletePrefab_RejectsPrefabUsedByAProject()
    {
        var collection = Substitute.For<IMongoCollection<PrefabProject>>();
        var references = Substitute.For<IReferencesRepository>();
        references.IsPrefabInUse("prefab-a").Returns(Task.FromResult(true));
        var database = new MongoDatabaseHarness().AddCollection(collection).Database;
        var repository = new PrefabsRepository(Substitute.For<ILogger<PrefabsRepository>>(), TestMongoSettings.Create(), database,
            Substitute.For<IPrefabFilesRepository>(), references);

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeletePrefabAsync("prefab-a"));
        _ = collection.DidNotReceive().FindOneAndUpdateAsync<PrefabProject>(
            Arg.Any<FilterDefinition<PrefabProject>>(), Arg.Any<UpdateDefinition<PrefabProject>>());
    }

    [Test(Description = "Adds fixture membership to the reference document for the requested project and version.")]
    public async Task ReferencesRepository_AddFixture_UpdatesOnlyTheRequestedProjectVersion()
    {
        var collection = new MongoCollectionHarness<ProjectReferences>();
        collection.CaptureUpdate();
        var database = new MongoDatabaseHarness().AddCollection(collection.Collection).Database;
        var repository = new ReferencesRepository(Substitute.For<ILogger<ReferencesRepository>>(), TestMongoSettings.Create(), database);

        await repository.AddFixtureAsync("project-a", "2.4", "fixture-9");

        var filter = collection.RenderCapturedFilter();
        var update = collection.RenderCapturedUpdate();
        Assert.That(filter["ProjectId"].AsString, Is.EqualTo("project-a"));
        Assert.That(filter["ProjectVersion"].AsString, Is.EqualTo("2.4"));
        Assert.That(update["$push"]["Fixtures"].AsString, Is.EqualTo("fixture-9"));
    }

    [Test(Description = "Uses an exclusive timestamp cutoff and keeps soft-deleted fixtures in the change feed.")]
    public async Task TestFixtureRepository_GetFixtures_UsesStrictLaterThanAndKeepsDeletedRowsVisible()
    {
        var changedAt = DateTime.SpecifyKind(new DateTime(2026, 4, 1), DateTimeKind.Utc);
        var deleted = new TestFixture { ProjectId = "project-a", ProjectVersion = "2.4", IsDeleted = true, LastUpdated = changedAt.AddTicks(1) };
        var fixtures = new MongoCollectionHarness<TestFixture>();
        fixtures.ReturnFind(deleted);
        var database = new MongoDatabaseHarness().AddCollection(fixtures.Collection).AddCollection(Substitute.For<IMongoCollection<TestCase>>()).Database;
        var repository = new TestFixtureRepository(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), database,
            Substitute.For<IReferencesRepository>());

        var result = await repository.GetFixturesAsync("project-a", "2.4", changedAt, CancellationToken.None);

        Assert.That(result.Single().IsDeleted, Is.True);
        var filter = fixtures.RenderCapturedFilter();
        Assert.That(filter["ProjectId"].AsString, Is.EqualTo("project-a"));
        Assert.That(filter["ProjectVersion"].AsString, Is.EqualTo("2.4"));
        Assert.That(filter["LastUpdated"]["$gt"].ToUniversalTime(), Is.EqualTo(changedAt));
        Assert.That(filter.Contains("IsDeleted"), Is.False);
    }

    [Test(Description = "Removes fixture membership and cascades soft deletion to the fixture and its tests.")]
    public async Task TestFixtureRepository_DeleteFixture_CascadesMembershipAndSoftDeleteToTests()
    {
        var fixtures = Substitute.For<IMongoCollection<TestFixture>>();
        fixtures.FindOneAndUpdateAsync(
                Arg.Any<FilterDefinition<TestFixture>>(), Arg.Any<UpdateDefinition<TestFixture>>(),
                Arg.Any<FindOneAndUpdateOptions<TestFixture>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<TestFixture>(null));
        var tests = Substitute.For<IMongoCollection<TestCase>>();
        FilterDefinition<TestCase> testFilter = null;
        UpdateDefinition<TestCase> testUpdate = null;
        tests.UpdateManyAsync(
                Arg.Do<FilterDefinition<TestCase>>(filter => testFilter = filter),
                Arg.Do<UpdateDefinition<TestCase>>(update => testUpdate = update), Arg.Any<UpdateOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null)));
        var references = Substitute.For<IReferencesRepository>();
        references.DeleteFixtureAsync("project-a", "2.4", "fixture-9").Returns(Task.CompletedTask);
        var database = new MongoDatabaseHarness().AddCollection(fixtures).AddCollection(tests).Database;
        var repository = new TestFixtureRepository(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), database, references);

        await repository.DeleteFixtureAsync("project-a", "2.4", "fixture-9", CancellationToken.None);

        var renderArgs = new RenderArgs<TestCase>(BsonSerializer.SerializerRegistry.GetSerializer<TestCase>(), BsonSerializer.SerializerRegistry);
        var renderedFilter = testFilter.Render(renderArgs);
        var renderedUpdate = testUpdate.Render(renderArgs).AsBsonDocument;
        Assert.That(renderedFilter["ProjectId"].AsString, Is.EqualTo("project-a"));
        Assert.That(renderedFilter["ProjectVersion"].AsString, Is.EqualTo("2.4"));
        Assert.That(renderedFilter["FixtureId"].AsString, Is.EqualTo("fixture-9"));
        Assert.That(renderedUpdate["$set"]["IsDeleted"].AsBoolean, Is.True);
        Assert.That(renderedUpdate.Contains("$inc"), Is.True);
        await references.Received(1).DeleteFixtureAsync("project-a", "2.4", "fixture-9");
    }

    [Test(Description = "Excludes soft-deleted tests and uses an exclusive timestamp cutoff in the change feed.")]
    public async Task TestCaseRepository_GetTestCases_ExcludesDeletedRowsAndUsesStrictTimestamp()
    {
        var laterThan = DateTime.SpecifyKind(new DateTime(2026, 3, 10), DateTimeKind.Utc);
        var expected = new TestCase { ProjectId = "project-a", ProjectVersion = "2.4", IsDeleted = false };
        var tests = new MongoCollectionHarness<TestCase>();
        tests.ReturnFind(expected);
        var database = new MongoDatabaseHarness().AddCollection(tests.Collection).AddCollection(Substitute.For<IMongoCollection<TestFixture>>()).Database;
        var repository = new TestCaseRepository(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), database);

        Assert.That((await repository.GetTestCasesAsync("project-a", "2.4", laterThan, CancellationToken.None)).Single(), Is.SameAs(expected));
        var filter = tests.RenderCapturedFilter();
        Assert.That(filter["ProjectId"].AsString, Is.EqualTo("project-a"));
        Assert.That(filter["ProjectVersion"].AsString, Is.EqualTo("2.4"));
        Assert.That(filter["IsDeleted"].AsBoolean, Is.False);
        Assert.That(filter["LastUpdated"]["$gt"].ToUniversalTime(), Is.EqualTo(laterThan));
    }

    [Test(Description = "Scopes the data-source change feed by project and version and retains soft-deleted rows.")]
    public async Task TestDataRepository_GetDataSources_PreservesDeletedRowsAndProjectVersionScope()
    {
        var deleted = new TestDataSource { ProjectId = "project-a", ProjectVersion = "2.4", IsDeleted = true };
        var dataSources = new MongoCollectionHarness<TestDataSource>();
        dataSources.ReturnFind(deleted);
        var database = new MongoDatabaseHarness().AddCollection(dataSources.Collection).AddCollection(Substitute.For<IMongoCollection<TestCase>>()).Database;
        var repository = new TestDataRepository(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), database,
            Substitute.For<IReferencesRepository>());

        Assert.That((await repository.GetDataSourcesAsync("project-a", "2.4", DateTime.MinValue, CancellationToken.None)).Single().IsDeleted, Is.True);
        var filter = dataSources.RenderCapturedFilter();
        Assert.That(filter["ProjectId"].AsString, Is.EqualTo("project-a"));
        Assert.That(filter["ProjectVersion"].AsString, Is.EqualTo("2.4"));
        Assert.That(filter.Contains("IsDeleted"), Is.False);
    }

    [Test(Description = "Blocks deletion while a test references the data source.")]
    public async Task TestDataRepository_DeleteDataSource_RejectsRecordsStillUsedByTests()
    {
        var source = new TestDataSource { DataSourceId = "data-4", Name = "lookup" };
        var dataSources = new MongoCollectionHarness<TestDataSource>();
        dataSources.ReturnFind(source);
        var tests = Substitute.For<IMongoCollection<TestCase>>();
        FilterDefinition<TestCase> captured = null;
        tests.CountDocumentsAsync(Arg.Do<FilterDefinition<TestCase>>(filter => captured = filter), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(1L));
        var database = new MongoDatabaseHarness().AddCollection(dataSources.Collection).AddCollection(tests).Database;
        var repository = new TestDataRepository(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), database,
            Substitute.For<IReferencesRepository>());

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeleteDataSourceAsync("project-a", "2.4", "data-4", CancellationToken.None));
        var filter = captured.Render(new RenderArgs<TestCase>(BsonSerializer.SerializerRegistry.GetSerializer<TestCase>(), BsonSerializer.SerializerRegistry));
        Assert.That(filter["ProjectId"].AsString, Is.EqualTo("project-a"));
        Assert.That(filter["ProjectVersion"].AsString, Is.EqualTo("2.4"));
        Assert.That(filter["TestDataId"].AsString, Is.EqualTo("data-4"));
    }
}
