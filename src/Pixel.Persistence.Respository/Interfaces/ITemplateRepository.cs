using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Core.Response;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Respository
{
    /// <summary>
    /// ITemplateRepository is used to manage <see cref="SessionTemplate"/> stored in database
    /// </summary>
    public interface ITemplateRepository
    {
        /// <summary>
        /// Get a <see cref="SessionTemplate"/> by Id
        /// </summary>
        /// <param name="id">Id of the SessionTemplate</param>
        /// <returns>SessionTemplate with matching Id</returns>
        Task<SessionTemplate> GetTemplateByIdAsync(string id);

        /// <summary>
        /// Get a <see cref="SessionTemplate"/> by Name
        /// </summary>
        /// <param name="name">Name of the SessionTemplate</param>
        /// <returns>SessionTemplate with matching Name</returns>
        Task<SessionTemplate> GetTemplateByNameAsync(string name);

        /// <summary>
        /// Get all templates matching request parameters
        /// </summary>
        /// <param name="queryParameter"></param>
        /// <returns></returns>
        Task<PagedList<SessionTemplate>> GetTemplatesAsync(GetTemplatesRequest queryParameter);

        /// <summary>
        /// Reads all stored templates, including their trigger settings.
        /// </summary>
        /// <param name="cancellationToken">Cancels the database query and result enumeration.</param>
        /// <returns>The stored templates used for listings or scheduler reconciliation.</returns>
        Task<IEnumerable<SessionTemplate>> GetAllTemplatesAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Add a new <see cref="SessionTemplate"/>
        /// </summary>
        /// <param name="template"></param>
        /// <returns></returns>
        Task CreateTemplateAsync(SessionTemplate template);

        /// <summary>
        /// Update the details of an existing <see cref="SessionTemplate"/>
        /// </summary>
        /// <param name="template"></param>
        /// <returns></returns>
        Task UpdateTemplateAsync(SessionTemplate template);

        /// <summary>
        /// Delete a <see cref="SessionTemplate"/> by Id
        /// </summary>
        /// <param name="id">Id of the SessionTemplate to be deleted</param>
        /// <returns></returns>
        Task<bool> TryDeleteTemplateAsync(string id);

        /// <summary>
        /// Saves the proposed trigger list and advances the template revision in one MongoDB update.
        /// </summary>
        /// <remarks>Use the revision from the template read before applying the requested add, edit, delete, or enablement change.</remarks>
        /// <param name="template">The template snapshot providing the identifier and expected revision.</param>
        /// <param name="triggers">The entire desired list after applying the requested change.</param>
        /// <returns><see langword="true"/> if saved, or <see langword="false"/> if the template was removed or its revision changed.</returns>
        Task<bool> TryReplaceTriggersAsync(SessionTemplate template, IReadOnlyList<SessionTrigger> triggers);

    }
}
