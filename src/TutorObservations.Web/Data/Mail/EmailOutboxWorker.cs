namespace TutorObservations.Web.Data.Mail;

// Runs EmailOutboxProcessor when an email is queued or comes due; otherwise sleeps on OutboxSignal
// without touching the database. Pending emails survive a scale to zero and go at the next start.
public sealed class EmailOutboxWorker(
    IServiceScopeFactory scopes, OutboxSignal signal, TimeProvider clock, ILogger<EmailOutboxWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan MaxSleep = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            DateTime? next;
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                next = await scope.ServiceProvider.GetRequiredService<EmailOutboxProcessor>().ProcessDueAsync(stoppingToken);
            }
            // Shutdown can surface as other exceptions too (SqlClient), so any error while stopping is a clean stop.
            catch (Exception) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Sending queued email failed; trying again in 5 minutes.");
                next = clock.GetUtcNow().UtcDateTime.AddMinutes(5);
            }

            var sleep = next is null
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromTicks(Math.Clamp((next.Value - clock.GetUtcNow().UtcDateTime).Ticks,
                    TimeSpan.FromSeconds(1).Ticks, MaxSleep.Ticks));
            try
            {
                await signal.WaitAsync(sleep, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
