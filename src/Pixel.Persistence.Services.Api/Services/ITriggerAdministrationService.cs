using Pixel.Persistence.Core.Request;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Api.Services;

/// <summary>Outcomes returned by trigger administration operations, independent of HTTP response types.</summary>
public enum TriggerAdministrationOutcome
{
    Applied,
    TemplateNotFound,
    TriggerNotFound,
    DuplicateTrigger,
    InvalidCronExpression,
    RevisionConflict,
    InvalidRequest
}

/// <summary>Describes the application outcome of a trigger administration operation.</summary>
/// <param name="Outcome">The operation result used by the API to select its response status.</param>
/// <param name="Message">The explanatory text used in the existing API response body, when applicable.</param>
public sealed record TriggerAdministrationResult(TriggerAdministrationOutcome Outcome, string Message = null);

/// <summary>Validates and persists template trigger changes, then requests immediate Quartz reconciliation.</summary>
public interface ITriggerAdministrationService
{
    /// <summary>Adds a trigger if its template exists and its name and cron expression are valid.</summary>
    /// <param name="request">The template identifier and trigger to add.</param>
    /// <returns>Applied, template-not-found, duplicate, invalid-cron, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> AddTriggerAsync(AddTriggerRequest request);

    /// <summary>Replaces a matching trigger with a valid updated definition.</summary>
    /// <param name="request">The template identifier, original trigger, and updated trigger.</param>
    /// <returns>Applied, template-not-found, trigger-not-found, duplicate, invalid-cron, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> EditTriggerAsync(UpdateTriggerRequest request);

    /// <summary>Removes a named trigger from a template.</summary>
    /// <param name="templateId">The identifier of the template that owns the trigger.</param>
    /// <param name="triggerName">The name of the trigger to remove.</param>
    /// <returns>Applied, template-not-found, trigger-not-found, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> DeleteTriggerAsync(string templateId, string triggerName);

    /// <summary>Disables every trigger on a named template.</summary>
    /// <param name="templateName">The name of the template to pause.</param>
    /// <returns>Applied, template-not-found, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> PauseTemplateAsync(string templateName);

    /// <summary>Enables every trigger on a named template.</summary>
    /// <param name="templateName">The name of the template to resume.</param>
    /// <returns>Applied, template-not-found, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> ResumeTemplateAsync(string templateName);

    /// <summary>Disables one named trigger on a named template.</summary>
    /// <param name="templateName">The name of the template that owns the trigger.</param>
    /// <param name="triggerName">The name of the trigger to pause.</param>
    /// <returns>Applied, template-not-found, trigger-not-found, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> PauseTriggerAsync(string templateName, string triggerName);

    /// <summary>Enables one named trigger on a named template.</summary>
    /// <param name="templateName">The name of the template that owns the trigger.</param>
    /// <param name="triggerName">The name of the trigger to resume.</param>
    /// <returns>Applied, template-not-found, trigger-not-found, invalid-request, or revision-conflict outcome.</returns>
    Task<TriggerAdministrationResult> ResumeTriggerAsync(string templateName, string triggerName);
}
