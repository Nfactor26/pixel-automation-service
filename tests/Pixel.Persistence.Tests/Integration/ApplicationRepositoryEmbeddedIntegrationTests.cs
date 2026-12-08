using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;
using MongoDB.Driver;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Tests.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Integration;

[TestFixture]
[Category("Integration")]
public sealed class ApplicationRepositoryEmbeddedIntegrationTests
{
    private MongoClient client;
    private IMongoDatabase database;
    private MongoDbSettings settings;

    [OneTimeSetUp]
    public void SetUp()
    {
        var connectionString = Environment.GetEnvironmentVariable("PIXEL_TEST_MONGODB_URI");
        if (string.IsNullOrWhiteSpace(connectionString)) Assert.Ignore("Set PIXEL_TEST_MONGODB_URI to run against a disposable MongoDB instance.");
        client = new MongoClient(connectionString);
        database = client.GetDatabase($"pixel_app_coverage_{Guid.NewGuid():N}");
        settings = TestMongoSettings.Create();
    }

    [OneTimeTearDown]
    public async Task TearDown()
    {
        if (database != null) await client.DropDatabaseAsync(database.DatabaseNamespace.DatabaseName);
        client?.Dispose();
    }

    [Test(Description = "Checks persisted control moves, screen renaming, and prefab assignment within the selected application screens.")]
    public async Task ScreenMembershipQueriesAndMovesUpdateOnlyTheSelectedEmbeddedScreens()
    {
        var collection = database.GetCollection<BsonDocument>(settings.ApplicationsCollectionName);
        await collection.InsertOneAsync(new BsonDocument
        {
            ["ApplicationId"] = "app",
            ["ApplicationDetails"] = new BsonDocument("ApplicationId", "app"),
            ["Screens"] = new BsonArray
            {
                new BsonDocument { ["ScreenId"] = "home", ["ScreenName"] = "Home", ["AvailableControls"] = new BsonArray { "login" }, ["AvailablePrefabs"] = new BsonArray() },
                new BsonDocument { ["ScreenId"] = "details", ["ScreenName"] = "Details", ["AvailableControls"] = new BsonArray(), ["AvailablePrefabs"] = new BsonArray() }
            }
        });
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, settings, database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());

        Assert.That(await repository.GetScreenForControl("app", "login"), Is.EqualTo("home"));
        Assert.That(await repository.GetScreenForControl("app", "missing"), Is.Empty);
        await repository.AddControlToScreen("app", "search", "details");
        await repository.AddControlToScreen("app", "login", "details"); // existing membership is retained
        await repository.MoveControlToScreen("app", "login", "details");
        await repository.RenameScreenAsync("app", "details", "More details");
        await repository.AddPrefabToScreen("app", "header", "home");

