using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Driver;
using MongoDB.Driver.GridFS;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Enums;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using System;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Integration;

[TestFixture]
[Category("Integration")]
public partial class MongoRepositoryIntegrationTests
{
    private MongoClient client;
    private IMongoDatabase database;
    private MongoDbSettings settings;

    [OneTimeSetUp]
    public void SetUp()
    {
        var connectionString = Environment.GetEnvironmentVariable("PIXEL_TEST_MONGODB_URI");
        if (string.IsNullOrWhiteSpace(connectionString))
            Assert.Ignore("Set PIXEL_TEST_MONGODB_URI to run against a disposable MongoDB instance.");

        client = new MongoClient(connectionString);
        database = client.GetDatabase($"pixel_tests_{Guid.NewGuid():N}");
        settings = new MongoDbSettings
        {
            TemplatesCollectionName = "templates",
            AutomationProjectCollectionName = "projects",
            PrefabProjectsCollectionName = "prefabs",
            TemplateHandlersName = "handlers",
            FixturesCollectionName = "fixtures",
            TestsCollectionName = "tests",
            TestDataCollectionName = "data",
            ProjectReferencesCollectionName = "references",
            ControlsCollectionName = "controls",
            TestResultsCollectionName = "results",
            SessionsCollectionName = "sessions",
            ProjectStatisticsCollectionName = "project-statistics",
            TestStatisticsCollectionName = "test-statistics",
            ImagesBucketName = "control-images",
            TraceImagesBucketName = "trace-images",
            ComposeFilesBucketName = "compose-files",
            ProjectFilesBucketName = "project-files",
            PrefabFilesBucketName = "prefab-files"
        };
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        if (database != null)
            await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName);
        client?.Dispose();
    }

    [Test(Description = "Checks sorted template results and filtered totals on a middle, final, and empty page.")]
    public async Task TemplatePaginationUsesFilteredTotalForEveryPage()
    {
        var repository = new TemplateRepository(NullLogger<TemplateRepository>.Instance, settings, database);
        var templates = Enumerable.Range(0, 7).Select(index => new SessionTemplate { Name = $"nightly-{index:00}" })
            .Append(new SessionTemplate { Name = "adhoc" });
        await database.GetCollection<SessionTemplate>(settings.TemplatesCollectionName).InsertManyAsync(templates);

        var secondPage = await repository.GetTemplatesAsync(new GetTemplatesRequest { TemplateFilter = "nightly", CurrentPage = 2, PageSize = 3 });
        var lastPage = await repository.GetTemplatesAsync(new GetTemplatesRequest { TemplateFilter = "nightly", CurrentPage = 3, PageSize = 3 });
        var emptyPage = await repository.GetTemplatesAsync(new GetTemplatesRequest { TemplateFilter = "missing", CurrentPage = 1, PageSize = 3 });

        Assert.Multiple(() =>
        {
            Assert.That(secondPage.Items.Select(item => item.Name), Is.EqualTo(new[] { "nightly-03", "nightly-02", "nightly-01" }));
            Assert.That(secondPage.ItemsCount, Is.EqualTo(7));
            Assert.That(secondPage.PageCount, Is.EqualTo(3));
            Assert.That(lastPage.Items.Select(item => item.Name), Is.EqualTo(new[] { "nightly-00" }));
            Assert.That(lastPage.ItemsCount, Is.EqualTo(7));
            Assert.That(emptyPage.Items, Is.Empty);
            Assert.That(emptyPage.ItemsCount, Is.Zero);
        });
    }

    [Test(Description = "Keeps deleted fixtures and data sources in change feeds while excluding deleted tests and tests at the cutoff.")]
    public async Task ProjectChangeFeedsRetainTheirOwnDeletedRecordRules()
    {
        var references = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var fixtures = new TestFixtureRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var cases = new TestCaseRepository(NullLogger<TestFixtureRepository>.Instance, settings, database);
        var data = new TestDataRepository(NullLogger<TestFixtureRepository>.Instance, settings, database, references);
        var since = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var later = since.AddHours(1);
        await database.GetCollection<TestFixture>(settings.FixturesCollectionName).InsertManyAsync(new[]
        {
            new TestFixture { ProjectId = "project", ProjectVersion = "1.0", FixtureId = "deleted", IsDeleted = true, LastUpdated = later },
            new TestFixture { ProjectId = "project", ProjectVersion = "2.0", FixtureId = "other-version", LastUpdated = later }
        });
        await database.GetCollection<TestCase>(settings.TestsCollectionName).InsertManyAsync(new[]
        {
            new TestCase { ProjectId = "project", ProjectVersion = "1.0", TestCaseId = "visible", LastUpdated = later },
            new TestCase { ProjectId = "project", ProjectVersion = "1.0", TestCaseId = "deleted", IsDeleted = true, LastUpdated = later },
            new TestCase { ProjectId = "project", ProjectVersion = "1.0", TestCaseId = "on-boundary", LastUpdated = since },
            new TestCase { ProjectId = "other-project", ProjectVersion = "1.0", TestCaseId = "other-project", LastUpdated = later }
        });
        await database.GetCollection<TestDataSource>(settings.TestDataCollectionName).InsertOneAsync(
            new TestDataSource { ProjectId = "project", ProjectVersion = "1.0", DataSourceId = "deleted", IsDeleted = true, LastUpdated = later });

        var fixtureChanges = await fixtures.GetFixturesAsync("project", "1.0", since, default);
        var caseChanges = await cases.GetTestCasesAsync("project", "1.0", since, default);
        var dataChanges = await data.GetDataSourcesAsync("project", "1.0", since, default);

        Assert.Multiple(() =>
        {
            Assert.That(fixtureChanges.Select(item => item.FixtureId), Is.EqualTo(new[] { "deleted" }));
            Assert.That(caseChanges.Select(item => item.TestCaseId), Is.EqualTo(new[] { "visible" }));
            Assert.That(dataChanges.Select(item => item.DataSourceId), Is.EqualTo(new[] { "deleted" }));
        });
    }

    [Test(Description = "Reads distinct GridFS bytes and metadata for project and prefab files with the same name.")]
    public async Task ProjectAndPrefabFilesRoundTripInSeparateGridFsBuckets()
    {
        IProjectFilesRepository projectFiles = new ProjectFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        IPrefabFilesRepository prefabFiles = new PrefabFilesRepository(NullLogger<FilesRepository>.Instance, settings, database);
        var project = new ProjectDataFile { FileName = "step.json", FilePath = "project/step.json", Tag = "step", Bytes = [1, 2, 3] };
        var prefab = new ProjectDataFile { FileName = "step.json", FilePath = "prefab/step.json", Tag = "step", Bytes = [4, 5] };
        await projectFiles.AddOrUpdateFileAsync("owner", "1.0", project);
        await prefabFiles.AddOrUpdateFileAsync("owner", "1.0", prefab);

        var projectResult = await projectFiles.GetFileAsync("owner", "1.0", "step.json");
        var prefabResult = await prefabFiles.GetFileAsync("owner", "1.0", "step.json");
        var missingVersion = await prefabFiles.GetFileAsync("owner", "2.0", "step.json");

        Assert.Multiple(() =>
        {
            Assert.That(projectResult.Bytes, Is.EqualTo(project.Bytes));
            Assert.That(projectResult.FilePath, Is.EqualTo(project.FilePath));
            Assert.That(prefabResult.Bytes, Is.EqualTo(prefab.Bytes));
            Assert.That(prefabResult.FilePath, Is.EqualTo(prefab.FilePath));
            Assert.That(missingVersion, Is.Null);
        });
    }

    [Test(Description = "Reads the replacement image with its control metadata and checks application isolation.")]
    public async Task ControlImagesReturnBytesAndMetadataForTheRequestedApplication()
    {
        var repository = new ControlRepository(NullLogger<ControlRepository>.Instance, settings, database);
        var metadata = new ControlImageMetaData { ApplicationId = "app", ControlId = "control", Version = "1.0", FileName = "image.png" };
        byte[] expected = [2, 4];
        await repository.AddOrUpdateControlImage(metadata, [1]);
        await repository.AddOrUpdateControlImage(metadata, expected);

        var image = (await repository.GetAllControlImagesForApplication("app", DateTime.UnixEpoch)).Single();
        var otherApplication = await repository.GetAllControlImagesForApplication("other", DateTime.UnixEpoch);

        Assert.Multiple(() =>
        {
            Assert.That(image.Bytes, Is.EqualTo(expected));
            Assert.That(image.ControlId, Is.EqualTo(metadata.ControlId));
            Assert.That(image.FileName, Is.EqualTo(metadata.FileName));
            Assert.That(image.Version, Is.EqualTo(metadata.Version));
            Assert.That(otherApplication, Is.Empty);
        });
    }

    [Test(Description = "Disambiguates identical trace filenames by test result ID and throws when the image is missing.")]
    public async Task TraceImageLookupIncludesTheTestResultIdentity()
    {
        var repository = new TestResultsRepository(settings, database);
        var metadata = new TraceImageMetaData { SessionId = "session", TestResultId = "first" };
        const string filename = "trace.png";
        byte[] expected = [2, 4];
        await repository.AddTraceImage(metadata, filename, expected);
        await repository.AddTraceImage(new TraceImageMetaData { SessionId = "session", TestResultId = "second" }, filename, [5]);

        var image = await repository.GetTraceImage("first", filename);

        Assert.That(image.Bytes, Is.EqualTo(expected));
        Assert.ThrowsAsync<GridFSFileNotFoundException>(() => repository.GetTraceImage("missing", filename));
    }

    [Test(Description = "Reads the replacement compose file bytes and confirms lookup fails after deletion.")]
    public async Task ComposeFileReplacementReturnsTheNewBytesAndCanBeDeleted()
    {
        var repository = new ComposeFilesRepository(NullLogger<ComposeFilesRepository>.Instance, settings, database);
        const string filename = "compose.yml";
        byte[] expected = [4, 2];
        Assert.That(await repository.CheckFileExistsAsync(filename), Is.False);
        await repository.AddOrUpdateFileAsync(filename, [1]);
        await repository.AddOrUpdateFileAsync(filename, expected);

        var file = await repository.GetFileAsync(filename);
        Assert.That(file.Bytes, Is.EqualTo(expected));

        await repository.DeleteFileAsync(filename);
        Assert.That(await repository.CheckFileExistsAsync(filename), Is.False);
    }

    [Test(Description = "Groups session results by test and version and derives timing statistics from successful executions.")]
    public async Task PerTestStatisticsGroupSessionOutcomesByTestAndVersion()
    {
        var sessions = Substitute.For<ITestSessionRepository>();
        var results = Substitute.For<ITestResultsRepository>();
        sessions.GetTestSessionAsync("session").Returns(new TestSession
        {
            ProjectVersion = "1.0",
            SessionStartTime = new DateTime(2025, 3, 7, 13, 0, 0, DateTimeKind.Utc)
        });
        results.GetTestResultsForSessionAsync("session").Returns(new[]
        {
            new TestResult { SessionId = "session", TestId = "first", Result = TestStatus.Success, ExecutionTime = 2 },
            new TestResult { SessionId = "session", TestId = "first", Result = TestStatus.Success, ExecutionTime = 7 },
            new TestResult { SessionId = "session", TestId = "first", Result = TestStatus.Failed, ExecutionTime = 13 },
            new TestResult { SessionId = "session", TestId = "second", Result = TestStatus.Failed, ExecutionTime = 5 }
        });
        var repository = new TestStatisticsRepository(settings, database, sessions, results);

        await repository.AddOrUpdateStatisticsAsync("session");

        var first = (await repository.GetTestStatisticsByIdAsync("first")).MonthlyStatistics.Single();
        var second = (await repository.GetTestStatisticsByIdAsync("second")).MonthlyStatistics.Single();
        Assert.Multiple(() =>
        {
            Assert.That(first.ProjectVersion, Is.EqualTo("1.0"));
            Assert.That(first.NumberOfTimesExecuted, Is.EqualTo(3));
            Assert.That(first.NumberOfTimesPassed, Is.EqualTo(2));
            Assert.That(first.NumberOfTimesFailed, Is.EqualTo(1));
            Assert.That(first.TotalExecutionTime, Is.EqualTo(9));
            Assert.That(first.MinExecutionTime, Is.EqualTo(2));
            Assert.That(first.MaxExecutionTime, Is.EqualTo(7));
            Assert.That(second.NumberOfTimesExecuted, Is.EqualTo(1));
            Assert.That(second.NumberOfTimesFailed, Is.EqualTo(1));
        });
        await results.Received().MarkTestProcessedAsync("session", "first");
        await results.Received(1).MarkTestProcessedAsync("session", "second");
    }
}
