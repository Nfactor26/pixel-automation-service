using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository;

namespace Pixel.Persistence.Tests.Integration;

public partial class MongoRepositoryIntegrationTests
{
    [TestCase(false, Description = "Finds a control reference only under the matching project, version, and application.")]
    [TestCase(true, Description = "Finds a prefab reference only under the matching project, version, and application.")]
    public async Task ReferenceLookupRequiresTheMatchingProjectVersionAndApplication(bool prefab)
    {
        var repository = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var project = Guid.NewGuid().ToString("N");
        var version = new Version(1, 0);
        const string application = "app";
        const string item = "element";
        await repository.AddProjectReferences(project, "1.0", new ProjectReferences());
        await repository.AddProjectReferences(project, "2.0", new ProjectReferences());
        await repository.AddProjectReferences($"other-{project}", "1.0", new ProjectReferences());

        Func<string, string, string, Task<bool>> lookup;
        if (prefab)
        {
            var reference = new PrefabReference { ApplicationId = application, PrefabId = item, Version = new VersionInfo { Version = version } };
            await repository.AddPrefabReference(project, "1.0", reference);
            lookup = (projectId, projectVersion, applicationId) => repository.HasPrefabReference(projectId, projectVersion,
                new PrefabReference { ApplicationId = applicationId, PrefabId = item, Version = reference.Version });
        }
        else
        {
            await repository.AddControlReference(project, "1.0", new ControlReference { ApplicationId = application, ControlId = item, Version = version });
            lookup = (projectId, projectVersion, applicationId) => repository.HasControlReference(projectId, projectVersion,
                new ControlReference { ApplicationId = applicationId, ControlId = item, Version = version });
        }

        Assert.That(await lookup(project, "1.0", application), Is.True);
        Assert.That(await lookup(project, "1.0", "unrelated"), Is.False);
        Assert.That(await lookup(project, "2.0", application), Is.False);
        Assert.That(await lookup($"other-{project}", "1.0", application), Is.False);
    }

    [Test(Description = "Rejects a duplicate reference document and updates editor imports without changing other versions or fixture references.")]
    public async Task EditorReferencesUpdateOnlyTheRequestedProjectVersion()
    {
        var repository = new ReferencesRepository(NullLogger<ReferencesRepository>.Instance, settings, database);
        var project = Guid.NewGuid().ToString("N");
        await repository.AddProjectReferences(project, "1.0", new ProjectReferences { Fixtures = ["fixture"] });
        await repository.AddProjectReferences(project, "2.0", new ProjectReferences());
        Assert.ThrowsAsync<InvalidOperationException>(() => repository.AddProjectReferences(project, "1.0", new ProjectReferences()));

        await repository.SetEditorReferences(project, "1.0", new EditorReferences { ScriptImports = ["System.Linq"] });

        var updated = await repository.GetProjectReferences(project, "1.0");
        Assert.That(updated.EditorReferences.ScriptImports, Is.EqualTo(new[] { "System.Linq" }));
        Assert.That(updated.Fixtures, Is.EqualTo(new[] { "fixture" }));
        Assert.That((await repository.GetProjectReferences(project, "2.0")).EditorReferences.ScriptImports, Is.Empty);
    }
}
