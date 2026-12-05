using Dawn;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Pixel.Persistence.Services.Api.Hubs;
using Quartz;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Api.Jobs
{
    /// <summary>
    /// A quartz job to start execution of test cases whenever triggers are activated for templates
    /// </summary>
    public class ProcessTriggerJob : IJob
    {
        private readonly ILogger logger;
        private readonly IHubContext<AgentsHub, IAgentClient> agentsHub;
        private readonly IAgentManager agentManager;
        
        /// <summary>
        /// constructor
        /// </summary>
        /// <param name="logger"></param>     
        /// <param name="agentManager"></param>
        public ProcessTriggerJob(ILogger<ProcessTriggerJob> logger, IAgentManager agentManager)
        {
            this.logger = Guard.Argument(logger, nameof(logger)).NotNull().Value;          
            this.agentManager = Guard.Argument(agentManager, nameof(agentManager)).NotNull().Value; 
        }

        /// </inheritdoc>        
        public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                var dataMap = context.MergedJobDataMap;
                string template = dataMap["template-name"].ToString();
                string trigger = dataMap["trigger-name"].ToString();
                string handler = dataMap["handler-key"].ToString();
                string arguments = dataMap["handler-arguments"].ToString();
                string agentGroup = dataMap["agent-group"].ToString();
                logger.LogInformation("Trigger : {0} activated for template : {1}, handler : {2}", trigger, template, handler);
                await agentManager.ExecuteTemplateAsync(template, handler, agentGroup, arguments, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                //TODO : Check JobExecutionException for advanced options on rescheuding etc
                logger.LogError(ex, "There was an error while trying to execute the job");
            }    
        }
    }
}
