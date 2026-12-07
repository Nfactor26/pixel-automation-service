using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Core.Response;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Services.Api.Controllers;
using Pixel.Persistence.Services.Api.Jobs;
using Pixel.Persistence.Services.Api.Services;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Controllers;

[TestFixture]
public class ExecutionControllersTests
{
    [Test(Description = "Returns the repository's session page with its paging metadata intact.")]
    public async Task TestSessionControllerPreservesPageMetadata()
    {
        var repository = Substitute.For<ITestSessionRepository>();
        var request = new TestSessionRequest { CurrentPage = 2, PageSize = 5 };
        var page = new PagedList<TestSession>(new[] { new TestSession { Id = "session" } }, 6, 2, 5);
        repository.GetTestSessionsAsync(request).Returns(page);
        var controller = new TestSessionController(repository);

        var result = await controller.Get(request);

        Assert.That(result, Is.SameAs(page));
    }

    [TestCase(false, Description = "Returns HTTP 404 when the repository reports that no session was deleted.")]
    [TestCase(true, Description = "Returns HTTP 200 when the repository reports a successful session deletion.")]
    public async Task TestSessionControllerMapsDeleteOutcome(bool deleted)
    {
        var repository = Substitute.For<ITestSessionRepository>();
        repository.TryDeleteTestSessionAsync("session").Returns(deleted);
        var controller = new TestSessionController(repository);

        var result = await controller.Delete("session");

        Assert.That(result.GetType(), Is.EqualTo(deleted ? typeof(OkResult) : typeof(NotFoundResult)));
    }

    [Test(Description = "Returns the repository's test result page with its paging metadata intact.")]
    public async Task TestResultControllerPreservesPageMetadata()
    {
        var repository = Substitute.For<ITestResultsRepository>();
        var request = new TestResultRequest { CurrentPage = 2, PageSize = 5 };
        var page = new PagedList<TestResult>(new[] { new TestResult { Id = "result" } }, 6, 2, 5);
        repository.GetTestResultsAsync(request).Returns(page);
        var controller = new TestResultController(NullLogger<TestResultController>.Instance, repository);

        Assert.That(await controller.Get(request), Is.SameAs(page));
    }

    [Test(Description = "Forwards the failure-reason update to the repository and returns HTTP 200.")]
    public async Task TestResultControllerPersistsFailureReasonRequest()
    {
        var repository = Substitute.For<ITestResultsRepository>();
        var request = new UpdateFailureReasonRequest();
        var controller = new TestResultController(NullLogger<TestResultController>.Instance, repository);

        var result = await controller.Update(request);

        Assert.That(result, Is.TypeOf<OkResult>());
        await repository.Received(1).UpdateFailureReasonAsync(request);
    }

    [TestCase(false, Description = "Returns HTTP 404 when the requested project has no statistics document.")]
    [TestCase(true, Description = "Returns the matching project statistics document when it exists.")]
    public async Task ProjectStatisticsControllerMapsMissingAndPresentDocuments(bool exists)
    {
        var repository = Substitute.For<IProjectStatisticsRepository>();
        var statistics = new ProjectStatistics { ProjectId = "project" };
        repository.GetProjectStatisticsByIdAsync("project").Returns(exists ? statistics : null);
        var controller = new ProjectStatisticsController(repository);

        var result = await controller.Get("project");

        if (exists)
            Assert.That(result.Value, Is.SameAs(statistics));
        else
            Assert.That(result.Result, Is.TypeOf<NotFoundResult>());
    }

    [TestCase(false, Description = "Returns HTTP 404 when the requested test has no statistics document.")]
    [TestCase(true, Description = "Returns the matching test statistics document when it exists.")]
    public async Task TestStatisticsControllerMapsMissingAndPresentDocuments(bool exists)
    {
        var repository = Substitute.For<ITestStatisticsRepository>();
        var statistics = new TestStatistics { TestId = "case" };
        repository.GetTestStatisticsByIdAsync("case").Returns(exists ? statistics : null);
        var controller = new TestStatisticsController(repository);

        var result = await controller.Get("case");

        if (exists)
            Assert.That(result.Value, Is.SameAs(statistics));
        else
            Assert.That(result.Result, Is.TypeOf<NotFoundResult>());
    }

    [Test(Description = "Forwards the requested template filter and paging values and returns the repository page.")]
    public async Task TemplateControllerReturnsFilteredPageFromRepository()
    {
        var repository = Substitute.For<ITemplateRepository>();
        var request = new GetTemplatesRequest { CurrentPage = 2, PageSize = 3, TemplateFilter = "nightly" };
        var page = new PagedList<SessionTemplate>(new[] { new SessionTemplate { Name = "nightly" } }, 4, 2, 3);
        repository.GetTemplatesAsync(request).Returns(page);
        var controller = new TemplatesController(NullLogger<TemplatesController>.Instance, repository);

        Assert.That(await controller.Get(request), Is.SameAs(page));
    }

