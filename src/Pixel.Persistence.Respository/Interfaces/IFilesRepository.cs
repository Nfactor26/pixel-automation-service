using Pixel.Persistence.Core.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository.Interfaces;

/// <summary>Describes a stored file without loading its contents.</summary>
/// <param name="FileName">The filename that identifies the file within a version.</param>
/// <param name="FilePath">The file's path in the project or prefab.</param>
/// <param name="Tag">The stored file category.</param>
public sealed record FileCloneMetadata(string FileName, string FilePath, string Tag);

/// <summary>Stores files for automation project versions.</summary>
public interface IProjectFilesRepository : IFilesRepository
{

}

/// <summary>Stores files for prefab versions.</summary>
public interface IPrefabFilesRepository : IFilesRepository
{

}

/// <summary>Stores versioned project or prefab files and supports retryable clone copies.</summary>
public interface IFilesRepository
{
    /// <summary>
    /// Get all the files belonging to a given version of project and a matching tag
    /// </summary>
    /// <param name="projectId"></param>
    /// <param name="projectVersion"></param>
    /// <param name="tags"></param>
    /// <returns></returns>
    IAsyncEnumerable<ProjectDataFile> GetFilesAsync(string projectId, string projectVersion, string[] tags);

    /// <summary>Reads the source version's files one payload at a time for cloning.</summary>
    /// <param name="projectId">The source project or prefab identifier.</param>
    /// <param name="projectVersion">The source version.</param>
    /// <returns>One file per filename. For legacy duplicates, the oldest upload is selected.</returns>
    IAsyncEnumerable<ProjectDataFile> GetCloneFilesAsync(string projectId, string projectVersion);

    /// <summary>Reads visible file metadata for a version without downloading payloads.</summary>
    /// <param name="projectId">The project or prefab identifier.</param>
    /// <param name="projectVersion">The version to inspect.</param>
    /// <returns>File records in descending upload order, including any duplicate filenames.</returns>
    Task<IReadOnlyList<FileCloneMetadata>> GetFileMetadataAsync(string projectId, string projectVersion);

    /// <summary>Checks whether a version has any visible files.</summary>
    /// <param name="projectId">The project or prefab identifier.</param>
    /// <param name="projectVersion">The version to inspect.</param>
    /// <returns><see langword="true"/> if at least one file is visible.</returns>
    Task<bool> HasFilesAsync(string projectId, string projectVersion);

    /// <summary>
    /// Get all the files with a matching extension
    /// </summary>
    /// <param name="projectId"></param>
    /// <param name="projectVersion"></param>
    /// <param name="fileExtension"></param>
    /// <returns></returns>
    IAsyncEnumerable<ProjectDataFile> GetFilesOfTypeAsync(string projectId, string projectVersion, string fileExtension);

    /// <summary>
    /// Get a file by name for a given version of project
    /// </summary>
    /// <param name="projectId"></param>
    /// <param name="projectVersion"></param>
    /// <param name="fileName"></param>
    /// <returns></returns>
    Task<ProjectDataFile> GetFileAsync(string projectId, string projectVersion, string fileName); 

    /// <summary>
    /// Add a new file to a given version of project
    /// </summary>
    /// <param name="dataFile"></param>
    /// <returns></returns>
    Task AddOrUpdateFileAsync(string projectId, string projectVersion, ProjectDataFile dataFile);

    /// <summary>Uploads a clone payload to GridFS with metadata that keeps it hidden from version reads.</summary>
    /// <param name="projectId">The destination project or prefab identifier.</param>
    /// <param name="projectVersion">The destination version.</param>
    /// <param name="dataFile">The source payload and file metadata to stage.</param>
    /// <param name="cloneOperationId">The durable identity shared by retries of this clone.</param>
    /// <param name="ownerToken">The lease token for the current attempt.</param>
    Task StageCloneFileAsync(string projectId, string projectVersion, ProjectDataFile dataFile, string cloneOperationId, string ownerToken);

    /// <summary>Makes a completed staged upload visible to the destination version by updating its metadata.</summary>
    /// <remarks>The caller must verify its clone lease before promotion. A retry accepts an identical file already promoted by the same clone.</remarks>
    /// <param name="projectId">The destination project or prefab identifier.</param>
    /// <param name="projectVersion">The destination version.</param>
    /// <param name="fileName">The name of the staged file.</param>
    /// <param name="cloneOperationId">The durable identity of the clone.</param>
    /// <param name="ownerToken">The lease token that was used to stage the upload.</param>
    /// <exception cref="System.InvalidOperationException">The staged upload is missing or a conflicting file exists.</exception>
    Task PromoteCloneFileAsync(string projectId, string projectVersion, string fileName, string cloneOperationId, string ownerToken);

    /// <summary>Removes pending uploads and their chunks for the specified clone, including abandoned attempts.</summary>
    /// <remarks>Only files still marked as staged are eligible for removal.</remarks>
    /// <param name="cloneOperationId">The durable identity of the clone whose pending uploads should be removed.</param>
    Task DeleteStagedCloneFilesAsync(string cloneOperationId);

    /// <summary>
    /// Delete an existing file from a given version of project
    /// </summary>
    /// <param name="projectId"></param>
    /// <param name="projectVersion"></param>
    /// <param name="fileName"></param>
    /// <returns></returns>
    Task DeleteFileAsync(string projectId, string projectVersion, string fileName);
  
}
