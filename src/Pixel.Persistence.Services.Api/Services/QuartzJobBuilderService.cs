using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Pixel.Persistence.Respository;
using Pixel.Persistence.Services.Api.Jobs;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Pixel.Persistence.Services.Api.Services;

/// <summary>Reconciles Quartz schedules with persisted templates at startup and on a recurring interval.</summary>
public class QuartzJobBuilderService(
    ILogger<QuartzJobBuilderService> logger,
    ITemplateRepository templateRepository,
    IJobManager jobManager) : BackgroundService
{
    private readonly SemaphoreSlim reconcileLock = new(1);

    /// <summary>Serializes reconciliation passes and reads the latest saved state before applying changes to Quartz.</summary>
    /// <remarks>Call after saving a trigger change for an immediate pass. Failures are logged so later passes can retry.</remarks>
    /// <param name="cancellationToken">Cancels waiting for the current pass, loading templates, and applying scheduler changes.</param>
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        await reconcileLock.WaitAsync(cancellationToken);
        try
        {
            // Persisted templates are authoritative. A failed scheduler write is retried on the next pass.
            var templates = await templateRepository.GetAllTemplatesAsync(cancellationToken);
            await jobManager.ReconcileCronTriggersAsync(templates, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Unable to reconcile Quartz with persisted templates");
        }
        finally
        {
            reconcileLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            await ReconcileAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
