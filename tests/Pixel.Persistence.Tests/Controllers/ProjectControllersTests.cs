using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Services.Api.Controllers;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Controllers;

[TestFixture]
public class ProjectControllersTests
{
    private static readonly DateTime LaterThan = new(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);

    [Test(Description = "Forwards the platform and change cutoff and returns the repository's applications with HTTP 200.")]
    public async Task ApplicationListingForwardsPlatformAndTimestamp()
    {
        var repository = Substitute.For<IApplicationRepository>();
        var applications = new object[] { new { Name = "Browser" } };
        repository.GetAllApplications("web", LaterThan).Returns(applications);
        var controller = new ApplicationController(NullLogger<ApplicationController>.Instance, repository);

        var result = await controller.GetAllAsync("web", LaterThan);

        Assert.That(result, Is.TypeOf<OkObjectResult>().With.Property("Value").SameAs(applications));
    }

    [Test(Description = "Maps an in-use application deletion error to HTTP 409 with the repository message.")]
    public async Task ApplicationDeletionReportsRepositoryConflict()
    {
        var repository = Substitute.For<IApplicationRepository>();
        repository.DeleteAsync("app").Returns(Task.FromException(new InvalidOperationException("Application in use")));
        var controller = new ApplicationController(NullLogger<ApplicationController>.Instance, repository);

        var result = await controller.DeleteApplicationAsync("app");

        Assert.That(result, Is.TypeOf<ConflictObjectResult>().With.Property("Value").EqualTo("Application in use"));
    }

    [Test(Description = "Forwards the application ID and change cutoff and returns the matching controls with HTTP 200.")]
    public async Task ControlListingForwardsApplicationAndTimestamp()
    {
        var repository = Substitute.For<IControlRepository>();
        var controls = new object[] { new { ControlId = "login" } };
        repository.GetAllControlsForApplication("app", LaterThan).Returns(controls);
        var controller = new ControlController(NullLogger<ControlController>.Instance, repository, Substitute.For<IApplicationRepository>());

        var result = await controller.GetControls("app", LaterThan);

        Assert.That(result, Is.TypeOf<OkObjectResult>().With.Property("Value").SameAs(controls));
    }

    [Test(Description = "Returns HTTP 409 for a deleted control before attempting to store the uploaded image.")]
    public async Task ControlImageUploadRejectsDeletedControlBeforeReadingFile()
    {
        var repository = Substitute.For<IControlRepository>();
        repository.IsControlDeleted("app", "login").Returns(true);
        var controller = new ControlController(NullLogger<ControlController>.Instance, repository, Substitute.For<IApplicationRepository>());
        var image = new ControlImageMetaData { ApplicationId = "app", ControlId = "login" };

        var result = await controller.AddImage(image, null);

        Assert.That(result, Is.TypeOf<ConflictObjectResult>());
        await repository.DidNotReceiveWithAnyArgs().AddOrUpdateControlImage(default, default);
    }

