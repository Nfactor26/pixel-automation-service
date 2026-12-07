using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Respository.Interfaces;
using Pixel.Persistence.Services.Api.Controllers;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Tests.Controllers;

[TestFixture]
public class FileControllersTests
{
    [Test(Description = "Forwards uploaded project file bytes and metadata with forward slashes in the stored path.")]
    public async Task ProjectFileUploadForwardsMetadataAndBytesWithNormalizedPath()
    {
        var repository = Substitute.For<IProjectFilesRepository>();
        var controller = new ProjectFilesController(NullLogger<ProjectFilesController>.Instance, repository);
        var request = new AddProjectFileRequest
        {
            ProjectId = "project",
            ProjectVersion = "1.0",
            FileName = "step.json",
            FilePath = @"steps\step.json",
            Tag = "steps"
        };
        byte[] bytes = [1, 2, 3];
        using var stream = new MemoryStream(bytes);

        var result = await controller.AddFile(request, new FormFile(stream, 0, stream.Length, "file", request.FileName));

        Assert.That(result, Is.TypeOf<OkResult>());
        await repository.Received(1).AddOrUpdateFileAsync("project", "1.0", Arg.Is<ProjectDataFile>(file =>
            file.ProjectId == "project" && file.ProjectVersion == "1.0" && file.FileName == "step.json"
            && file.FilePath == "steps/step.json" && file.Tag == "steps" && file.Bytes.SequenceEqual(bytes)));
    }

    [Test(Description = "Returns HTTP 404 when the named file is absent from the requested project version.")]
    public async Task ProjectFileLookupReturnsNotFoundForMissingFile()
    {
        var repository = Substitute.For<IProjectFilesRepository>();
        var controller = new ProjectFilesController(NullLogger<ProjectFilesController>.Instance, repository);

        var result = await controller.GetFileByName("project", "1.0", "missing");

        Assert.That(result, Is.TypeOf<NotFoundResult>());
        await repository.Received(1).GetFileAsync("project", "1.0", "missing");
    }

    [Test(Description = "Packages a matching prefab file in a ZIP archive using its stored path and original bytes.")]
    public async Task PrefabArchiveContainsMatchingFileAtItsStoredPath()
    {
        var repository = Substitute.For<IPrefabFilesRepository>();
        var tags = new[] { "steps" };
        var file = new ProjectDataFile { FilePath = "steps/step.json", Bytes = [4, 5] };
        repository.GetFilesAsync("prefab", "2.0", tags).Returns(SingleFile(file));
        var controller = new PrefabFilesController(NullLogger<PrefabFilesController>.Instance, repository);

        var result = await controller.GetFilesWithTag("prefab", "2.0", tags);

        var zip = (FileContentResult)result;
        using var archive = new ZipArchive(new MemoryStream(zip.FileContents));
        var entry = archive.Entries.Single();
        using var contents = new MemoryStream();
        using (var entryStream = entry.Open())
            await entryStream.CopyToAsync(contents);

        Assert.Multiple(() =>
        {
            Assert.That(zip.ContentType, Is.EqualTo("application/zip"));
            Assert.That(zip.FileDownloadName, Is.EqualTo("prefab.zip"));
            Assert.That(entry.FullName, Is.EqualTo(file.FilePath));
            Assert.That(contents.ToArray(), Is.EqualTo(file.Bytes));
        });
    }

    [Test(Description = "Returns HTTP 404 when the named file is absent from the requested prefab version.")]
    public async Task PrefabFileLookupReturnsNotFoundForMissingFile()
    {
        var repository = Substitute.For<IPrefabFilesRepository>();
        var controller = new PrefabFilesController(NullLogger<PrefabFilesController>.Instance, repository);

        var result = await controller.GetFileByName("prefab", "2.0", "missing");

        Assert.That(result, Is.TypeOf<NotFoundResult>());
        await repository.Received(1).GetFileAsync("prefab", "2.0", "missing");
    }

    [TestCase(false, Description = "Returns HTTP 404 when the compose file lookup returns no file.")]
    [TestCase(true, Description = "Returns HTTP 200 with the requested compose file when it exists.")]
    public async Task ComposeFileLookupMapsFilePresenceToResponse(bool exists)
    {
        var repository = Substitute.For<IComposeFilesRepository>();
        var file = new DataFile { FileName = "compose.yml", Bytes = [1] };
        repository.GetFileAsync(file.FileName).Returns(exists ? file : null);
        var controller = new ComposeFilesController(NullLogger<ComposeFilesController>.Instance, repository);

        var result = await controller.GetFileByName(file.FileName);

        if (exists)
            Assert.That(result, Is.TypeOf<OkObjectResult>().With.Property("Value").SameAs(file));
        else
            Assert.That(result, Is.TypeOf<NotFoundResult>());
    }

    private static async IAsyncEnumerable<ProjectDataFile> SingleFile(ProjectDataFile file)
    {
        await Task.CompletedTask;
        yield return file;
    }
}
