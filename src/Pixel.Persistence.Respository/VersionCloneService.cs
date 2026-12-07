using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository;

/// <summary>Identifies the artifact collections involved in a version clone.</summary>
internal enum VersionCloneKind
{
    Project,
    Prefab
}

/// <summary>Identifies a clone operation and the attempt that currently owns its lease.</summary>
/// <param name="OperationId">The durable operation key for this destination version.</param>
/// <param name="OwnerToken">The token issued to the current attempt.</param>
internal sealed record VersionCloneLease(string OperationId, string OwnerToken);

/// <summary>
/// Coordinates a version clone from the initial claim through artifact copying and publication.
/// </summary>
public sealed class VersionCloneService : IVersionCloneService
{
    private const string OperationsCollectionName = "VersionCloneOperations";
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(30);

    private readonly IMongoDatabase database;
    private readonly IMongoDbSettings settings;
    private readonly IMongoCollection<BsonDocument> operations;
    private readonly IMongoCollection<AutomationProject> projects;
    private readonly IMongoCollection<PrefabProject> prefabs;
    private readonly IProjectFilesRepository projectFilesRepository;
    private readonly IPrefabFilesRepository prefabFilesRepository;
    private readonly ITestFixtureRepository fixturesRepository;
    private readonly ITestCaseRepository testCaseRepository;
    private readonly ITestDataRepository testDataRepository;
    private readonly ILogger logger;

    public VersionCloneService(
        IMongoDatabase database,
        IMongoDbSettings settings,
        ILogger<VersionCloneService> logger,
        IProjectFilesRepository projectFilesRepository,
        IPrefabFilesRepository prefabFilesRepository,
        ITestFixtureRepository fixturesRepository,
        ITestCaseRepository testCaseRepository,
        ITestDataRepository testDataRepository)
    {
        this.database = database;
        this.settings = settings;
        this.logger = logger;
        operations = database.GetCollection<BsonDocument>(OperationsCollectionName);
        projects = database.GetCollection<AutomationProject>(settings.AutomationProjectCollectionName);
        prefabs = database.GetCollection<PrefabProject>(settings.PrefabProjectsCollectionName);
        this.projectFilesRepository = projectFilesRepository;
        this.prefabFilesRepository = prefabFilesRepository;
        this.fixturesRepository = fixturesRepository;
        this.testCaseRepository = testCaseRepository;
        this.testDataRepository = testDataRepository;
    }

    /// <inheritdoc />
    public async Task CloneProjectVersionAsync(string projectId, VersionInfo newVersion, VersionInfo cloneFrom, CancellationToken cancellationToken)
    {
        var parentFilter = Builders<AutomationProject>.Filter.Eq(x => x.ProjectId, projectId);
        var destinationFilter = Builders<AutomationProject>.Filter.ElemMatch(
            x => x.AvailableVersions,
            Builders<VersionInfo>.Filter.Eq(x => x.Version, newVersion.Version));
        var project = await projects.Find(parentFilter).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"The project '{projectId}' was not found.");
        if (project.AvailableVersions.Contains(newVersion))
            throw new InvalidOperationException($"Version {newVersion} already exists for project {projectId}");

