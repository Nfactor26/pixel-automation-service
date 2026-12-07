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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public sealed class ProjectScopedRepositoryCoverageTests
{
    private static RenderArgs<T> Args<T>() => new(BsonSerializer.SerializerRegistry.GetSerializer<T>(), BsonSerializer.SerializerRegistry);

    [Test(Description = "Renders the project and version filters and the embedded group selectors for group updates.")]
    public async Task ReferenceGroupUpdatesKeepProjectVersionAndElementSelectors()
    {
        var collection = Substitute.For<IMongoCollection<ProjectReferences>>();
        FilterDefinition<ProjectReferences> filter = null;
        UpdateDefinition<ProjectReferences> update = null;
        collection.UpdateOneAsync(Arg.Do<FilterDefinition<ProjectReferences>>(x => filter = x), Arg.Do<UpdateDefinition<ProjectReferences>>(x => update = x), Arg.Any<UpdateOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null)));
        var repository = CreateReferences(collection);

        await repository.RenameDataSourceGroupAsync("p", "3.0", "old", "new");

        var renderedFilter = filter.Render(Args<ProjectReferences>());
        var renderedUpdate = update.Render(Args<ProjectReferences>()).AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(renderedFilter["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(renderedFilter["ProjectVersion"].AsString, Is.EqualTo("3.0"));
            Assert.That(renderedFilter.ToJson(), Does.Contain("old"));
            Assert.That(renderedUpdate["$set"]["TestDataSources.$.GroupName"].AsString, Is.EqualTo("new"));
        });
    }

    [Test(Description = "Uses project and version filters when writing control, prefab, fixture, and data-source references.")]
    public async Task ReferenceMembershipOperationsSendScopedArrayUpdates()
    {
        var collection = Substitute.For<IMongoCollection<ProjectReferences>>();
        var updates = new System.Collections.Generic.List<(FilterDefinition<ProjectReferences> Filter, UpdateDefinition<ProjectReferences> Update)>();
        collection.UpdateOneAsync(Arg.Do<FilterDefinition<ProjectReferences>>(filter => { }), Arg.Do<UpdateDefinition<ProjectReferences>>(update => { }), Arg.Any<UpdateOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                updates.Add((call.Arg<FilterDefinition<ProjectReferences>>(), call.Arg<UpdateDefinition<ProjectReferences>>()));
                return Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null));
            });
        var repository = CreateReferences(collection);

        await repository.AddControlReference("p", "1.0", new ControlReference { ApplicationId = "app", ControlId = "c", Version = new Version(1, 0) });
        await repository.UpdateControlReference("p", "1.0", new ControlReference { ApplicationId = "app", ControlId = "c", Version = new Version(2, 0) });
        await repository.AddPrefabReference("p", "1.0", new PrefabReference { ApplicationId = "app", PrefabId = "f", Version = new VersionInfo { Version = new Version(1, 0) } });
        await repository.UpdatePrefabReference("p", "1.0", new PrefabReference { ApplicationId = "app", PrefabId = "f", Version = new VersionInfo { Version = new Version(2, 0) } });
        await repository.AddFixtureAsync("p", "1.0", "fixture");
        await repository.DeleteFixtureAsync("p", "1.0", "fixture");
        await repository.AddDataSourceGroupAsync("p", "1.0", "group");
        await repository.RenameDataSourceGroupAsync("p", "1.0", "group", "renamed");
        await repository.AddDataSourceToGroupAsync("p", "1.0", "renamed", "data");
        await repository.DeleteDataSourceAsync("p", "1.0", "data");
        await repository.MoveDataSourceToGroupAsync("p", "1.0", "other", "old", "new");

        Assert.That(updates, Has.Count.EqualTo(11));
        foreach (var (filter, _) in updates)
        {
            var rendered = filter.Render(Args<ProjectReferences>());
            var clauses = rendered.GetValue("$and", new BsonArray { rendered }).AsBsonArray;
            Assert.That(clauses.Any(clause => clause.AsBsonDocument.GetValue("ProjectId", BsonNull.Value) == "p"), Is.True);
            Assert.That(clauses.Any(clause => clause.AsBsonDocument.GetValue("ProjectVersion", BsonNull.Value) == "1.0"), Is.True);
        }
        Assert.That(updates.Select(pair => pair.Update.Render(Args<ProjectReferences>()).AsBsonDocument.ToJson()).Any(json => json.Contains("$push")), Is.True);
        Assert.That(updates.Select(pair => pair.Update.Render(Args<ProjectReferences>()).AsBsonDocument.ToJson()).Any(json => json.Contains("$pull")), Is.True);
        var move = updates.Last().Update.Render(Args<ProjectReferences>()).AsBsonDocument;
        Assert.That(move["$pull"]["TestDataSources.$[source].Collection"].AsString, Is.EqualTo("other"));
        Assert.That(move["$addToSet"]["TestDataSources.$[destination].Collection"].AsString, Is.EqualTo("other"));
    }

    [TestCase(0, false, Description = "Reports that no control or prefab references are in use when the count is zero.")]
    [TestCase(1, true, Description = "Reports that control and prefab references are in use when the count is positive.")]
    public async Task GlobalReferenceChecksMapCountToInUse(long count, bool expected)
    {
        var collection = Substitute.For<IMongoCollection<ProjectReferences>>();
        collection.CountDocumentsAsync(Arg.Any<FilterDefinition<ProjectReferences>>(), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(count));
        var repository = CreateReferences(collection);

        Assert.That(await repository.IsControlInUse("c"), Is.EqualTo(expected));
        Assert.That(await repository.IsPrefabInUse("f"), Is.EqualTo(expected));
    }

    [Test(Description = "Sets the fixture's project and version and adds its reference after inserting the document.")]
    public async Task FixtureAddSetsScopeAndAddsReferenceAfterInsert()
    {
        var fixtures = new MongoCollectionHarness<TestFixture>();
        fixtures.ReturnFind();
        var references = Substitute.For<IReferencesRepository>();
        var repository = CreateFixtures(fixtures.Collection, Substitute.For<IMongoCollection<TestCase>>(), references);
        var fixture = new TestFixture { FixtureId = "f" };

        await repository.AddFixtureAsync("p", "1.0", fixture, CancellationToken.None);

        Assert.That(fixture.ProjectId, Is.EqualTo("p"));
        Assert.That(fixture.ProjectVersion, Is.EqualTo("1.0"));
        await fixtures.Collection.Received(1).InsertOneAsync(fixture, Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        await references.Received(1).AddFixtureAsync("p", "1.0", "f");
    }

    [Test(Description = "Rejects an existing fixture ID without inserting a fixture or adding its reference again.")]
    public async Task FixtureAddRejectsDuplicateWithoutChangingReferences()
    {
        var fixtures = new MongoCollectionHarness<TestFixture>();
        fixtures.ReturnFind(new TestFixture { FixtureId = "f" });
        var references = Substitute.For<IReferencesRepository>();
        var repository = CreateFixtures(fixtures.Collection, Substitute.For<IMongoCollection<TestCase>>(), references);

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddFixtureAsync("p", "1.0", new TestFixture { FixtureId = "f" }, CancellationToken.None));
        await fixtures.Collection.DidNotReceive().InsertOneAsync(Arg.Any<TestFixture>(), Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        await references.DidNotReceive().AddFixtureAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Test(Description = "Skips the write for an empty batch and sets the project and version on every inserted fixture.")]
    public async Task FixtureBulkAddSkipsEmptyInputAndScopesEveryInsertedFixture()
    {
        var collection = CreateEmptyCloneDestination<TestFixture>();
        var repository = CreateFixtures(collection, Substitute.For<IMongoCollection<TestCase>>(), Substitute.For<IReferencesRepository>());
        await repository.AddFixturesAsync("p", "2.0", Array.Empty<TestFixture>(), CancellationToken.None);
        await collection.DidNotReceiveWithAnyArgs().InsertManyAsync(null, null, default);

        var items = new[]
        {
            new TestFixture { Id = ObjectId.GenerateNewId().ToString(), FixtureId = "a" },
            new TestFixture { Id = ObjectId.GenerateNewId().ToString(), FixtureId = "b" }
        };
        await repository.AddFixturesAsync("p", "2.0", items, CancellationToken.None);
        Assert.That(items, Has.All.Matches<TestFixture>(x => x.ProjectId == "p" && x.ProjectVersion == "2.0"));
        await collection.Received(1).InsertManyAsync(
            Arg.Is<IEnumerable<TestFixture>>(batch => batch.SequenceEqual(items)), Arg.Any<InsertManyOptions>(), Arg.Any<CancellationToken>());
    }

    [Test(Description = "Updates editable fixture fields and increments the revision within the requested project and version.")]
    public async Task FixtureUpdateWritesFieldsAndRevisionToScopedRecord()
    {
        var collection = Substitute.For<IMongoCollection<TestFixture>>();
        FilterDefinition<TestFixture> filter = null;
        UpdateDefinition<TestFixture> update = null;
        collection.FindOneAndUpdateAsync(Arg.Do<FilterDefinition<TestFixture>>(x => filter = x), Arg.Do<UpdateDefinition<TestFixture>>(x => update = x), Arg.Any<FindOneAndUpdateOptions<TestFixture>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<TestFixture>(null));
        var repository = CreateFixtures(collection, Substitute.For<IMongoCollection<TestCase>>(), Substitute.For<IReferencesRepository>());

        await repository.UpdateFixtureAsync("p", "1.0", new TestFixture { FixtureId = "f", DisplayName = "renamed", Order = 4 }, CancellationToken.None);

        var rendered = filter.Render(Args<TestFixture>());
        var changes = update.Render(Args<TestFixture>()).AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(rendered["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(rendered["ProjectVersion"].AsString, Is.EqualTo("1.0"));
            Assert.That(rendered["FixtureId"].AsString, Is.EqualTo("f"));
            Assert.That(changes["$set"]["DisplayName"].AsString, Is.EqualTo("renamed"));
            Assert.That(changes["$set"]["Order"].AsInt32, Is.EqualTo(4));
            Assert.That(changes.Contains("$inc"), Is.True);
        });
    }

    [Test(Description = "Includes the project version and display name when looking up fixtures and tests by name.")]
    public async Task FixtureAndCaseNameLookupsIncludeProjectVersion()
    {
        var fixture = new TestFixture { FixtureId = "f", DisplayName = "setup" };
        var fixtures = new MongoCollectionHarness<TestFixture>();
        fixtures.ReturnFind(fixture);
        var cases = new MongoCollectionHarness<TestCase>();
        cases.ReturnFind(new TestCase { TestCaseId = "t", DisplayName = "login", FixtureId = "f" });
        var fixtureRepository = CreateFixtures(fixtures.Collection, Substitute.For<IMongoCollection<TestCase>>(), Substitute.For<IReferencesRepository>());
        var caseRepository = CreateCases(cases.Collection, Substitute.For<IMongoCollection<TestFixture>>());

        Assert.That(await fixtureRepository.FindByNameAsync("p", "2.0", "setup", CancellationToken.None), Is.SameAs(fixture));
        Assert.That(await caseRepository.FindByNameAsync("p", "2.0", "login", CancellationToken.None), Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(fixtures.RenderCapturedFilter()["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(fixtures.RenderCapturedFilter()["ProjectVersion"].AsString, Is.EqualTo("2.0"));
            Assert.That(fixtures.RenderCapturedFilter()["DisplayName"].AsString, Is.EqualTo("setup"));
            Assert.That(cases.RenderCapturedFilter()["ProjectVersion"].AsString, Is.EqualTo("2.0"));
            Assert.That(cases.RenderCapturedFilter()["DisplayName"].AsString, Is.EqualTo("login"));
        });
    }

    [Test(Description = "Updates editable test fields and increments the revision for the requested project, version, and test ID.")]
    public async Task TestCaseUpdateTargetsVersionAndCarriesRevisionAndEditableFields()
    {
        var collection = Substitute.For<IMongoCollection<TestCase>>();
        FilterDefinition<TestCase> filter = null;
        UpdateDefinition<TestCase> update = null;
        collection.FindOneAndUpdateAsync(Arg.Do<FilterDefinition<TestCase>>(x => filter = x), Arg.Do<UpdateDefinition<TestCase>>(x => update = x), Arg.Any<FindOneAndUpdateOptions<TestCase>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<TestCase>(null));
        var repository = CreateCases(collection, Substitute.For<IMongoCollection<TestFixture>>());

        var priority = Pixel.Peristence.Core.Enums.Priority.High;
        await repository.UpdateTestCaseAsync("p", "2.0", new TestCase { TestCaseId = "t", DisplayName = "renamed", Priority = priority }, CancellationToken.None);

        var renderedFilter = filter.Render(Args<TestCase>());
        var renderedUpdate = update.Render(Args<TestCase>()).AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(renderedFilter["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(renderedFilter["ProjectVersion"].AsString, Is.EqualTo("2.0"));
            Assert.That(renderedFilter["TestCaseId"].AsString, Is.EqualTo("t"));
            Assert.That(renderedUpdate["$set"]["DisplayName"].AsString, Is.EqualTo("renamed"));
            Assert.That(renderedUpdate["$set"]["Priority"].AsInt32, Is.EqualTo((int)priority));
            Assert.That(renderedUpdate.Contains("$inc"), Is.True);
        });
    }

    [Test(Description = "Checks for an existing test ID, inserts the scoped test, and records it in the parent fixture.")]
    public async Task TestCaseAddChecksDuplicateThenUpdatesFixtureMembership()
    {
        var tests = new MongoCollectionHarness<TestCase>();
        tests.ReturnFind();
        var fixtures = Substitute.For<IMongoCollection<TestFixture>>();
        FilterDefinition<TestFixture> fixtureFilter = null;
        UpdateDefinition<TestFixture> fixtureUpdate = null;
        fixtures.FindOneAndUpdateAsync(Arg.Do<FilterDefinition<TestFixture>>(x => fixtureFilter = x), Arg.Do<UpdateDefinition<TestFixture>>(x => fixtureUpdate = x), Arg.Any<FindOneAndUpdateOptions<TestFixture>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<TestFixture>(null));
        var repository = CreateCases(tests.Collection, fixtures);
        var test = new TestCase { TestCaseId = "t", FixtureId = "f" };

        await repository.AddTestCaseAsync("p", "1.0", test, CancellationToken.None);

        Assert.That(test.ProjectId, Is.EqualTo("p"));
        await tests.Collection.Received(1).InsertOneAsync(test, Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        var rendered = fixtureFilter.Render(Args<TestFixture>());
        var update = fixtureUpdate.Render(Args<TestFixture>()).AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(rendered["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(rendered["ProjectVersion"].AsString, Is.EqualTo("1.0"));
            Assert.That(rendered["FixtureId"].AsString, Is.EqualTo("f"));
            Assert.That(update["$push"]["TestCases"].AsString, Is.EqualTo("t"));
            Assert.That(update.Contains("$inc"), Is.True);
        });
    }

    [Test(Description = "Rejects an existing test ID without inserting another test or modifying fixture membership.")]
    public async Task TestCaseAddRejectsDuplicateWithoutWritingOrChangingFixture()
    {
        var tests = new MongoCollectionHarness<TestCase>();
        tests.ReturnFind(new TestCase { TestCaseId = "t" });
        var fixtures = Substitute.For<IMongoCollection<TestFixture>>();
        var repository = CreateCases(tests.Collection, fixtures);

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddTestCaseAsync("p", "1.0", new TestCase { TestCaseId = "t" }, CancellationToken.None));
        await tests.Collection.DidNotReceive().InsertOneAsync(Arg.Any<TestCase>(), Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        await fixtures.DidNotReceiveWithAnyArgs().FindOneAndUpdateAsync<TestFixture>(null, null, null, default);
    }

    [Test(Description = "Skips empty batches and assigns the requested project and version to each inserted test.")]
    public async Task TestCaseBulkAddEmptyInputDoesNotWriteAndNonemptyInputGetsScope()
    {
        var collection = CreateEmptyCloneDestination<TestCase>();
        var repository = CreateCases(collection, Substitute.For<IMongoCollection<TestFixture>>());
        await repository.AddTestCasesAsync("p", "1.0", Array.Empty<TestCase>(), CancellationToken.None);
        await collection.DidNotReceiveWithAnyArgs().InsertManyAsync(null, null, default);

        var tests = new[]
        {
            new TestCase { Id = ObjectId.GenerateNewId().ToString(), TestCaseId = "a" },
            new TestCase { Id = ObjectId.GenerateNewId().ToString(), TestCaseId = "b" }
        };
        await repository.AddTestCasesAsync("p", "1.0", tests, CancellationToken.None);
        Assert.That(tests, Has.All.Matches<TestCase>(x => x.ProjectId == "p" && x.ProjectVersion == "1.0"));
        await collection.Received(1).InsertManyAsync(
            Arg.Is<IEnumerable<TestCase>>(batch => batch.SequenceEqual(tests)), Arg.Any<InsertManyOptions>(), Arg.Any<CancellationToken>());
    }

    [Test(Description = "Soft-deletes the scoped test and removes its ID from the parent fixture.")]
    public async Task TestCaseDeleteSoftDeletesAndRemovesFixtureMembership()
    {
        var returned = new TestCase { TestCaseId = "t", ProjectId = "p", ProjectVersion = "1.0", FixtureId = "f" };
        var findHarness = new MongoCollectionHarness<TestCase>();
        FilterDefinition<TestCase> deleteFilter = null;
        UpdateDefinition<TestCase> deleteUpdate = null;
        findHarness.ReturnFind(returned);
        // FindAsync is also used after the soft-delete update to load the test for its fixture cascade.
        findHarness.Collection.FindOneAndUpdateAsync(Arg.Do<FilterDefinition<TestCase>>(x => deleteFilter = x), Arg.Do<UpdateDefinition<TestCase>>(x => deleteUpdate = x), Arg.Any<FindOneAndUpdateOptions<TestCase>>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<TestCase>(null));
        var fixtures = Substitute.For<IMongoCollection<TestFixture>>();
        UpdateDefinition<TestFixture> fixtureUpdate = null;
        fixtures.FindOneAndUpdateAsync(Arg.Any<FilterDefinition<TestFixture>>(), Arg.Do<UpdateDefinition<TestFixture>>(x => fixtureUpdate = x), Arg.Any<FindOneAndUpdateOptions<TestFixture>>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<TestFixture>(null));
        var repository = CreateCases(findHarness.Collection, fixtures);

        await repository.DeleteTestCaseAsync("p", "1.0", "t", CancellationToken.None);

        var update = deleteUpdate.Render(Args<TestCase>()).AsBsonDocument;
        var fixtureChanges = fixtureUpdate.Render(Args<TestFixture>()).AsBsonDocument;
        Assert.That(update["$set"]["IsDeleted"].AsBoolean, Is.True);
        Assert.That(update.Contains("$inc"), Is.True);
        Assert.That(fixtureChanges["$pull"]["TestCases"].AsString, Is.EqualTo("t"));
    }

    [Test(Description = "Inserts a new scoped data source and adds its ID to the requested reference group.")]
    public async Task DataSourceAddRejectsExistingIdAndAddsNewIdToGroup()
    {
        var sources = new MongoCollectionHarness<TestDataSource>();
        sources.ReturnFind();
        var references = Substitute.For<IReferencesRepository>();
        var repository = CreateData(sources.Collection, Substitute.For<IMongoCollection<TestCase>>(), references);
        var source = new TestDataSource { DataSourceId = "d" };

        await repository.AddDataSourceAsync("p", "1.0", "default", source, CancellationToken.None);

        Assert.That(source.ProjectId, Is.EqualTo("p"));
        await references.Received(1).AddDataSourceToGroupAsync("p", "1.0", "default", "d");
    }

    [Test(Description = "Rejects an existing data-source ID without inserting it or changing group membership.")]
    public async Task DataSourceAddRejectsDuplicateWithoutInsertingOrChangingGroup()
    {
        var sources = new MongoCollectionHarness<TestDataSource>();
        sources.ReturnFind(new TestDataSource { DataSourceId = "d" });
        var references = Substitute.For<IReferencesRepository>();
        var repository = CreateData(sources.Collection, Substitute.For<IMongoCollection<TestCase>>(), references);

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddDataSourceAsync("p", "1.0", "g", new TestDataSource { DataSourceId = "d" }, CancellationToken.None));
        await sources.Collection.DidNotReceive().InsertOneAsync(Arg.Any<TestDataSource>(), Arg.Any<InsertOneOptions>(), Arg.Any<CancellationToken>());
        await references.DidNotReceive().AddDataSourceToGroupAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
    }

    [Test(Description = "Rejects an empty data-source batch and assigns the project and version to every record in a populated batch.")]
    public async Task DataSourceBulkAddRejectsEmptyInputAndScopesMultipleRecords()
    {
        var collection = CreateEmptyCloneDestination<TestDataSource>();
        var repository = CreateData(collection, Substitute.For<IMongoCollection<TestCase>>(), Substitute.For<IReferencesRepository>());
        Assert.ThrowsAsync<ArgumentException>(() => repository.AddDataSourcesAsync("p", "1.0", Array.Empty<TestDataSource>(), CancellationToken.None));

        var items = new[]
        {
            new TestDataSource { Id = ObjectId.GenerateNewId().ToString(), DataSourceId = "a" },
            new TestDataSource { Id = ObjectId.GenerateNewId().ToString(), DataSourceId = "b" }
        };
        await repository.AddDataSourcesAsync("p", "1.0", items, CancellationToken.None);
        Assert.That(items, Has.All.Matches<TestDataSource>(x => x.ProjectId == "p" && x.ProjectVersion == "1.0"));
        await collection.Received(1).InsertManyAsync(
            Arg.Is<IEnumerable<TestDataSource>>(batch => batch.SequenceEqual(items)), Arg.Any<InsertManyOptions>(), Arg.Any<CancellationToken>());
    }

    [Test(Description = "Updates editable data-source fields through the project, version, and data-source ID filter.")]
    public async Task DataSourceUpdateUsesScopedFilterAndUpdatesEditableFields()
    {
        var sources = new MongoCollectionHarness<TestDataSource>();
        sources.ReturnFind(new TestDataSource { DataSourceId = "d", Name = "old" });
        FilterDefinition<TestDataSource> updateFilter = null;
        UpdateDefinition<TestDataSource> update = null;
        sources.Collection.FindOneAndUpdateAsync(Arg.Do<FilterDefinition<TestDataSource>>(x => updateFilter = x), Arg.Do<UpdateDefinition<TestDataSource>>(x => update = x), Arg.Any<FindOneAndUpdateOptions<TestDataSource>>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<TestDataSource>(null));
        var repository = CreateData(sources.Collection, Substitute.For<IMongoCollection<TestCase>>(), Substitute.For<IReferencesRepository>());

        await repository.UpdateDataSourceAsync("p", "1.0", new TestDataSource { DataSourceId = "d", Name = "new" }, CancellationToken.None);

        var renderedFilter = updateFilter.Render(Args<TestDataSource>());
        var renderedUpdate = update.Render(Args<TestDataSource>()).AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(renderedFilter["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(renderedFilter["ProjectVersion"].AsString, Is.EqualTo("1.0"));
            Assert.That(renderedFilter["DataSourceId"].AsString, Is.EqualTo("d"));
            Assert.That(renderedUpdate["$set"]["Name"].AsString, Is.EqualTo("new"));
            Assert.That(renderedUpdate.Contains("$inc"), Is.True);
        });
    }

    [TestCase(0, false, Description = "Soft-deletes the scoped data source when no test uses it.")]
    [TestCase(1, true, Description = "Rejects deletion and leaves the data source intact when a test uses it.")]
    public async Task DataSourceDeleteChecksTestMembershipBeforeSoftDelete(long usedCount, bool throws)
    {
        var sources = new MongoCollectionHarness<TestDataSource>();
        sources.ReturnFind(new TestDataSource { Name = "source", DataSourceId = "d" });
        FilterDefinition<TestCase> captured = null;
        var tests = Substitute.For<IMongoCollection<TestCase>>();
        tests.CountDocumentsAsync(Arg.Do<FilterDefinition<TestCase>>(x => captured = x), Arg.Any<CountOptions>(), Arg.Any<CancellationToken>()).Returns(usedCount);
        var references = Substitute.For<IReferencesRepository>();
        var repository = CreateData(sources.Collection, tests, references);

        if (throws)
        {
            Assert.ThrowsAsync<InvalidOperationException>(() => repository.DeleteDataSourceAsync("p", "1.0", "d", CancellationToken.None));
            await references.DidNotReceive().DeleteDataSourceAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>());
        }
        else
        {
            await repository.DeleteDataSourceAsync("p", "1.0", "d", CancellationToken.None);
            await references.Received(1).DeleteDataSourceAsync("p", "1.0", "d");
        }

        var rendered = captured.Render(Args<TestCase>());
        Assert.Multiple(() =>
        {
            Assert.That(rendered["ProjectId"].AsString, Is.EqualTo("p"));
            Assert.That(rendered["ProjectVersion"].AsString, Is.EqualTo("1.0"));
            Assert.That(rendered["TestDataId"].AsString, Is.EqualTo("d"));
        });
    }

    private static IMongoCollection<T> CreateEmptyCloneDestination<T>()
    {
        var collection = Substitute.For<IMongoCollection<T>>();
        var inserted = Array.Empty<T>();
        collection.FindAsync(Arg.Any<FilterDefinition<T>>(), Arg.Any<FindOptions<T, T>>(), Arg.Any<CancellationToken>())
            .Returns(_ => MongoCursorHarness.Create(inserted));
        collection.InsertManyAsync(Arg.Any<IEnumerable<T>>(), Arg.Any<InsertManyOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                inserted = call.Arg<IEnumerable<T>>().ToArray();
                return Task.CompletedTask;
            });
        return collection;
    }

    private static ReferencesRepository CreateReferences(IMongoCollection<ProjectReferences> collection) =>
        new(Substitute.For<ILogger<ReferencesRepository>>(), TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(collection).Database);

    private static TestFixtureRepository CreateFixtures(IMongoCollection<TestFixture> fixtures, IMongoCollection<TestCase> tests, IReferencesRepository references) =>
        new(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(fixtures).AddCollection(tests).Database, references);

    private static TestCaseRepository CreateCases(IMongoCollection<TestCase> tests, IMongoCollection<TestFixture> fixtures) =>
        new(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(tests).AddCollection(fixtures).Database);

    private static TestDataRepository CreateData(IMongoCollection<TestDataSource> sources, IMongoCollection<TestCase> tests, IReferencesRepository references) =>
        new(Substitute.For<ILogger<TestFixtureRepository>>(), TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(sources).AddCollection(tests).Database, references);
}