    [Test(Description = "Returns HTTP 400 for a duplicate template name without inserting it.")]
    public async Task TemplateControllerDoesNotWriteDuplicateName()
    {
        var repository = Substitute.For<ITemplateRepository>();
        var template = new SessionTemplate { Name = "nightly" };
        repository.GetTemplateByNameAsync(template.Name).Returns(new SessionTemplate { Name = template.Name });
        var controller = new TemplatesController(NullLogger<TemplatesController>.Instance, repository);

        var result = await controller.Create(template);

        Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        await repository.DidNotReceiveWithAnyArgs().CreateTemplateAsync(default);
    }

    [Test(Description = "Forwards the handler filter and paging values and returns the repository page.")]
    public async Task HandlersControllerReturnsFilteredPageFromRepository()
    {
        var repository = Substitute.For<ITemplateHandlerRepository>();
        var request = new GetHandlersRequest { CurrentPage = 2, PageSize = 3, HandlerFilter = "nightly" };
        var page = new PagedList<TemplateHandler>(new[] { new DockerTemplateHandler { Name = "nightly" } }, 4, 2, 3);
        repository.GetHandlersAsync(request).Returns(page);
        var controller = new HandlersController(NullLogger<HandlersController>.Instance, repository);

        Assert.That(await controller.Get(request), Is.SameAs(page));
    }

    [Test(Description = "Returns HTTP 404 when no handler has the requested name.")]
    public async Task HandlersControllerReturnsNotFoundForMissingName()
    {
        var repository = Substitute.For<ITemplateHandlerRepository>();
        var controller = new HandlersController(NullLogger<HandlersController>.Instance, repository);

        var result = await controller.FindByNameAsync("missing");

        Assert.That(result.Result, Is.TypeOf<NotFoundResult>());
        await repository.Received(1).FindByNameAsync("missing", CancellationToken.None);
    }

    [Test(Description = "Returns HTTP 400 for a duplicate trigger without calling the job manager.")]
    public async Task TriggersControllerRejectsDuplicateTrigger()
    {
        var templates = Substitute.For<ITemplateRepository>();
        var jobs = Substitute.For<IJobManager>();
        var trigger = new CronSessionTrigger { Name = "nightly", Handler = "handler", Group = "agents", CronExpression = "0 0 0 * * ?" };
        var template = new SessionTemplate { Id = "template", Triggers = { trigger } };
        templates.GetTemplateByIdAsync(template.Id).Returns(template);
        using var scheduling = new QuartzJobBuilderService(NullLogger<QuartzJobBuilderService>.Instance, templates, jobs);
        var administration = new TriggerAdministrationService(templates, scheduling);
        var controller = new TriggersController(NullLogger<TriggersController>.Instance, templates, jobs, administration);

        var result = await controller.AddTriggerToTemplate(new AddTriggerRequest(template.Id, trigger));

        Assert.That(result, Is.TypeOf<BadRequestObjectResult>());
        Assert.That(jobs.ReceivedCalls(), Is.Empty);
    }

    [Test(Description = "Forwards the loaded template and on-demand trigger to the job manager and returns HTTP 200.")]
    public async Task TriggersControllerForwardsOnDemandExecutionSettings()
    {
        var templates = Substitute.For<ITemplateRepository>();
        var jobs = Substitute.For<IJobManager>();
        var template = new SessionTemplate { Id = "template" };
        templates.GetTemplateByIdAsync(template.Id).Returns(template);
        var trigger = new CronSessionTrigger { Name = "manual" };
        var controller = new TriggersController(NullLogger<TriggersController>.Instance, templates, jobs, Substitute.For<ITriggerAdministrationService>());

        var result = await controller.RunTriggerAsync(new RunTriggerRequest(template.Id, trigger));

        Assert.That(result, Is.TypeOf<OkResult>());
        await jobs.Received(1).RunTriggerAsync(template, trigger);
    }

    [Test(Description = "Challenges the OpenID Connect scheme and sets the post-login redirect to the home page.")]
    public void AuthenticationControllerChallengesOpenIdConnectAndRedirectsHome()
    {
        var result = (ChallengeResult)new AuthenticationController().LogIn();

        Assert.Multiple(() =>
        {
            Assert.That(result.AuthenticationSchemes, Is.EqualTo(new[] { OpenIdConnectDefaults.AuthenticationScheme }));
            Assert.That(result.Properties.RedirectUri, Is.EqualTo("/"));
        });
    }

    [Test(Description = "Requests sign-out from both the cookie and OpenID Connect schemes.")]
    public void AuthenticationControllerSignsOutCookieAndOpenIdConnectSchemes()
    {
        var result = (SignOutResult)new AuthenticationController().LogOut();

        Assert.That(result.AuthenticationSchemes, Is.EquivalentTo(new[]
        {
            CookieAuthenticationDefaults.AuthenticationScheme,
            OpenIdConnectDefaults.AuthenticationScheme
        }));
    }
}
