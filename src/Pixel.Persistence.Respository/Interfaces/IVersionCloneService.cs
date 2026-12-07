using Pixel.Persistence.Core.Models;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository.Interfaces;

/// <summary>Creates project and prefab versions by cloning their configured artifacts.</summary>
/// <remarks>Retry an interrupted clone with the same source and destination settings to resume copying. Conflicting destination data is rejected.</remarks>
public interface IVersionCloneService
{
    /// <summary>Copies a project version's references, files, fixtures, test cases, and data sources before publishing it.</summary>
    /// <param name="projectId">The project that owns both versions.</param>
    /// <param name="newVersion">The destination version and its settings.</param>
    /// <param name="cloneFrom">The source version.</param>
    /// <param name="cancellationToken">Cancels supported persistence operations.</param>
    Task CloneProjectVersionAsync(string projectId, VersionInfo newVersion, VersionInfo cloneFrom, CancellationToken cancellationToken);

    /// <summary>Copies a prefab version's references and eligible files before publishing it.</summary>
    /// <param name="prefabId">The prefab that owns both versions.</param>
    /// <param name="newVersion">The destination version and its settings.</param>
    /// <param name="cloneFrom">The source version.</param>
    /// <param name="cancellationToken">Cancels supported persistence operations.</param>
    Task ClonePrefabVersionAsync(string prefabId, VersionInfo newVersion, VersionInfo cloneFrom, CancellationToken cancellationToken);
}