        await ExecuteCloneAsync(
            VersionCloneKind.Project,
            projectId,
            newVersion,
            cloneFrom,
            projectFilesRepository,
            async token =>
            {
                var update = Builders<AutomationProject>.Update.Push(x => x.AvailableVersions, newVersion);
                var result = await projects.UpdateOneAsync(parentFilter & !destinationFilter, update, cancellationToken: token);
                if (result.MatchedCount != 1)
                    throw new InvalidOperationException($"Could not publish version {newVersion} for project {projectId}.");
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task ClonePrefabVersionAsync(string prefabId, VersionInfo newVersion, VersionInfo cloneFrom, CancellationToken cancellationToken)
    {
        var parentFilter = Builders<PrefabProject>.Filter.Eq(x => x.ProjectId, prefabId) &
                           Builders<PrefabProject>.Filter.Ne(x => x.IsDeleted, true);
        var destinationFilter = Builders<PrefabProject>.Filter.ElemMatch(
            x => x.AvailableVersions,
            Builders<VersionInfo>.Filter.Eq(x => x.Version, newVersion.Version));
        var prefab = await prefabs.Find(parentFilter).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"The prefab '{prefabId}' was not found.");
        if (prefab.AvailableVersions.Contains(newVersion))
            throw new InvalidOperationException($"Version {newVersion} already exists for prefab {prefabId}");

        await ExecuteCloneAsync(
            VersionCloneKind.Prefab,
            prefabId,
            newVersion,
            cloneFrom,
            prefabFilesRepository,
            async token =>
            {
                var update = Builders<PrefabProject>.Update.Push(x => x.AvailableVersions, newVersion)
                    .Set(x => x.LastUpdated, DateTime.UtcNow)
                    .Inc(x => x.Revision, 1);
                var result = await prefabs.UpdateOneAsync(parentFilter & !destinationFilter, update, cancellationToken: token);
                if (result.MatchedCount != 1)
                    throw new InvalidOperationException($"Could not publish version {newVersion} for prefab {prefabId}.");
            },
            cancellationToken);
    }

    private async Task ExecuteCloneAsync(
        VersionCloneKind kind,
        string ownerId,
        VersionInfo newVersion,
        VersionInfo cloneFrom,
        IFilesRepository filesRepository,
        Func<CancellationToken, Task> publishVersion,
        CancellationToken cancellationToken)
    {
        var lease = await BeginAsync(kind, ownerId, cloneFrom, newVersion, filesRepository, cancellationToken);
        var published = false;
        try
        {
            await CloneReferencesAndFilesAsync(lease, kind, ownerId, cloneFrom, newVersion, filesRepository, cancellationToken);
            if (kind == VersionCloneKind.Project)
            {
                await CloneProjectChildrenAsync(ownerId, newVersion, cloneFrom, cancellationToken);
            }
            await RenewAsync(lease, cancellationToken);
            await publishVersion(cancellationToken);
            published = true;
            await CompleteAsync(lease);
        }
        finally
        {
            if (!published)
                await ReleaseAsync(lease);
        }
    }

    private async Task CloneProjectChildrenAsync(string projectId, VersionInfo newVersion, VersionInfo cloneFrom, CancellationToken cancellationToken)
    {
        var laterThan = DateTime.MinValue.ToUniversalTime();
        var fixtures = await fixturesRepository.GetFixturesAsync(projectId, cloneFrom.ToString(), laterThan, cancellationToken);
        foreach (var fixture in fixtures)
            fixture.Id = CreateClonedDocumentId("fixture", projectId, cloneFrom, newVersion, fixture.Id);
        await fixturesRepository.AddFixturesAsync(projectId, newVersion.ToString(), fixtures, cancellationToken);

        var tests = await testCaseRepository.GetTestCasesAsync(projectId, cloneFrom.ToString(), laterThan, cancellationToken);
        foreach (var test in tests)
            test.Id = CreateClonedDocumentId("test", projectId, cloneFrom, newVersion, test.Id);
        await testCaseRepository.AddTestCasesAsync(projectId, newVersion.ToString(), tests, cancellationToken);

        var dataSources = await testDataRepository.GetDataSourcesAsync(projectId, cloneFrom.ToString(), laterThan, cancellationToken);
        foreach (var dataSource in dataSources)
            dataSource.Id = CreateClonedDocumentId("dataSource", projectId, cloneFrom, newVersion, dataSource.Id);
        await testDataRepository.AddDataSourcesAsync(projectId, newVersion.ToString(), dataSources, cancellationToken);
    }

    /// <summary>Claims an empty destination or resumes the same incomplete clone after its lease is released or expires.</summary>
    /// <param name="kind">The type of project being cloned.</param>
    /// <param name="ownerId">The project or prefab identifier shared by both versions.</param>
    /// <param name="sourceVersion">The source version.</param>
    /// <param name="destinationVersion">The requested version and its settings.</param>
    /// <param name="filesRepository">The file store to inspect for existing destination data.</param>
    /// <param name="cancellationToken">Cancels MongoDB queries and writes.</param>
    /// <returns>The lease that must be verified before each promotion and before publishing the version.</returns>
    private async Task<VersionCloneLease> BeginAsync(
        VersionCloneKind kind,
        string ownerId,
        VersionInfo sourceVersion,
        VersionInfo destinationVersion,
        IFilesRepository filesRepository,
        CancellationToken cancellationToken)
    {
        var operationId = $"{kind}:{ownerId}:{destinationVersion.Version}";
        var filter = Builders<BsonDocument>.Filter.Eq("_id", operationId);
        var existing = await operations.Find(filter).FirstOrDefaultAsync(cancellationToken);

        if (existing == null)
        {
            await EnsureDestinationIsEmptyAsync(kind, ownerId, destinationVersion.ToString(), filesRepository, cancellationToken);
            var ownerToken = Guid.NewGuid().ToString("N");
            var operation = new BsonDocument
            {
                { "_id", operationId },
                { "kind", kind.ToString() },
                { "ownerId", ownerId },
                { "sourceVersion", sourceVersion.ToString() },
                { "destinationVersion", destinationVersion.ToString() },
                { "versionInfo", destinationVersion.ToBsonDocument() },
                { "state", "InProgress" },
                { "ownerToken", ownerToken },
                { "leaseUntil", DateTime.UtcNow.Add(LeaseDuration) }
            };

            try
            {
                await operations.InsertOneAsync(operation, cancellationToken: cancellationToken);
                return new VersionCloneLease(operationId, ownerToken);
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                existing = await operations.Find(filter).FirstOrDefaultAsync(cancellationToken);
                if (existing == null)
                {
                    throw;
                }
            }
        }

        ValidateOperation(existing, kind, ownerId, sourceVersion, destinationVersion);
        if (existing["state"].AsString == "Completed")
        {
            throw new InvalidOperationException($"Version clone {operationId} has already completed.");
        }

        var currentLease = existing["leaseUntil"].ToUniversalTime();
        if (currentLease > DateTime.UtcNow)
        {
            throw new InvalidOperationException($"Version clone {operationId} is already in progress.");
        }

        var newOwnerToken = Guid.NewGuid().ToString("N");
        var reclaimFilter = filter
            & Builders<BsonDocument>.Filter.Eq("state", "InProgress")
            & Builders<BsonDocument>.Filter.Eq("ownerToken", existing["ownerToken"])
            & Builders<BsonDocument>.Filter.Eq("leaseUntil", existing["leaseUntil"]);
        var reclaim = Builders<BsonDocument>.Update
            .Set("ownerToken", newOwnerToken)
            .Set("leaseUntil", DateTime.UtcNow.Add(LeaseDuration));
        var claimed = await operations.FindOneAndUpdateAsync(
            reclaimFilter,
            reclaim,
            new FindOneAndUpdateOptions<BsonDocument> { ReturnDocument = ReturnDocument.After },
            cancellationToken);
        if (claimed == null)
        {
            throw new InvalidOperationException($"Version clone {operationId} is already in progress.");
        }

        return new VersionCloneLease(operationId, newOwnerToken);
    }

    /// <summary>Copies the version references and eligible files, skipping DLL and PDB files.</summary>
    /// <remarks>The caller publishes the destination version after this copy and any project-specific copies finish.</remarks>
    /// <param name="lease">The lease for the clone attempt.</param>
    /// <param name="kind">The type of project being cloned.</param>
    /// <param name="ownerId">The project or prefab that owns both versions.</param>
    /// <param name="sourceVersion">The version from which artifacts are read.</param>
    /// <param name="destinationVersion">The version to which artifacts are copied.</param>
    /// <param name="filesRepository">The file store for this project type.</param>
    /// <param name="cancellationToken">Cancels reference and lease operations.</param>
    private async Task CloneReferencesAndFilesAsync(
        VersionCloneLease lease,
        VersionCloneKind kind,
        string ownerId,
        VersionInfo sourceVersion,
        VersionInfo destinationVersion,
        IFilesRepository filesRepository,
        CancellationToken cancellationToken)
    {
        await RenewAsync(lease, cancellationToken);
        await CloneReferencesAsync(kind, ownerId, sourceVersion, destinationVersion, cancellationToken);

        var expectedFiles = (await filesRepository.GetFileMetadataAsync(ownerId, sourceVersion.ToString()))
            .Where(file => !System.IO.Path.GetExtension(file.FileName).Equals(".dll", StringComparison.Ordinal) &&
                           !System.IO.Path.GetExtension(file.FileName).Equals(".pdb", StringComparison.Ordinal))
            .GroupBy(file => file.FileName, StringComparer.Ordinal)
            .Select(group => group.Last())
            .ToList();
        var destinationFiles = await filesRepository.GetFileMetadataAsync(ownerId, destinationVersion.ToString());
        EnsureFileSetMatches(expectedFiles, destinationFiles, ownerId, destinationVersion.ToString(), allowMissing: true);

        await foreach (var file in filesRepository.GetCloneFilesAsync(ownerId, sourceVersion.ToString()))
        {
            var extension = System.IO.Path.GetExtension(file.FileName);
            if (extension.Equals(".dll", StringComparison.Ordinal) || extension.Equals(".pdb", StringComparison.Ordinal))
            {
                continue;
            }

            await RenewAsync(lease, cancellationToken);
            await filesRepository.StageCloneFileAsync(ownerId, destinationVersion.ToString(), file, lease.OperationId, lease.OwnerToken);
            // An upload that finishes after the lease expires stays invisible to version downloads.
            file.Bytes = Array.Empty<byte>();
            await RenewAsync(lease, cancellationToken);
            await filesRepository.PromoteCloneFileAsync(ownerId, destinationVersion.ToString(), file.FileName, lease.OperationId, lease.OwnerToken);
        }

        await RenewAsync(lease, cancellationToken);
        await filesRepository.DeleteStagedCloneFilesAsync(lease.OperationId);
        EnsureFileSetMatches(expectedFiles, await filesRepository.GetFileMetadataAsync(ownerId, destinationVersion.ToString()),
            ownerId, destinationVersion.ToString(), allowMissing: false);
    }

    /// <summary>Extends the lease when the attempt is still its current, unexpired owner.</summary>
    /// <param name="lease">The lease to verify and extend.</param>
    /// <param name="cancellationToken">Cancels the MongoDB update.</param>
    /// <exception cref="InvalidOperationException">The lease expired or was reclaimed.</exception>
    private async Task RenewAsync(VersionCloneLease lease, CancellationToken cancellationToken)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("_id", lease.OperationId) &
                     Builders<BsonDocument>.Filter.Eq("ownerToken", lease.OwnerToken) &
                     Builders<BsonDocument>.Filter.Eq("state", "InProgress") &
                     Builders<BsonDocument>.Filter.Gt("leaseUntil", DateTime.UtcNow);
        var update = Builders<BsonDocument>.Update.Set("leaseUntil", DateTime.UtcNow.Add(LeaseDuration));
        var result = await operations.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        if (result.MatchedCount != 1)
        {
            throw new InvalidOperationException($"The lease for version clone {lease.OperationId} was lost.");
        }
    }

