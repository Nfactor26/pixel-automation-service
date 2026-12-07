using Dawn;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Respository.Extensions;
using Pixel.Persistence.Respository.Interfaces;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository
{
    public class ProjectsRepository : IProjectsRepository
    {
        private readonly ILogger logger;
        private readonly IMongoCollection<AutomationProject> projectsCollection;
        private static readonly InsertOneOptions InsertOneOptions = new InsertOneOptions();      

        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="logger"></param>
        /// <param name="dbSettings"></param>
        public ProjectsRepository(ILogger<ProjectsRepository> logger, IMongoDbSettings dbSettings, IMongoDatabase database)
        {
            Guard.Argument(dbSettings, nameof(dbSettings)).NotNull();
            this.logger = Guard.Argument(logger, nameof(logger)).NotNull().Value;
            projectsCollection = database.GetCollection<AutomationProject>(dbSettings.AutomationProjectCollectionName);
        }

        /// <inheritdoc/>   
        public async Task<AutomationProject> FindByIdAsync(string projectId, CancellationToken cancellationToken)
        {
            return await projectsCollection.FindFirstOrDefaultAsync(x => x.ProjectId.Equals(projectId), cancellationToken);
        }

        /// <inheritdoc/>  
        public async Task<AutomationProject> FindByNameAsync(string name, CancellationToken cancellationToken)
        {
            return await projectsCollection.FindFirstOrDefaultAsync(x => x.Name.Equals(name), cancellationToken);
        }

        /// <inheritdoc/>  
        public async Task<IEnumerable<AutomationProject>> FindAllAsync(CancellationToken cancellationToken)
        {
            var projects = await projectsCollection.FindAsync(Builders<AutomationProject>.Filter.Empty, 
                null, cancellationToken);
            return projects.ToList();
        }

        /// <inheritdoc/>  
        public async Task AddProjectAsync(AutomationProject automationProject, CancellationToken cancellationToken)
        {
            Guard.Argument(automationProject).NotNull();
            var exists = (await FindByIdAsync(automationProject.ProjectId, cancellationToken)) != null;
            if(exists)
            {
                throw new InvalidOperationException($"Project with Id : {automationProject.Id} already exists");
            }
            await projectsCollection.InsertOneAsync(automationProject, InsertOneOptions, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Automation project {0} was added.", automationProject);
        }
               

        /// <inheritdoc/>  
        public async Task UpdateProjectVersionAsync(string projectId, VersionInfo projectVersion, CancellationToken cancellationToken)
        {
            var filter = Builders<AutomationProject>.Filter.Eq(x => x.ProjectId, projectId)
                             & Builders<AutomationProject>.Filter.ElemMatch(x => x.AvailableVersions, Builders<VersionInfo>.Filter.Eq(x => x.Version, projectVersion.Version));
            var projectVersions = (await this.projectsCollection.FindAsync<List<VersionInfo>>(filter, new FindOptions<AutomationProject, List<VersionInfo>>()
            {
                Projection = Builders<AutomationProject>.Projection.Expression(u => u.AvailableVersions)
            }))
            .ToList().FirstOrDefault();

            if (projectVersions?.Contains(projectVersion) ?? false)
            {
                if (!projectVersion.IsActive && projectVersion.PublishedOn is null)
                {
                    projectVersion.PublishedOn = DateTime.UtcNow;
                }
                var update = Builders<AutomationProject>.Update.Set(x => x.AvailableVersions.FirstMatchingElement(), projectVersion);
                await this.projectsCollection.UpdateOneAsync(filter, update);
                logger.LogInformation("Project version {0} was updated for project : {1}", projectVersion, projectId);
                return;
            }
            throw new InvalidOperationException($"Version {projectVersion} doesn't exist on project {projectId}");
        }
    }
}

