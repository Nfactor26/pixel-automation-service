using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Quartz;
using System.Linq;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Api.Services;

/// <summary>Owns trigger validation, revision-checked persistence, and immediate schedule reconciliation.</summary>
public sealed class TriggerAdministrationService : ITriggerAdministrationService
{
    private const string RevisionConflictMessage = "The template triggers changed. Reload the template and retry.";
    private readonly ITemplateRepository templates;
    private readonly QuartzJobBuilderService scheduling;

    /// <summary>Creates the trigger administration service.</summary>
    /// <param name="templates">Reads templates and conditionally saves their trigger lists by revision.</param>
    /// <param name="scheduling">Requests an immediate serialized reconciliation after a successful change.</param>
    public TriggerAdministrationService(ITemplateRepository templates, QuartzJobBuilderService scheduling)
    {
        this.templates = templates;
        this.scheduling = scheduling;
    }

    /// <inheritdoc />
    public async Task<TriggerAdministrationResult> AddTriggerAsync(AddTriggerRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.TemplateId) || request.Trigger == null)
            return Invalid("A template identifier and trigger are required.");
        if (string.IsNullOrWhiteSpace(request.Trigger.Name))
            return Invalid("A trigger name is required.");

        var template = await templates.GetTemplateByIdAsync(request.TemplateId);
        if (template == null)
            return MissingTemplateById(request.TemplateId);

        if (template.Triggers.Any(existing => existing.Name == request.Trigger.Name))
            return Duplicate("Trigger with same details already exists for template");
        if (!IsValid(request.Trigger))
            return InvalidCron();

        var triggers = template.Triggers.Append(request.Trigger).ToArray();
        return await SaveAsync(template, triggers);
    }

    /// <inheritdoc />
    public async Task<TriggerAdministrationResult> EditTriggerAsync(UpdateTriggerRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.TemplateId) || request.Original == null || request.Updated == null)
            return Invalid("A template identifier, original trigger, and updated trigger are required.");
        if (string.IsNullOrWhiteSpace(request.Original.Name) || string.IsNullOrWhiteSpace(request.Updated.Name))
            return Invalid("The original and updated trigger names are required.");

        var template = await templates.GetTemplateByIdAsync(request.TemplateId);
        if (template == null)
            return MissingTemplateById(request.TemplateId);

        var originalIndex = template.Triggers.FindIndex(trigger => trigger.Equals(request.Original));
        if (originalIndex < 0)
            return NotFound("No matching trigger was found to  update");

        if (template.Triggers.Where((_, index) => index != originalIndex).Any(trigger => trigger.Name == request.Updated.Name))
            return Duplicate("A trigger with the same name already exists for this template");
        if (!IsValid(request.Updated))
            return InvalidCron();

        var triggers = template.Triggers.ToArray();
        triggers[originalIndex] = request.Updated;
        return await SaveAsync(template, triggers);
    }

    /// <inheritdoc />
    public async Task<TriggerAdministrationResult> DeleteTriggerAsync(string templateId, string triggerName)
    {
        if (string.IsNullOrWhiteSpace(templateId) || string.IsNullOrWhiteSpace(triggerName))
            return Invalid("A template identifier and trigger name are required.");

        var template = await templates.GetTemplateByIdAsync(templateId);
        if (template == null)
            return MissingTemplateById(templateId);
        if (!template.Triggers.Any(trigger => trigger.Name == triggerName))
            return NotFound("No matching trigger was found to  delete");

        return await SaveAsync(template, template.Triggers.Where(trigger => trigger.Name != triggerName).ToArray());
    }

    /// <inheritdoc />
    public Task<TriggerAdministrationResult> PauseTemplateAsync(string templateName) => SetTriggerStateAsync(templateName, null, false);

    /// <inheritdoc />
    public Task<TriggerAdministrationResult> ResumeTemplateAsync(string templateName) => SetTriggerStateAsync(templateName, null, true);

    /// <inheritdoc />
    public Task<TriggerAdministrationResult> PauseTriggerAsync(string templateName, string triggerName) => SetNamedTriggerStateAsync(templateName, triggerName, false);

    /// <inheritdoc />
    public Task<TriggerAdministrationResult> ResumeTriggerAsync(string templateName, string triggerName) => SetNamedTriggerStateAsync(templateName, triggerName, true);

    private Task<TriggerAdministrationResult> SetNamedTriggerStateAsync(string templateName, string triggerName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(triggerName))
            return Task.FromResult(Invalid("A trigger name is required."));

        return SetTriggerStateAsync(templateName, triggerName, enabled);
    }

    private async Task<TriggerAdministrationResult> SaveAsync(SessionTemplate template, SessionTrigger[] triggers)
    {
        if (!await templates.TryReplaceTriggersAsync(template, triggers))
            return new TriggerAdministrationResult(TriggerAdministrationOutcome.RevisionConflict, RevisionConflictMessage);

        await scheduling.ReconcileAsync();
        return Applied();
    }

    private async Task<TriggerAdministrationResult> SetTriggerStateAsync(string templateName, string triggerName, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(templateName))
            return Invalid("A template name is required.");

        const int maxAttempts = 3;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var template = await templates.GetTemplateByNameAsync(templateName);
            if (template == null)
                return new TriggerAdministrationResult(TriggerAdministrationOutcome.TemplateNotFound, $"Template '{templateName}' was not found.");

            var matching = template.Triggers.Where(trigger => triggerName == null || trigger.Name == triggerName).ToArray();
            if (triggerName != null && matching.Length == 0)
                return new TriggerAdministrationResult(TriggerAdministrationOutcome.TriggerNotFound, $"Trigger '{triggerName}' was not found on template '{templateName}'.");

            if (matching.All(trigger => trigger.IsEnabled == enabled))
            {
                // The former controller reconciled even when the requested enabled state was already saved.
                await scheduling.ReconcileAsync();
                return Applied();
            }

            foreach (var trigger in matching)
                trigger.IsEnabled = enabled;

            if (await templates.TryReplaceTriggersAsync(template, template.Triggers))
            {
                await scheduling.ReconcileAsync();
                return Applied();
            }
        }

        return new TriggerAdministrationResult(
            TriggerAdministrationOutcome.RevisionConflict,
            $"The triggers on template '{templateName}' changed during the update. Retry the request.");
    }

    private static bool IsValid(SessionTrigger trigger) =>
        trigger is not CronSessionTrigger cron || CronExpression.TryParse(cron.CronExpression, out _);

    private static TriggerAdministrationResult Applied() => new(TriggerAdministrationOutcome.Applied);
    private static TriggerAdministrationResult Invalid(string message) => new(TriggerAdministrationOutcome.InvalidRequest, message);
    private static TriggerAdministrationResult Duplicate(string message) => new(TriggerAdministrationOutcome.DuplicateTrigger, message);
    private static TriggerAdministrationResult InvalidCron() => new(TriggerAdministrationOutcome.InvalidCronExpression, "Invalid cron expression");
    private static TriggerAdministrationResult NotFound(string message) => new(TriggerAdministrationOutcome.TriggerNotFound, message);
    private static TriggerAdministrationResult MissingTemplateById(string id) =>
        new(TriggerAdministrationOutcome.TemplateNotFound, $"Template with Id: {id} not found.");
}
