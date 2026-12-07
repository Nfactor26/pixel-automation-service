using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Enums;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Tests.Infrastructure;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Repositories;

[TestFixture]
public class ExecutionRepositoryTests
{
    private static readonly RenderArgs<TestSession> SessionRenderArgs = RenderArgsFor<TestSession>();
    private static readonly RenderArgs<TestResult> ResultRenderArgs = RenderArgsFor<TestResult>();

    [Test(Description = "Uses the same scoped filter for the session count and the sorted page query.")]
    public async Task SessionPageCountsTheSameFilterItUsesForTheSortedQuery()
    {
        var collection = new MongoCollectionHarness<TestSession>();
        var session = new TestSession { ProjectName = "project" };
        collection.ReturnFind(session);
        FilterDefinition<TestSession> countFilter = null;
        collection.Collection.CountDocumentsAsync(Arg.Do<FilterDefinition<TestSession>>(filter => countFilter = filter),
            Arg.Any<CountOptions>(), Arg.Any<CancellationToken>()).Returns(5L);
        var repository = new TestSessionRespository(TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(collection.Collection).Database);
        var since = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var request = new TestSessionRequest
        {
            ProjectName = "project", TemplateName = "nightly", MachineName = "agent",
            ExecutedAfter = since, CurrentPage = 2, PageSize = 3
        };

        var page = await repository.GetTestSessionsAsync(request);

        var filter = collection.RenderCapturedFilter();
        Assert.Multiple(() =>
        {
            Assert.That(countFilter.Render(SessionRenderArgs), Is.EqualTo(filter));
            Assert.That(filter["ProjectName"].AsString, Is.EqualTo("project"));
            Assert.That(filter["TemplateName"].AsString, Is.EqualTo("nightly"));
            Assert.That(filter["MachineName"].AsString, Is.EqualTo("agent"));
            Assert.That(filter["SessionStartTime"]["$gt"], Is.EqualTo(new BsonDateTime(since)));
            Assert.That(collection.CapturedFindOptions.Sort.Render(SessionRenderArgs), Is.EqualTo(new BsonDocument("SessionStartTime", -1)));
            Assert.That(collection.CapturedFindOptions.Skip, Is.EqualTo(3));
            Assert.That(collection.CapturedFindOptions.Limit, Is.EqualTo(3));
            Assert.That(page.Items, Is.EqualTo(new[] { session }));
            Assert.That(page.ItemsCount, Is.EqualTo(5));
        });
    }

    [TestCase(0, Description = "Reports that no session was deleted when MongoDB removed zero documents.")]
    [TestCase(1, Description = "Reports success when MongoDB removed the requested session.")]
    public async Task SessionDeleteReportsWhetherARecordWasRemoved(long deletedCount)
    {
        var collection = Substitute.For<IMongoCollection<TestSession>>();
        var id = ObjectId.GenerateNewId();
        FilterDefinition<TestSession> filter = null;
        collection.DeleteOneAsync(Arg.Do<FilterDefinition<TestSession>>(value => filter = value), Arg.Any<CancellationToken>())
            .Returns(new DeleteResult.Acknowledged(deletedCount));
        var repository = new TestSessionRespository(TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(collection).Database);

        var deleted = await repository.TryDeleteTestSessionAsync(id.ToString());

        Assert.Multiple(() =>
        {
            Assert.That(deleted, Is.EqualTo(deletedCount == 1));
            Assert.That(filter.Render(SessionRenderArgs), Is.EqualTo(new BsonDocument("_id", id)));
        });
    }