    /// <summary>Releases the attempt's lease so the same clone can retry using artifacts already copied.</summary>
    /// <param name="lease">The failed attempt's lease.</param>
    private async Task ReleaseAsync(VersionCloneLease lease)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("_id", lease.OperationId) &
                     Builders<BsonDocument>.Filter.Eq("ownerToken", lease.OwnerToken);
        try
        {
            await operations.UpdateOneAsync(filter, Builders<BsonDocument>.Update.Set("leaseUntil", DateTime.UnixEpoch));
        }
        catch (MongoException ex)
        {
            logger.LogWarning(ex, "Could not release clone {OperationId}. It can be reclaimed after its lease expires.", lease.OperationId);
        }
    }

    /// <summary>Records completion after the destination version has been published.</summary>
    /// <remarks>A journal update failure is logged. The saved parent version is the publication record.</remarks>
    /// <param name="lease">The successful attempt's lease.</param>
    private async Task CompleteAsync(VersionCloneLease lease)
    {
        var filter = Builders<BsonDocument>.Filter.Eq("_id", lease.OperationId) &
                     Builders<BsonDocument>.Filter.Eq("ownerToken", lease.OwnerToken);
        var update = Builders<BsonDocument>.Update
            .Set("state", "Completed")
            .Set("leaseUntil", DateTime.UnixEpoch);
        try
        {
            var result = await operations.UpdateOneAsync(filter, update);
            if (result.MatchedCount != 1)
            {
                logger.LogWarning("Version clone {OperationId} was published after its lease changed.", lease.OperationId);
            }
        }
        catch (MongoException ex)
        {
            logger.LogWarning(ex, "Version clone {OperationId} was published but its operation record could not be updated.", lease.OperationId);
        }
    }

    /// <summary>Derives a stable MongoDB document ID so retries can recognize the same copied record.</summary>
    /// <param name="documentKind">The type of record being copied.</param>
    /// <param name="ownerId">The project or prefab that owns the destination.</param>
    /// <param name="sourceVersion">The version being copied.</param>
    /// <param name="destinationVersion">The version receiving the copy.</param>
    /// <param name="sourceDocumentId">The persisted MongoDB ID of the source record.</param>
    /// <returns>The cloned record's ObjectId as a string.</returns>
    private static string CreateClonedDocumentId(
        string documentKind,
        string ownerId,
        VersionInfo sourceVersion,
        VersionInfo destinationVersion,
        string sourceDocumentId)
    {
        var identity = $"{documentKind}|{ownerId}|{sourceVersion}|{destinationVersion}|{sourceDocumentId}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(identity));
        return new ObjectId(hash.Take(12).ToArray()).ToString();
    }

    private async Task CloneReferencesAsync(
        VersionCloneKind kind,
        string ownerId,
        VersionInfo sourceVersion,
        VersionInfo destinationVersion,
        CancellationToken cancellationToken)
    {
        var referencesCollection = database.GetCollection<ProjectReferences>(settings.ProjectReferencesCollectionName);
        var filterBuilder = Builders<ProjectReferences>.Filter;
        var sourceFilter = filterBuilder.Eq(x => x.ProjectId, ownerId) &
                           filterBuilder.Eq(x => x.ProjectVersion, sourceVersion.ToString());
        var sourceReferences = await referencesCollection.Find(sourceFilter).FirstOrDefaultAsync(cancellationToken)
            ?? throw new InvalidOperationException($"No references exist for {kind} {ownerId} version {sourceVersion}.");

        sourceReferences.Id = CreateClonedDocumentId("references", ownerId, sourceVersion, destinationVersion, sourceReferences.Id);
        sourceReferences.ProjectId = ownerId;
        sourceReferences.ProjectVersion = destinationVersion.ToString();

        var destinationFilter = filterBuilder.Eq(x => x.ProjectId, ownerId) &
                                filterBuilder.Eq(x => x.ProjectVersion, destinationVersion.ToString());
        var destinationReferences = await referencesCollection.Find(destinationFilter).ToListAsync(cancellationToken);
        if (destinationReferences.Count == 1)
        {
            if (destinationReferences[0].Id == sourceReferences.Id && EquivalentExceptId(destinationReferences[0], sourceReferences))
            {
                return;
            }
            throw new InvalidOperationException($"Different references already exist for {kind} {ownerId} version {destinationVersion}.");
        }
        if (destinationReferences.Count > 1)
        {
            throw new InvalidOperationException($"Multiple references already exist for {kind} {ownerId} version {destinationVersion}.");
        }

        await referencesCollection.InsertOneAsync(sourceReferences, cancellationToken: cancellationToken);
    }

    private async Task EnsureDestinationIsEmptyAsync(
        VersionCloneKind kind,
        string ownerId,
        string destinationVersion,
        IFilesRepository filesRepository,
        CancellationToken cancellationToken)
    {
        var references = database.GetCollection<ProjectReferences>(settings.ProjectReferencesCollectionName);
        var referenceFilter = Builders<ProjectReferences>.Filter.Eq(x => x.ProjectId, ownerId) &
                              Builders<ProjectReferences>.Filter.Eq(x => x.ProjectVersion, destinationVersion);
        await EnsureNoDocumentsAsync(references, referenceFilter, kind, ownerId, destinationVersion, cancellationToken);

        if (kind == VersionCloneKind.Project)
        {
            var fixtures = database.GetCollection<TestFixture>(settings.FixturesCollectionName);
            var fixturesFilter = Builders<TestFixture>.Filter.Eq(x => x.ProjectId, ownerId) &
                                 Builders<TestFixture>.Filter.Eq(x => x.ProjectVersion, destinationVersion);
            await EnsureNoDocumentsAsync(fixtures, fixturesFilter, kind, ownerId, destinationVersion, cancellationToken);

            var tests = database.GetCollection<TestCase>(settings.TestsCollectionName);
            var testsFilter = Builders<TestCase>.Filter.Eq(x => x.ProjectId, ownerId) &
                              Builders<TestCase>.Filter.Eq(x => x.ProjectVersion, destinationVersion);
            await EnsureNoDocumentsAsync(tests, testsFilter, kind, ownerId, destinationVersion, cancellationToken);

            var dataSources = database.GetCollection<TestDataSource>(settings.TestDataCollectionName);
            var dataSourcesFilter = Builders<TestDataSource>.Filter.Eq(x => x.ProjectId, ownerId) &
                                   Builders<TestDataSource>.Filter.Eq(x => x.ProjectVersion, destinationVersion);
            await EnsureNoDocumentsAsync(dataSources, dataSourcesFilter, kind, ownerId, destinationVersion, cancellationToken);
        }

        if ((await filesRepository.GetFileMetadataAsync(ownerId, destinationVersion)).Count > 0)
        {
            throw new InvalidOperationException($"Files already exist for {kind} {ownerId} version {destinationVersion}.");
        }
    }

    private static async Task EnsureNoDocumentsAsync<TDocument>(
        IMongoCollection<TDocument> collection,
        FilterDefinition<TDocument> filter,
        VersionCloneKind kind,
        string ownerId,
        string destinationVersion,
        CancellationToken cancellationToken)
    {
        if (await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken) > 0)
        {
            throw new InvalidOperationException($"Destination data already exists for {kind} {ownerId} version {destinationVersion}.");
        }
    }

    private static void EnsureFileSetMatches(
        IReadOnlyCollection<FileCloneMetadata> expectedFiles,
        IReadOnlyCollection<FileCloneMetadata> actualFiles,
        string ownerId,
        string version,
        bool allowMissing)
    {
        if (actualFiles.Count > expectedFiles.Count || (!allowMissing && actualFiles.Count != expectedFiles.Count))
        {
            throw new InvalidOperationException($"Destination files do not match the clone source for {ownerId} version {version}.");
        }

        var expectedByName = expectedFiles.ToDictionary(file => file.FileName, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var actual in actualFiles)
        {
            if (!seen.Add(actual.FileName) || !expectedByName.TryGetValue(actual.FileName, out var expected) ||
                expected.FilePath != actual.FilePath || expected.Tag != actual.Tag)
            {
                throw new InvalidOperationException($"A different destination file exists for {ownerId}/{version}/{actual.FileName}.");
            }
        }
    }

    private static bool EquivalentExceptId<TDocument>(TDocument left, TDocument right) where TDocument : Document
    {
        var leftDocument = left.ToBsonDocument();
        var rightDocument = right.ToBsonDocument();
        leftDocument.Remove("_id");
        rightDocument.Remove("_id");
        return leftDocument.Equals(rightDocument);
    }

    private static void ValidateOperation(
        BsonDocument operation,
        VersionCloneKind kind,
        string ownerId,
        VersionInfo sourceVersion,
        VersionInfo destinationVersion)
    {
        var expectedNewVersion = destinationVersion.ToBsonDocument();
        if (operation["kind"].AsString != kind.ToString() ||
            operation["ownerId"].AsString != ownerId ||
            operation["sourceVersion"].AsString != sourceVersion.ToString() ||
            operation["destinationVersion"].AsString != destinationVersion.ToString() ||
            !operation["versionInfo"].AsBsonDocument.Equals(expectedNewVersion))
        {
            throw new InvalidOperationException($"A different clone operation already owns destination {kind} {ownerId}/{destinationVersion}.");
        }
    }
}

