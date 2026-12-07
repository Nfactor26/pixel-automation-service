using System;
using System.Linq;
using System.Threading.Tasks;
using MongoDB.Bson;
using NUnit.Framework;
using Pixel.Persistence.Core.Enums;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [TestCase(SessionStatus.InProgress, false, false, Description = "Excludes an in-progress session from pending processing even when its flag is unset.")]
    [TestCase(SessionStatus.Completed, false, true, Description = "Includes an unprocessed completed session and removes it from pending results once marked processed.")]
    [TestCase(SessionStatus.Aborted, false, true, Description = "Includes an unprocessed aborted session and removes it from pending results once marked processed.")]
    [TestCase(SessionStatus.Completed, true, false, Description = "Excludes a completed session already marked processed.")]
    public async Task SessionProcessingUsesBothStatusAndProcessedFlag(SessionStatus status, bool processed, bool pending)
    {
        var repository = new TestSessionRespository(settings, database);
        var session = new TestSession
        {
            SessionStatus = status, IsProcessed = processed,
            SessionStartTime = new DateTime(2035, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        await repository.AddTestSessionAsync(session);

        Assert.That((await repository.GetUnprocessedSessionsAsync()).Contains(session.Id), Is.EqualTo(pending));
        Assert.That((await repository.GetTestSessionsAsync()).Select(item => item.Id), Does.Contain(session.Id));
        var page = await repository.GetTestSessionsAsync(new TestSessionRequest
        {
            ExecutedAfter = session.SessionStartTime.AddDays(-1), CurrentPage = 1, PageSize = 20
        });
        Assert.That(page.Items.Select(item => item.Id), Does.Contain(session.Id));

        await repository.MarkSessionProcessedAsync(session.Id);
        var stored = await repository.GetTestSessionAsync(session.Id);
        Assert.That(stored.IsProcessed, Is.True);
        Assert.That(await repository.GetUnprocessedSessionsAsync(), Does.Not.Contain(session.Id));

        stored.TotalNumberOfTests = 3;
        await repository.UpdateTestSessionAsync(session.Id, stored);
        Assert.That((await repository.GetTestSessionAsync(session.Id)).TotalNumberOfTests, Is.EqualTo(3));
        Assert.That(await repository.TryDeleteTestSessionAsync(session.Id), Is.True);
        Assert.That(await repository.GetTestSessionAsync(session.Id), Is.Null);
    }

    [TestCase(SortDirection.None, null, 1, 2, Description = "Applies every result filter and falls back to execution order when no sort is requested.")]
    [TestCase(SortDirection.Ascending, null, 1, 2, Description = "Applies every result filter and falls back to execution order when ascending sort has no field.")]
    [TestCase(SortDirection.Ascending, nameof(TestResult.ExecutedOn), 2, 1, Description = "Applies every result filter and sorts matching results by execution timestamp from earliest to latest.")]
    [TestCase(SortDirection.Descending, nameof(TestResult.ExecutedOn), 1, 2, Description = "Applies every result filter and sorts matching results by execution timestamp from latest to earliest.")]
    public async Task ResultPagesApplyScopeAndUseRequestedSort(SortDirection direction, string sortBy, int first, int second)
    {
        var repository = new TestResultsRepository(settings, database);
        var sessionId = ObjectId.GenerateNewId().ToString();
        var cutoff = new DateTime(2030, 2, 1, 0, 0, 0, DateTimeKind.Utc);

        TestResult Result(int order, DateTime executedOn, string project = "target", string test = "test",
            string fixture = "fixture", TestStatus status = TestStatus.Failed, string session = null) => new()
        {
            SessionId = session ?? sessionId, ProjectId = project, TestId = test, FixtureName = fixture,
            Result = status, ExecutionOrder = order, ExecutedOn = executedOn
        };

        foreach (var item in new[]
        {
            Result(1, cutoff.AddHours(1)), Result(2, cutoff), Result(3, cutoff.AddMilliseconds(-1)),
            Result(4, cutoff, project: "other"), Result(5, cutoff, test: "other"),
            Result(6, cutoff, fixture: "other"), Result(7, cutoff, status: TestStatus.Success),
            Result(8, cutoff, session: ObjectId.GenerateNewId().ToString())
        })
            await repository.AddTestResultAsync(item);

        var page = await repository.GetTestResultsAsync(new TestResultRequest
        {
            SessionId = sessionId, ProjectId = "target", TestId = "test", FixtureName = "fixture",
            Result = TestStatus.Failed, ExecutedAfter = cutoff, SortDirection = direction, SortBy = sortBy,
            CurrentPage = 1, PageSize = 10
        });
        Assert.That(page.Items.Select(item => item.ExecutionOrder), Is.EqualTo(new[] { first, second }));
        Assert.That(page.ItemsCount, Is.EqualTo(2));

        var unfiltered = await repository.GetTestResultsAsync(new TestResultRequest { CurrentPage = 1, PageSize = 100 });
        Assert.That(unfiltered.Items.Count(item => item.SessionId == sessionId), Is.EqualTo(7));
    }

    [Test(Description = "Updates the failed result and processing flag in the target session while omitting traces from session listings.")]
    public async Task ResultDetailsAndProcessingStayScopedToTheirSession()
    {
        var repository = new TestResultsRepository(settings, database);
        var sessionId = ObjectId.GenerateNewId().ToString();
        var otherSessionId = ObjectId.GenerateNewId().ToString();
        var failed = new TestResult
        {
            SessionId = sessionId, TestId = "test", Result = TestStatus.Failed,
            FailureDetails = new FailureDetails { FailureReason = "original" },
            Traces = [new MessageTraceData { Messsage = "logged detail" }]
        };
        var passed = new TestResult
        {
            SessionId = sessionId, TestId = "passed", Result = TestStatus.Success,
            FailureDetails = new FailureDetails { FailureReason = "original" }
        };
        var unrelated = new TestResult
        {
            SessionId = otherSessionId, TestId = failed.TestId, Result = TestStatus.Failed,
            FailureDetails = new FailureDetails { FailureReason = "original" }
        };
        foreach (var result in new[] { failed, passed, unrelated })
            await repository.AddTestResultAsync(result);

        await repository.UpdateFailureReasonAsync(new UpdateFailureReasonRequest(sessionId, failed.TestId, "reviewed"));
        await repository.UpdateFailureReasonAsync(new UpdateFailureReasonRequest(sessionId, passed.TestId, "reviewed"));
        await repository.MarkTestProcessedAsync(sessionId, failed.TestId);

        var storedFailure = await repository.GetTestResultAsync(failed.Id);
        Assert.That(storedFailure.IsProcessed, Is.True);
        Assert.That(storedFailure.FailureDetails.FailureReason, Is.EqualTo("reviewed"));
        Assert.That(storedFailure.Traces.Single(), Is.TypeOf<MessageTraceData>());
        var sessionResults = (await repository.GetTestResultsForSessionAsync(sessionId)).ToArray();
        Assert.That(sessionResults.Select(item => item.Id), Is.EquivalentTo(new[] { failed.Id, passed.Id }));
        Assert.That(sessionResults.SelectMany(item => item.Traces), Is.Empty);
        Assert.That(sessionResults.Single(item => item.Id == passed.Id).FailureDetails.FailureReason, Is.EqualTo("original"));
        var storedUnrelated = await repository.GetTestResultAsync(unrelated.Id);
        Assert.That(storedUnrelated.IsProcessed, Is.False);
        Assert.That(storedUnrelated.FailureDetails.FailureReason, Is.EqualTo("original"));
    }

    [Test(Description = "Returns every trace image for the requested result and an empty list for an unknown result.")]
    public async Task TraceImageListReturnsAllFilesForOnlyTheRequestedResult()
    {
        var repository = new TestResultsRepository(settings, database);
        var resultId = ObjectId.GenerateNewId().ToString();
        var metadata = new TraceImageMetaData { SessionId = "session", TestResultId = resultId };
        await repository.AddTraceImage(metadata, "before.png", [1, 2]);
        await repository.AddTraceImage(metadata, "after.png", [3, 4]);
        await repository.AddTraceImage(new TraceImageMetaData { SessionId = "session", TestResultId = "other" }, "before.png", [5]);

        var files = (await repository.GetTraceImages(resultId)).ToDictionary(file => file.FileName);
        Assert.That(files.Keys, Is.EquivalentTo(new[] { "before.png", "after.png" }));
        Assert.That(files["before.png"].Bytes, Is.EqualTo(new byte[] { 1, 2 }));
        Assert.That(files["after.png"].Bytes, Is.EqualTo(new byte[] { 3, 4 }));
        Assert.That(await repository.GetTraceImages(ObjectId.GenerateNewId().ToString()), Is.Empty);
    }

    [TestCase("1.0", 2, 1, Description = "Combines distinct sessions in one leap-year February bucket for the same project version.")]
    [TestCase("2.0", 2, 2, Description = "Creates separate statistics buckets for different project versions in the same month.")]
    [TestCase("1.0", 3, 2, Description = "Creates separate statistics buckets for different months of the same project version.")]
    public async Task StatisticsAggregateDistinctSessionsByMonthAndProjectVersion(string subsequentVersion, int subsequentMonth, int bucketCount)
    {
        var projectId = Guid.NewGuid().ToString("N");
        var projectName = $"Project {projectId}";
        var testId = Guid.NewGuid().ToString("N");
        var testName = $"Test {testId}";
        var sessions = new TestSessionRespository(settings, database);
        var results = new TestResultsRepository(settings, database);
        var projectStats = new ProjectStatisticsRepository(settings, database, sessions, results);
        var testStats = new TestStatisticsRepository(settings, database, sessions, results);

        async Task RecordSession(string version, int month, int day, TestStatus result, double duration)
        {
            var session = new TestSession
            {
                ProjectId = projectId, ProjectName = projectName, ProjectVersion = version,
                SessionStartTime = new DateTime(2024, month, day, 12, 0, 0, DateTimeKind.Utc)
            };
            await sessions.AddTestSessionAsync(session);
            var test = new TestResult
            {
                SessionId = session.Id, ProjectId = projectId, ProjectName = projectName,
                TestId = testId, TestName = testName, Result = result, ExecutionTime = duration
            };
            await results.AddTestResultAsync(test);
            await projectStats.AddOrUpdateStatisticsAsync(session.Id);
            await testStats.AddOrUpdateStatisticsAsync(session.Id);
            Assert.That((await results.GetTestResultAsync(test.Id)).IsProcessed, Is.True);
        }

        await RecordSession("1.0", 2, 1, TestStatus.Success, 8);
        await RecordSession("1.0", 2, 29, TestStatus.Failed, 99);
        await RecordSession(subsequentVersion, subsequentMonth, 10, TestStatus.Success, 4);

        var project = await projectStats.GetProjectStatisticsByNameAsync(projectName);
        var test = await testStats.GetTestStatisticsByNameAsync(testName);
        Assert.That(project.MonthlyStatistics, Has.Count.EqualTo(bucketCount));
        Assert.That(test.MonthlyStatistics, Has.Count.EqualTo(bucketCount));
        var februaryStart = new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc);
        var februaryEnd = new DateTime(2024, 2, 29, 23, 59, 59, DateTimeKind.Utc);
        var projectFebruary = project.MonthlyStatistics.Single(bucket => bucket.ProjectVersion == "1.0" && bucket.FromTime == februaryStart);
        var testFebruary = test.MonthlyStatistics.Single(bucket => bucket.ProjectVersion == "1.0" && bucket.FromTime == februaryStart);
        var expectedPasses = bucketCount == 1 ? 2 : 1;
        var expectedDuration = bucketCount == 1 ? 12 : 8;
        Assert.That(projectFebruary.ToTime, Is.EqualTo(februaryEnd));
        Assert.That(testFebruary.ToTime, Is.EqualTo(februaryEnd));
        Assert.That(projectFebruary.NumberOfTestsPassed, Is.EqualTo(expectedPasses));
        Assert.That(projectFebruary.NumberOfTestsFailed, Is.EqualTo(1));
        Assert.That(projectFebruary.TotalExecutionTime, Is.EqualTo(expectedDuration));
        Assert.That(testFebruary.NumberOfTimesExecuted, Is.EqualTo(expectedPasses + 1));
        Assert.That(testFebruary.NumberOfTimesFailed, Is.EqualTo(1));
        Assert.That(testFebruary.TotalExecutionTime, Is.EqualTo(expectedDuration));
        Assert.That(testFebruary.MinExecutionTime, Is.EqualTo(bucketCount == 1 ? 4 : 8));
        Assert.That(testFebruary.MaxExecutionTime, Is.EqualTo(8));
        Assert.ThrowsAsync<ArgumentException>(() => projectStats.CreateAsync(project));
    }
}
