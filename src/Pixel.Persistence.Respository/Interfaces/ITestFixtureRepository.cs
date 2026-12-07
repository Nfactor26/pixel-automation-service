using Pixel.Persistence.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository.Interfaces;

public interface ITestFixtureRepository
{
    /// <summary>
    /// Get all test fixtures for a given project version which have been modified since specified datetime
    /// </summary>
    /// <param name="projectId">Identifier of the automation project</param>
    /// <param name="projectVersion">Version of the automation project</param>
    /// <returns></returns>
    Task<IEnumerable<TestFixture>> GetFixturesAsync(string projectId, string projectVersion, DateTime laterThan, CancellationToken cancellationToken);


    /// <summary>
    /// Get a test fixture given it's Id
    /// </summary>
    /// <param name="fixtureId"></param>
    /// <returns></returns>
    Task<TestFixture> FindByIdAsync(string projectId, string projectVersion, string fixtureId, CancellationToken cancellationToken);


    /// <summary>
    /// Get a test fixture given it's display name
    /// </summary>
    /// <param name="fixtureId"></param>
    /// <returns></returns>
    Task<TestFixture> FindByNameAsync(string projectId, string projectVersion, string name, CancellationToken cancellationToken);

    /// <summary>
    /// Add a new test fixture
    /// </summary>
    /// <param name="fixture"></param>
    /// <returns></returns>
    Task AddFixtureAsync(string projectId, string projectVersion, TestFixture fixture, CancellationToken cancellationToken);

    /// <summary>
    /// Copies a batch of fixtures into a destination project version.
    /// </summary>
    /// <remarks>Supplied fixtures carry stable clone IDs. Identical existing copies are reused, and the cloned references already contain fixture membership.</remarks>
    /// <param name="projectId">The project that owns the destination.</param>
    /// <param name="projectVersion">The destination version.</param>
    /// <param name="fixtures">The fixtures to copy. An empty batch is skipped.</param>
    /// <param name="cancellationToken">Cancels database operations.</param>
    Task AddFixturesAsync(string projectId, string projectVersion, IEnumerable<TestFixture> fixtures, CancellationToken cancellationToken);

    /// <summary>
    /// Update an existing test fixture
    /// </summary>
    /// <param name="fixtureId"></param>
    /// <param name="fixture"></param>
    /// <returns></returns>
    Task UpdateFixtureAsync(string projectId, string projectVersion, TestFixture fixture, CancellationToken cancellationToken);

    /// <summary>
    /// Delete an existing test fixture
    /// </summary>
    /// <param name="fixtureId"></param>
    /// <returns></returns>
    Task DeleteFixtureAsync(string projectId, string projectVersion, string fixtureId, CancellationToken cancellationToken);
}