/// <summary>Resumes clone batches by inserting missing records and verifying previously written copies.</summary>
internal static class VersionCloneBatchWriter
{
    /// <summary>Ensures the destination matches the expected batch without replacing existing records.</summary>
    /// <typeparam name="TDocument">The persisted record type.</typeparam>
    /// <param name="collection">The collection that stores records of this type.</param>
    /// <param name="documents">The expected records with stable clone IDs and destination version fields.</param>
    /// <param name="destinationFilter">The filter that selects the entire destination batch.</param>
    /// <param name="cancellationToken">Cancels MongoDB queries and inserts.</param>
    public static async Task InsertOrVerifyAsync<TDocument>(
        IMongoCollection<TDocument> collection,
        IEnumerable<TDocument> documents,
        FilterDefinition<TDocument> destinationFilter,
        CancellationToken cancellationToken)
        where TDocument : Document
    {
        var expected = documents.ToList();
        var duplicateIds = expected.GroupBy(document => document.Id).Any(group => group.Count() > 1);
        if (duplicateIds)
        {
            throw new InvalidOperationException("The clone source contains duplicate document identities.");
        }

        var existing = await collection.Find(destinationFilter).ToListAsync(cancellationToken);
        ValidateSubset(existing, expected);
        var existingIds = existing.Select(document => document.Id).ToHashSet(StringComparer.Ordinal);
        var missing = expected.Where(document => !existingIds.Contains(document.Id)).ToList();
        if (missing.Count > 0)
        {
            try
            {
                await collection.InsertManyAsync(missing, new InsertManyOptions { IsOrdered = false }, cancellationToken);
            }
            catch (MongoBulkWriteException<TDocument> ex) when (ex.WriteConcernError == null
                && ex.WriteErrors.All(error => error.Category == ServerErrorCategory.DuplicateKey))
            {
                // A retry or concurrent clone may have inserted deterministic _id values already.
                // Re-read below; any missing or changed document still fails validation.
            }
        }

        existing = await collection.Find(destinationFilter).ToListAsync(cancellationToken);
        ValidateExactSet(existing, expected);
    }