        var app = await collection.Find(Builders<BsonDocument>.Filter.Eq("ApplicationId", "app")).SingleAsync();
        var screens = app["Screens"].AsBsonArray;
        var home = screens.Single(screen => screen["ScreenId"] == "home").AsBsonDocument;
        var details = screens.Single(screen => screen["ScreenId"] == "details").AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(home["AvailableControls"].AsBsonArray, Is.Empty);
            Assert.That(home["AvailablePrefabs"].AsBsonArray.Select(item => item.AsString), Is.EqualTo(new[] { "header" }));
            Assert.That(details["ScreenName"].AsString, Is.EqualTo("More details"));
            Assert.That(details["AvailableControls"].AsBsonArray.Select(item => item.AsString).Order(), Is.EqualTo(new[] { "login", "search" }));
        });
        await repository.DeleteControlFromScreen("app", "search", "details");
        await repository.DeleteControlFromScreen("app", "search", "details");
        Assert.That(await repository.GetScreenForControl("app", "search"), Is.Empty);
    }

    [Test(Description = "Stores the new screen ID and name with empty control and prefab arrays.")]
    public async Task AddingScreenPersistsItsInitialEmptyMembershipArrays()
    {
        var collection = database.GetCollection<BsonDocument>(settings.ApplicationsCollectionName);
        await collection.InsertOneAsync(new BsonDocument
        {
            ["ApplicationId"] = "app-add-screen",
            ["ApplicationDetails"] = new BsonDocument("ApplicationId", "app-add-screen"),
            ["Screens"] = new BsonArray()
        });
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, settings, database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());

        await repository.AddScreenAsync("app-add-screen", new ApplicationScreen { ScreenId = "new", ScreenName = "New screen" });

        var document = await collection.Find(Builders<BsonDocument>.Filter.Eq("ApplicationId", "app-add-screen")).SingleAsync();
        var screen = document["Screens"].AsBsonArray.Single().AsBsonDocument;
        Assert.Multiple(() =>
        {
            Assert.That(screen["ScreenId"].AsString, Is.EqualTo("new"));
            Assert.That(screen["ScreenName"].AsString, Is.EqualTo("New screen"));
            Assert.That(screen["AvailableControls"].AsBsonArray, Is.Empty);
            Assert.That(screen["AvailablePrefabs"].AsBsonArray, Is.Empty);
        });
    }

    [Test(Description = "Finds existing prefab membership and assigns an unassigned prefab without altering control membership.")]
    public async Task PrefabLookupAndAssignmentUsePrefabMembership()
    {
        var collection = database.GetCollection<BsonDocument>(settings.ApplicationsCollectionName);
        await collection.InsertOneAsync(new BsonDocument
        {
            ["ApplicationId"] = "app-prefabs",
            ["ApplicationDetails"] = new BsonDocument("ApplicationId", "app-prefabs"),
            ["Screens"] = new BsonArray
            {
                new BsonDocument { ["ScreenId"] = "home", ["ScreenName"] = "Home", ["AvailableControls"] = new BsonArray { "search" }, ["AvailablePrefabs"] = new BsonArray { "header" } },
                new BsonDocument { ["ScreenId"] = "details", ["ScreenName"] = "Details", ["AvailableControls"] = new BsonArray(), ["AvailablePrefabs"] = new BsonArray() }
            }
        });
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, settings, database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());

        Assert.That(await repository.GetScreenForPrefab("app-prefabs", "header"), Is.EqualTo("home"));
        Assert.That(await repository.GetScreenForPrefab("app-prefabs", "missing"), Is.Empty);
        await repository.DeletePrefabFromScreen("app-prefabs", "missing", "home");
        await repository.MovePrefabToScreen("app-prefabs", "new-prefab", "details");

        Assert.That(await repository.GetScreenForPrefab("app-prefabs", "header"), Is.EqualTo("home"));
        Assert.That(await repository.GetScreenForPrefab("app-prefabs", "new-prefab"), Is.EqualTo("details"));
        Assert.That(await repository.GetScreenForControl("app-prefabs", "search"), Is.EqualTo("home"));
    }

    [Test(Description = "Rejects duplicate creation and missing or malformed updates while preserving the existing application.")]
    public async Task ApplicationWritesRejectDuplicateCreatesAndMissingUpdates()
    {
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, settings, database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());
        const string existing = """{ "ApplicationDetails": { "ApplicationId": "app-lifecycle", "ApplicationName": "Existing" }, "ApplicationType": "Web", "IsDeleted": false }""";
        const string missing = """{ "ApplicationDetails": { "ApplicationId": "app-missing", "ApplicationName": "Missing" }, "IsDeleted": false }""";
        await repository.AddApplication(existing);

        Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddApplication(existing));
        Assert.ThrowsAsync<InvalidOperationException>(() => repository.UpdateApplication(missing));
        Assert.ThrowsAsync<ArgumentException>(() => repository.UpdateApplication("{invalid"));

        var application = (IDictionary<string, object>)await repository.FindByIdAsync("app-lifecycle");
        var details = (IDictionary<string, object>)application["ApplicationDetails"];
        Assert.That(details["ApplicationName"], Is.EqualTo("Existing"));
        Assert.That(application.Keys, Does.Not.Contain("Revision"));
        Assert.That(await repository.CheckApplicationExists("app-missing"), Is.False);
    }

    [TestCase(false, Description = "A missing destination screen leaves the control on its source screen.")]
    [TestCase(true, Description = "A missing destination screen leaves the prefab on its source screen.")]
    public async Task MoveToMissingScreenPreservesSourceMembership(bool prefab)
    {
        var (repository, applicationId) = await SeedScreenMembershipAsync();

        var moved = prefab
            ? await repository.MovePrefabToScreen(applicationId, "prefab", "missing")
            : await repository.MoveControlToScreen(applicationId, "control", "missing");

        Assert.That(moved, Is.False);
        Assert.That(await repository.GetScreenForControl(applicationId, "control"), Is.EqualTo("home"));
        Assert.That(await repository.GetScreenForPrefab(applicationId, "prefab"), Is.EqualTo("home"));
    }

    [Test(Description = "Moves and removes a registered prefab with a distinct ID while preserving both screens' control membership.")]
    public async Task ExistingPrefabMovesAndRemovesIndependentlyOfControls()
    {
        var (repository, applicationId) = await SeedScreenMembershipAsync();
        var collection = database.GetCollection<BsonDocument>(settings.ApplicationsCollectionName);
        var filter = Builders<BsonDocument>.Filter.Eq("ApplicationId", applicationId);

        Assert.That(await repository.MovePrefabToScreen(applicationId, "prefab", "details"), Is.True);
        Assert.That(await repository.MovePrefabToScreen(applicationId, "prefab", "details"), Is.True);

        var moved = await collection.Find(filter).SingleAsync();
        var movedScreens = moved["Screens"].AsBsonArray;
        Assert.That(movedScreens.Single(screen => screen["ScreenId"] == "home")["AvailablePrefabs"].AsBsonArray, Is.Empty);
        Assert.That(movedScreens.Single(screen => screen["ScreenId"] == "details")["AvailablePrefabs"].AsBsonArray,
            Is.EqualTo(new BsonArray { "prefab" }));

        await repository.DeletePrefabFromScreen(applicationId, "prefab", "details");

        Assert.That(await repository.GetScreenForPrefab(applicationId, "prefab"), Is.Empty);
        Assert.That(await repository.GetScreenForControl(applicationId, "control"), Is.EqualTo("home"));
        Assert.That(await repository.GetScreenForControl(applicationId, "other-control"), Is.EqualTo("details"));
    }

    private async Task<(ApplicationRepository Repository, string ApplicationId)> SeedScreenMembershipAsync()
    {
        var applicationId = Guid.NewGuid().ToString("N");
        var collection = database.GetCollection<BsonDocument>(settings.ApplicationsCollectionName);
        await collection.InsertOneAsync(new BsonDocument
        {
            ["ApplicationId"] = applicationId,
            ["Screens"] = new BsonArray
            {
                new BsonDocument
                {
                    ["ScreenId"] = "home", ["AvailableControls"] = new BsonArray { "control" },
                    ["AvailablePrefabs"] = new BsonArray { "prefab" }
                },
                new BsonDocument
                {
                    ["ScreenId"] = "details", ["AvailableControls"] = new BsonArray { "other-control" },
                    ["AvailablePrefabs"] = new BsonArray()
                }
            }
        });
        var repository = new ApplicationRepository(NullLogger<ApplicationRepository>.Instance, settings, database,
            Substitute.For<IControlRepository>(), Substitute.For<IPrefabsRepository>());
        return (repository, applicationId);
    }
}
