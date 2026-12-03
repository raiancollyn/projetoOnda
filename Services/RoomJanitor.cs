namespace Onda.Services;

/// <summary>
/// Removes stale presence and deletes persisted rooms that have been empty for
/// longer than the room grace period.
/// </summary>
public sealed class RoomJanitor(RoomService rooms, ILogger<RoomJanitor> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    rooms.PurgeStale();
                }
                catch (Exception ex)
                {
                    // Uma falha pontual (banco ocupado, por exemplo) não pode
                    // desligar o expurgo de presença até o próximo restart.
                    logger.LogError(ex, "The presence janitor failed on this tick.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The room janitor stopped unexpectedly.");
        }
    }
}