    private static void ValidateExactSet<TDocument>(IReadOnlyCollection<TDocument> actual, IReadOnlyCollection<TDocument> expected)
        where TDocument : Document
    {
        ValidateSubset(actual, expected);
        if (actual.Count != expected.Count)
        {
            throw new InvalidOperationException("Not all records for this version clone were copied.");
        }
    }

    private static void ValidateSubset<TDocument>(IReadOnlyCollection<TDocument> actual, IReadOnlyCollection<TDocument> expected)
        where TDocument : Document
    {
        if (actual.Count > expected.Count)
        {
            throw new InvalidOperationException("Destination contains records not owned by this version clone.");
        }

        var expectedById = expected.ToDictionary(document => document.Id, StringComparer.Ordinal);
        foreach (var document in actual)
        {
            if (!expectedById.TryGetValue(document.Id, out var expectedDocument) ||
                !EquivalentExceptId(document, expectedDocument))
            {
                throw new InvalidOperationException("Destination contains conflicting records for this version clone.");
            }
        }

    }

    private static bool EquivalentExceptId<TDocument>(TDocument left, TDocument right) where TDocument : Document
    {
        var leftDocument = left.ToBsonDocument();
        var rightDocument = right.ToBsonDocument();
        leftDocument.Remove("_id");
        rightDocument.Remove("_id");
        return leftDocument.Equals(rightDocument);
    }
}
