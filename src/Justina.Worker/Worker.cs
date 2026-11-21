using Justina.Api.Features.Access;
using Justina.Api.Features.Documents;
using Justina.Api.Features.Minutes;
using Justina.Api.Features.PreContracts;
using Justina.Api.Features.Leads;
using Microsoft.Extensions.DependencyInjection;

namespace Justina.Worker;

public class Worker(IServiceScopeFactory scopeFactory, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var meetingEmails = scope.ServiceProvider.GetRequiredService<MeetingEmailOutboxHandler>();
                await meetingEmails.ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                logger.LogError("Meeting email worker iteration failed with category {FailureCategory}.",
                    "meeting_email.worker_failure");
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var handler = scope.ServiceProvider.GetRequiredService<DeliverIdentityMessageHandler>();
                await handler.ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                logger.LogError(
                    "Identity message worker iteration failed with category {FailureCategory}.",
                    "identity_message.worker_failure");
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var documentCleanupHandler = scope.ServiceProvider.GetRequiredService<DocumentObjectCleanupHandler>();
                await documentCleanupHandler.ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // Keep the operational category useful without logging arbitrary exception text.
                logger.LogError(
                    "Document cleanup worker iteration failed with category {FailureCategory}.",
                    "document_cleanup.worker_failure");
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var minutesHandler = scope.ServiceProvider.GetRequiredService<GenerateMinutesHandler>();
                await minutesHandler.ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                logger.LogError(
                    "Minutes generation worker iteration failed with category {FailureCategory}.",
                    "minutes_generation.worker_failure");
            }

            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var preContractHandler = scope.ServiceProvider.GetRequiredService<GeneratePreContractHandler>();
                await preContractHandler.ProcessPendingAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                logger.LogError(
                    "Pre-contract generation worker iteration failed with category {FailureCategory}.",
                    "precontract_generation.worker_failure");
            }
        }
    }
}