    [Test(Description = "Omits traces from paged results and counts only results matching the request.")]
    public async Task ResultPageExcludesTracesAndCountsTheFilteredResultSet()
    {
        var collection = new MongoCollectionHarness<TestResult>();
        collection.ReturnFind();
        FilterDefinition<TestResult> countFilter = null;
        collection.Collection.CountDocumentsAsync(Arg.Do<FilterDefinition<TestResult>>(filter => countFilter = filter),
            Arg.Any<CountOptions>(), Arg.Any<CancellationToken>()).Returns(0L);
        using var client = new MongoClient("mongodb://127.0.0.1:1");
        var repository = CreateResultsRepository(collection.Collection, client);
        var sessionId = ObjectId.GenerateNewId();
        var since = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var request = new TestResultRequest
        {
            SessionId = sessionId.ToString(), Result = TestStatus.Failed, ExecutedAfter = since,
            SortBy = nameof(TestResult.ExecutedOn), SortDirection = Pixel.Persistence.Core.Enums.SortDirection.Descending,
            CurrentPage = 1, PageSize = 5
        };

        var page = await repository.GetTestResultsAsync(request);

        var filter = collection.RenderCapturedFilter();
        Assert.Multiple(() =>
        {
            Assert.That(countFilter.Render(ResultRenderArgs), Is.EqualTo(filter));
            Assert.That(filter["SessionId"].AsObjectId, Is.EqualTo(sessionId));
            Assert.That(filter.Contains("Result"), Is.True);
            Assert.That(filter["ExecutedOn"]["$gte"], Is.EqualTo(new BsonDateTime(since)));
            Assert.That(collection.CapturedFindOptions.Projection.Render(ResultRenderArgs).Document, Is.EqualTo(new BsonDocument("Traces", 0)));
            Assert.That(collection.CapturedFindOptions.Sort.Render(ResultRenderArgs), Is.EqualTo(new BsonDocument("ExecutedOn", -1)));
            Assert.That(page.Items, Is.Empty);
            Assert.That(page.ItemsCount, Is.Zero);
        });
    }

    [Test(Description = "Scopes the failure-reason update to the failed result for the requested session and test.")]
    public async Task FailureReasonUpdateTargetsOnlyFailedResultInTheSpecifiedSession()
    {
        var collection = Substitute.For<IMongoCollection<TestResult>>();
        FilterDefinition<TestResult> capturedFilter = null;
        UpdateDefinition<TestResult> capturedUpdate = null;
        collection.FindOneAndUpdateAsync<TestResult>(
            Arg.Do<FilterDefinition<TestResult>>(value => capturedFilter = value),
            Arg.Do<UpdateDefinition<TestResult>>(value => capturedUpdate = value),
            Arg.Any<FindOneAndUpdateOptions<TestResult, TestResult>>(), Arg.Any<CancellationToken>())
            .Returns(new TestResult());
        using var client = new MongoClient("mongodb://127.0.0.1:1");
        var repository = CreateResultsRepository(collection, client);
        var sessionId = ObjectId.GenerateNewId();

        await repository.UpdateFailureReasonAsync(new UpdateFailureReasonRequest(sessionId.ToString(), "test", "Timeout"));

        var filter = capturedFilter.Render(ResultRenderArgs);
        Assert.Multiple(() =>
        {
            Assert.That(filter["SessionId"].AsObjectId, Is.EqualTo(sessionId));
            Assert.That(filter["TestId"].AsString, Is.EqualTo("test"));
            Assert.That(filter["Result"], Is.EqualTo(Builders<TestResult>.Filter.Eq(result => result.Result, TestStatus.Failed).Render(ResultRenderArgs)["Result"]));
            Assert.That(capturedUpdate.Render(ResultRenderArgs)["$set"]["FailureDetails.FailureReason"].AsString, Is.EqualTo("Timeout"));
        });
    }

