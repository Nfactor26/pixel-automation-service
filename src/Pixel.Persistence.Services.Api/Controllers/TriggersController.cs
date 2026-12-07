using Dawn;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Pixel.Automation.Web.Portal.Helpers;
using Pixel.Persistence.Core.Models;
using Pixel.Persistence.Core.Request;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Services.Api.Jobs;
using Pixel.Persistence.Services.Api.Services;
using System;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Api.Controllers
{
    [Route("api/[controller]")]
    [ApiController]
    public class TriggersController : ControllerBase
    {
        private readonly ILogger logger;      
        private readonly ITemplateRepository templateRepository;
        private readonly IJobManager jobManager;
        private readonly ITriggerAdministrationService triggerAdministration;

        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="logger"></param>
        /// <param name="templateRepository"></param>
        /// <param name="jobManager"></param>
        /// <param name="triggerAdministration">Validates and saves trigger changes, then requests reconciliation.</param>
        public TriggersController(ILogger<TriggersController> logger, 
            ITemplateRepository templateRepository, IJobManager jobManager, ITriggerAdministrationService triggerAdministration)
        {
            this.logger = Guard.Argument(logger, nameof(logger)).NotNull().Value;           
            this.templateRepository = Guard.Argument(templateRepository, nameof(templateRepository)).NotNull().Value;   
            this.jobManager = Guard.Argument(jobManager, nameof(jobManager)).NotNull().Value;
            this.triggerAdministration = Guard.Argument(triggerAdministration, nameof(triggerAdministration)).NotNull().Value;
        }

        /// <summary>
        /// Appends a trigger to the template's saved trigger list.
        /// </summary>
        /// <param name="addTriggerRequest">The template identifier and the trigger to add.</param>
        /// <returns>The save result, including a conflict if another request updated the trigger list first.</returns>
        [HttpPost("add")]
        public async Task<IActionResult> AddTriggerToTemplate([FromBody] AddTriggerRequest addTriggerRequest)
        {
            return MapAdministrationResult(await triggerAdministration.AddTriggerAsync(addTriggerRequest));
        }

        /// <summary>
        /// Replaces an existing trigger in the saved list with its edited definition.
        /// </summary>
        /// <param name="updateTriggerRequest">The template identifier, the original trigger, and its replacement.</param>
        /// <returns>The save result, including a conflict if another request updated the trigger list first.</returns>
        [HttpPut("update")]
        public async Task<IActionResult> UpdateTriggerForTemplate([FromBody] UpdateTriggerRequest updateTriggerRequest)
        {
            return MapAdministrationResult(await triggerAdministration.EditTriggerAsync(updateTriggerRequest));
        }

        /// <summary>
        /// Removes the named trigger from the template's saved trigger list.
        /// </summary>
        /// <param name="templateId">The template that owns the trigger.</param>
        /// <param name="triggerName">The name of the trigger to remove.</param>
        /// <returns>The save result, including a conflict if another request updated the trigger list first.</returns>
        [HttpDelete("delete/{templateId}/{triggerName}")]
        public async Task<IActionResult> DeleteTriggerFromTemplate(string templateId, string triggerName)
        {
            return MapAdministrationResult(await triggerAdministration.DeleteTriggerAsync(templateId, triggerName));
        }

        /// <summary>
        /// Run trigger on demand
        /// </summary>
        /// <param name="addTriggerRequest"></param>
        /// <returns></returns>
        [HttpPost("run")]
        public async Task<IActionResult> RunTriggerAsync([FromBody] RunTriggerRequest request)
        {
            try
            {
                Guard.Argument(request, nameof(request)).NotNull();
                var template = await templateRepository.GetTemplateByIdAsync(request.TemplateId);
                await jobManager.RunTriggerAsync(template, request.Trigger);
                return Ok();
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "There was an error while trying to run on-demand trigger");
                return Problem("Failed to run on-demand trigger");
            }
        }

        /// <summary>
        /// Get next fire time for a given trigger
        /// </summary>
        /// <param name="jobName"></param>
        /// <param name="triggerName"></param>
        /// <returns></returns>
        [HttpGet("next/{jobName}/{triggerName}")]
        public async Task<ActionResult> GetNextFireTimeUtcAsync(string jobName, string triggerName)
        {
            Guard.Argument(jobName, nameof(jobName)).NotNull().NotEmpty();
            Guard.Argument(triggerName, nameof(triggerName)).NotNull().NotEmpty();
            var nextFireTime = await jobManager.GetNextFireTimeUtcAsync(jobName, triggerName);
            return Ok(nextFireTime);
        }

        /// <summary>
        /// Pause a given trigger
        /// </summary>
        /// <param name="jobName"></param>
        /// <param name="triggerName"></param>
        /// <returns></returns>
        [HttpGet("pause/{jobName}/{triggerName}")]
        public async Task<IActionResult> PauseTriggerAsync(string jobName, string triggerName)
        {
            Guard.Argument(jobName, nameof(jobName)).NotNull().NotEmpty();
            Guard.Argument(triggerName, nameof(triggerName)).NotNull().NotEmpty();
            return MapStateAdministrationResult(await triggerAdministration.PauseTriggerAsync(jobName, triggerName));
        }

        /// <summary>
        /// Resume a given trigger
        /// </summary>
        /// <param name="jobName"></param>
        /// <param name="triggerName"></param>
        /// <returns></returns>
        [HttpGet("resume/{jobName}/{triggerName}")]
        public async Task<IActionResult> ResumeTriggerAsync(string jobName, string triggerName)
        {
            Guard.Argument(jobName, nameof(jobName)).NotNull().NotEmpty();
            Guard.Argument(triggerName, nameof(triggerName)).NotNull().NotEmpty();
            return MapStateAdministrationResult(await triggerAdministration.ResumeTriggerAsync(jobName, triggerName));
        }

        /// <summary>
        /// Pause all the triggers for a given job
        /// </summary>
        /// <param name="jobName"></param>
        /// <returns></returns>
        [HttpGet("pause/{jobName}")]
        public async Task<IActionResult> PauseJobAsync(string jobName)
        {
            return MapStateAdministrationResult(await triggerAdministration.PauseTemplateAsync(jobName));
        }

        /// <summary>
        /// Resume all the triggers for a given job
        /// </summary>
        /// <param name="jobName"></param>
        /// <returns></returns>
        [HttpGet("resume/{jobName}")]
        public async Task<IActionResult> ResumeJobAsync(string jobName)
        {
            return MapStateAdministrationResult(await triggerAdministration.ResumeTemplateAsync(jobName));
        }

        private IActionResult MapAdministrationResult(TriggerAdministrationResult result)
        {
            return result.Outcome switch
            {
                TriggerAdministrationOutcome.Applied => Ok(),
                TriggerAdministrationOutcome.TemplateNotFound or TriggerAdministrationOutcome.TriggerNotFound => NotFound(new NotFoundResponse(result.Message)),
                TriggerAdministrationOutcome.RevisionConflict => Conflict(new BadRequestResponse(new[] { result.Message })),
                TriggerAdministrationOutcome.DuplicateTrigger or TriggerAdministrationOutcome.InvalidCronExpression => BadRequest(new BadRequestResponse(new[] { result.Message })),
                _ => Problem(result.Message, statusCode: 500)
            };
        }

        private IActionResult MapStateAdministrationResult(TriggerAdministrationResult result)
        {
            if (result.Outcome == TriggerAdministrationOutcome.Applied)
                return Ok();
            // Let the existing exception middleware handle state changes that could not be applied.
            throw new InvalidOperationException(result.Message);
        }
    }
}
