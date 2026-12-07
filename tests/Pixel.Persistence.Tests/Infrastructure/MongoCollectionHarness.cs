using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using NSubstitute;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Infrastructure;

internal sealed class MongoCollectionHarness<TDocument>
{
    public IMongoCollection<TDocument> Collection { get; } = Substitute.For<IMongoCollection<TDocument>>();
    public FilterDefinition<TDocument> CapturedFilter { get; private set; }
    public FindOptions<TDocument, TDocument> CapturedFindOptions { get; private set; }
    public UpdateDefinition<TDocument> CapturedUpdate { get; private set; }

    public void ReturnFind(params TDocument[] documents)
    {
        Collection.FindAsync<TDocument>(
                Arg.Do<FilterDefinition<TDocument>>(filter => CapturedFilter = filter),
                Arg.Do<FindOptions<TDocument, TDocument>>(options => CapturedFindOptions = options),
                Arg.Any<CancellationToken>())
            .Returns(_ => MongoCursorHarness.Create(documents));
    }

    public void CaptureUpdate()
    {
        Collection.UpdateOneAsync(
                Arg.Do<FilterDefinition<TDocument>>(filter => CapturedFilter = filter),
                Arg.Do<UpdateDefinition<TDocument>>(update => CapturedUpdate = update),
                Arg.Any<UpdateOptions>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<UpdateResult>(new UpdateResult.Acknowledged(1, 1, null)));
    }

    public BsonDocument RenderCapturedFilter()
    {
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<TDocument>();
        return CapturedFilter.Render(new RenderArgs<TDocument>(serializer, BsonSerializer.SerializerRegistry));
    }

    public BsonDocument RenderCapturedUpdate()
    {
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<TDocument>();
        return CapturedUpdate.Render(new RenderArgs<TDocument>(serializer, BsonSerializer.SerializerRegistry)).AsBsonDocument;
    }
}

internal static class MongoCursorHarness
{
    public static IAsyncCursor<TDocument> Create<TDocument>(IEnumerable<TDocument> documents)
    {
        var items = documents is TDocument[] array ? array : new List<TDocument>(documents).ToArray();
        var cursor = Substitute.For<IAsyncCursor<TDocument>>();
        cursor.Current.Returns(items);
        cursor.MoveNext(Arg.Any<CancellationToken>()).Returns(true, false);
        cursor.MoveNextAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true), Task.FromResult(false));
        return cursor;
    }
}

internal sealed class PagedQueryHarness<TDocument>
{
    public FilterDefinition<TDocument> CountFilter { get; private set; }
    public FilterDefinition<TDocument> QueryFilter { get; private set; }
    public SortDefinition<TDocument> Sort { get; private set; }
    public int? Skip { get; private set; }
    public int? Limit { get; private set; }

    public void ReturnPage(IMongoCollection<TDocument> collection, long totalCount, params TDocument[] pageItems)
    {
        collection.CountDocumentsAsync(
                Arg.Do<FilterDefinition<TDocument>>(filter => CountFilter = filter),
                Arg.Any<CountOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(totalCount));
        collection.FindAsync<TDocument>(
                Arg.Do<FilterDefinition<TDocument>>(filter => QueryFilter = filter),
                Arg.Do<FindOptions<TDocument, TDocument>>(options =>
                {
                    Sort = options.Sort;
                    Skip = options.Skip;
                    Limit = options.Limit;
                }),
                Arg.Any<CancellationToken>())
            .Returns(_ => MongoCursorHarness.Create(pageItems));
    }

    public BsonDocument RenderFilter(FilterDefinition<TDocument> filter)
    {
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<TDocument>();
        return filter.Render(new RenderArgs<TDocument>(serializer, BsonSerializer.SerializerRegistry));
    }

    public BsonDocument RenderSort()
    {
        var serializer = BsonSerializer.SerializerRegistry.GetSerializer<TDocument>();
        return Sort.Render(new RenderArgs<TDocument>(serializer, BsonSerializer.SerializerRegistry));
    }
}

internal sealed class MongoDatabaseHarness
{
    public IMongoDatabase Database { get; } = Substitute.For<IMongoDatabase>();

    public MongoDatabaseHarness UseDriverMetadata(IMongoDatabase driverDatabase)
    {
        Database.Client.Returns(driverDatabase.Client);
        Database.DatabaseNamespace.Returns(driverDatabase.DatabaseNamespace);
        Database.Settings.Returns(driverDatabase.Settings);
        return this;
    }

    public MongoDatabaseHarness AddCollection<TDocument>(IMongoCollection<TDocument> collection)
    {
        Database.GetCollection<TDocument>(Arg.Any<string>(), Arg.Any<MongoCollectionSettings>()).Returns(collection);
        return this;
    }
}

internal static class TestMongoSettings
{
    public static Pixel.Persistence.Respository.MongoDbSettings Create() => new()
    {
        DatabaseName = "unit-tests",
        ApplicationsCollectionName = "applications",
        ControlsCollectionName = "controls",
        AutomationProjectCollectionName = "projects",
        ProjectReferencesCollectionName = "references",
        FixturesCollectionName = "fixtures",
        TestsCollectionName = "tests",
        TestDataCollectionName = "testData",
        ProjectFilesBucketName = "projectFiles",
        PrefabFilesBucketName = "prefabFiles",
        ImagesBucketName = "images",
        ProjectsBucketName = "projectsBucket",
        PrefabProjectsCollectionName = "prefabs",
        TemplatesCollectionName = "templates",
        TemplateHandlersName = "handlers",
        SessionsCollectionName = "sessions",
        TestResultsCollectionName = "results",
        TraceImagesBucketName = "traceImages",
        TestStatisticsCollectionName = "testStatistics",
        ProjectStatisticsCollectionName = "projectStatistics",
        ComposeFilesBucketName = "composeFiles"
    };
}