    [Test(Description = "Updates totals and successful-test timing for the matching project version and month.")]
    public async Task ProjectStatisticsUpdatesTheMatchingMonthAndVersion()
    {
        var collection = new MongoCollectionHarness<ProjectStatistics>();
        var existing = new ProjectStatistics { ProjectId = "project" };
        collection.ReturnFind(existing);
        ProjectStatistics saved = null;
        collection.Collection.ReplaceOneAsync(Arg.Any<FilterDefinition<ProjectStatistics>>(),
                Arg.Do<ProjectStatistics>(value => saved = value), Arg.Any<ReplaceOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ReplaceOneResult.Acknowledged(1, 1, null));
        var sessions = Substitute.For<ITestSessionRepository>();
        var results = Substitute.For<ITestResultsRepository>();
        var started = new DateTime(2024, 2, 18, 0, 0, 0, DateTimeKind.Utc);
        sessions.GetTestSessionAsync("session").Returns(new TestSession
        {
            ProjectId = "project", ProjectVersion = "1.0", SessionStartTime = started
        });
        results.GetTestResultsForSessionAsync("session").Returns(new[]
        {
            new TestResult { Result = TestStatus.Success, ExecutionTime = 3 },
            new TestResult { Result = TestStatus.Failed, ExecutionTime = 5 }
        });
        var repository = new ProjectStatisticsRepository(TestMongoSettings.Create(),
            new MongoDatabaseHarness().AddCollection(collection.Collection).Database, sessions, results);

        await repository.AddOrUpdateStatisticsAsync("session");

        var month = saved.MonthlyStatistics.Single();
        Assert.Multiple(() =>
        {
            Assert.That(month.ProjectVersion, Is.EqualTo("1.0"));
            Assert.That(month.FromTime, Is.EqualTo(new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc)));
            Assert.That(month.ToTime, Is.EqualTo(new DateTime(2024, 2, 29, 23, 59, 59, DateTimeKind.Utc)));
            Assert.That(month.NumberOfTestsExecuted, Is.EqualTo(2));
            Assert.That(month.NumberOfTestsPassed, Is.EqualTo(1));
            Assert.That(month.NumberOfTestsFailed, Is.EqualTo(1));
            Assert.That(month.TotalExecutionTime, Is.EqualTo(3));
        });
    }

    [Test(Description = "Rejects results for multiple test IDs before accessing the statistics collection.")]
    public void PerTestStatisticsRejectAMixedTestBatchBeforeAccessingTheCollection()
    {
        var collection = Substitute.For<IMongoCollection<TestStatistics>>();
        var repository = new TestStatisticsRepository(TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(collection).Database,
            Substitute.For<ITestSessionRepository>(), Substitute.For<ITestResultsRepository>());
        var now = DateTime.UnixEpoch;
        var results = new[] { new TestResult { TestId = "first" }, new TestResult { TestId = "second" } };

        Assert.ThrowsAsync<ArgumentException>(() => repository.AddOrUpdateStatisticsAsync(results, "1.0", now, now.AddDays(1)));
        Assert.That(collection.ReceivedCalls(), Is.Empty);
    }

    [Test(Description = "Looks up statistics by test ID and returns the matching document.")]
    public async Task PerTestStatisticsLookupFiltersByTestIdentity()
    {
        var collection = new MongoCollectionHarness<TestStatistics>();
        var statistics = new TestStatistics { TestId = "test" };
        collection.ReturnFind(statistics);
        var repository = new TestStatisticsRepository(TestMongoSettings.Create(), new MongoDatabaseHarness().AddCollection(collection.Collection).Database,
            Substitute.For<ITestSessionRepository>(), Substitute.For<ITestResultsRepository>());

        var result = await repository.GetTestStatisticsByIdAsync("test");

        Assert.That(result, Is.SameAs(statistics));
        Assert.That(collection.RenderCapturedFilter(), Is.EqualTo(new BsonDocument("TestId", "test")));
    }

    private static RenderArgs<TDocument> RenderArgsFor<TDocument>()
    {
        var registry = BsonSerializer.SerializerRegistry;
        return new RenderArgs<TDocument>(registry.GetSerializer<TDocument>(), registry);
    }

    private static TestResultsRepository CreateResultsRepository(IMongoCollection<TestResult> collection, MongoClient client)
    {
        // GridFS requires a real driver client and database metadata in its constructor.
        // Result document operations still use the substituted collection.
        var settings = TestMongoSettings.Create();
        var database = new MongoDatabaseHarness()
            .UseDriverMetadata(client.GetDatabase(settings.DatabaseName))
            .AddCollection(collection).Database;
        return new TestResultsRepository(settings, database);
    }
}