    [Test(Description = "Forwards the requested project clone source and destination and returns the destination version.")]
    public async Task ProjectVersionReturnsRequestedVersionAndForwardsCloneSource()
    {
        var repository = Substitute.For<IProjectsRepository>();
        var clones = Substitute.For<IVersionCloneService>();
        var controller = new ProjectsController(NullLogger<ProjectsController>.Instance, repository, clones);
        var destination = new VersionInfo { Version = new Version(2, 0) };
        var source = new VersionInfo { Version = new Version(1, 0) };

        var result = await controller.AddProjectVersionAsync("project", new AddProjectVersionRequest(destination, source));

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>().With.Property("Value").SameAs(destination));
        await clones.Received(1).CloneProjectVersionAsync("project", destination, source, CancellationToken.None);
    }

    [Test(Description = "Returns HTTP 200 with an empty collection when the repository has no projects.")]
    public async Task ProjectListingReturnsAnEmptyCollection()
    {
        var repository = Substitute.For<IProjectsRepository>();
        repository.FindAllAsync(CancellationToken.None).Returns(Array.Empty<AutomationProject>());
        var controller = new ProjectsController(NullLogger<ProjectsController>.Instance, repository, Substitute.For<IVersionCloneService>());

        var result = await controller.GetAllAsync();

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>().With.Property("Value").Empty);
    }

    [TestCase(false, Description = "Forwards the source and destination versions for an active prefab and returns the new version.")]
    [TestCase(true, Description = "Returns HTTP 409 for a deleted prefab without invoking the clone operation.")]
    public async Task PrefabVersionChecksDeletionBeforeCloning(bool isDeleted)
    {
        var repository = Substitute.For<IPrefabsRepository>();
        repository.IsPrefabDeleted("prefab").Returns(isDeleted);
        var clones = Substitute.For<IVersionCloneService>();
        var controller = new PrefabsController(NullLogger<PrefabsController>.Instance, repository, Substitute.For<IApplicationRepository>(), clones);
        var destination = new VersionInfo { Version = new Version(2, 0) };
        var source = new VersionInfo { Version = new Version(1, 0) };

        var result = await controller.AddPrefabVersionAsync("prefab", new AddPrefabVersionRequest(destination, source));

        if (isDeleted)
        {
            Assert.That(result.Result, Is.TypeOf<ConflictObjectResult>());
            await clones.DidNotReceiveWithAnyArgs().ClonePrefabVersionAsync(default, default, default, default);
        }
        else
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>().With.Property("Value").SameAs(destination));
            await clones.Received(1).ClonePrefabVersionAsync("prefab", destination, source, CancellationToken.None);
        }
    }

    [TestCase(false, Description = "Inserts a missing control reference for the requested project and version.")]
    [TestCase(true, Description = "Updates the existing control reference for the requested project and version.")]
    public async Task ReferencesControllerUpdatesExistingControlReferenceOrAddsNewOne(bool exists)
    {
        var repository = Substitute.For<IReferencesRepository>();
        var controlRepository = Substitute.For<IControlRepository>();
        var controller = new ReferencesController(NullLogger<ReferencesController>.Instance, repository, controlRepository, Substitute.For<IPrefabsRepository>());
        var reference = new ControlReference { ApplicationId = "app", ControlId = "login" };
        using var cancellation = new CancellationTokenSource();
        repository.HasControlReference("project", "1.0", reference, cancellation.Token).Returns(exists);

        var result = await controller.AddOrUpdateControlReference("project", "1.0", reference, cancellation.Token);

        Assert.That(result, Is.TypeOf<OkResult>());
        await repository.Received(exists ? 1 : 0).UpdateControlReference("project", "1.0", reference);
        await repository.Received(exists ? 0 : 1).AddControlReference("project", "1.0", reference);
    }

    [Test(Description = "Rejects a reference to a deleted prefab with HTTP 409 and leaves the project reference list unchanged.")]
    public async Task ReferencesControllerRejectsADeletedPrefab()
    {
        var repository = Substitute.For<IReferencesRepository>();
        var prefabs = Substitute.For<IPrefabsRepository>();
        prefabs.IsPrefabDeleted("prefab").Returns(true);
        var controller = new ReferencesController(NullLogger<ReferencesController>.Instance, repository, Substitute.For<IControlRepository>(), prefabs);
        var reference = new PrefabReference { PrefabId = "prefab" };

        var result = await controller.AddOrUpdatePrefabReference("project", "1.0", reference, CancellationToken.None);

        Assert.That(result, Is.TypeOf<ConflictObjectResult>());
        await repository.DidNotReceiveWithAnyArgs().AddPrefabReference(default, default, default);
    }

    [Test(Description = "Returns the fixture identified by the requested project, version, and fixture ID.")]
    public async Task FixturesControllerReturnsTheScopedFixture()
    {
        var repository = Substitute.For<ITestFixtureRepository>();
        using var cancellation = new CancellationTokenSource();
        var fixture = new TestFixture { FixtureId = "fixture" };
        repository.FindByIdAsync("project", "1.0", "fixture", cancellation.Token).Returns(fixture);
        var controller = new FixturesController(NullLogger<FixturesController>.Instance, repository);

        var result = await controller.FindByIdAsync("project", "1.0", "fixture", cancellation.Token);

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>().With.Property("Value").SameAs(fixture));
    }

    [Test(Description = "Returns HTTP 200 with an empty list when no fixtures changed in the requested project version.")]
    public async Task FixturesControllerReturnsAnEmptyChangeList()
    {
        var repository = Substitute.For<ITestFixtureRepository>();
        repository.GetFixturesAsync("project", "1.0", LaterThan, CancellationToken.None).Returns(Array.Empty<TestFixture>());
        var controller = new FixturesController(NullLogger<FixturesController>.Instance, repository);

        var result = await controller.GetAllForProjectAsync("project", "1.0", LaterThan, CancellationToken.None);

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>().With.Property("Value").Empty);
    }

    [TestCase(false, Description = "Returns HTTP 200 with an empty test change list for the requested fixture and cutoff.")]
    [TestCase(true, Description = "Returns the changed test cases for the requested fixture and cutoff.")]
    public async Task TestsControllerReturnsTheFixtureScopedChangeList(bool hasChanges)
    {
        var repository = Substitute.For<ITestCaseRepository>();
        using var cancellation = new CancellationTokenSource();
        var changes = hasChanges ? new[] { new TestCase { TestCaseId = "login" } } : Array.Empty<TestCase>();
        repository.GetTestCasesAsync("project", "1.0", "fixture", LaterThan, cancellation.Token).Returns(changes);
        var controller = new TestsController(NullLogger<TestsController>.Instance, repository);

        var result = await controller.GetAllForFixtureAsync("project", "1.0", "fixture", LaterThan, cancellation.Token);

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>().With.Property("Value").EqualTo(changes));
        await repository.Received(1).GetTestCasesAsync("project", "1.0", "fixture", LaterThan, cancellation.Token);
    }

    [TestCase(false, Description = "Returns HTTP 200 when deleting an unused data source succeeds.")]
    [TestCase(true, Description = "Returns HTTP 409 and the repository message when the data source is in use.")]
    public async Task TestDataControllerMapsAnInUseDeleteToConflict(bool isInUse)
    {
        var repository = Substitute.For<ITestDataRepository>();
        if (isInUse)
        {
            repository.DeleteDataSourceAsync("project", "1.0", "data", CancellationToken.None)
                .Returns(Task.FromException(new InvalidOperationException("Data source in use")));
        }
        var controller = new TestDataController(NullLogger<TestDataController>.Instance, repository);

        var result = await controller.DeleteDataSourceAsync("project", "1.0", "data");

        if (isInUse)
            Assert.That(result.Result, Is.TypeOf<ConflictObjectResult>().With.Property("Value").EqualTo("Data source in use"));
        else
            Assert.That(result.Result, Is.TypeOf<OkResult>());
        await repository.Received(1).DeleteDataSourceAsync("project", "1.0", "data", CancellationToken.None);
    }
}
