using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application.Services;

namespace ResolveIQ.Infrastructure.Outbox;

public sealed class OutboxWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int PollSeconds { get; set; } = 3;
}

/// <summary>Background delivery of pending memory writes so feedback submission never blocks on Hindsight.</summary>
public sealed class MemoryOutboxWorker(IServiceScopeFactory scopes, OutboxWorkerOptions options, ILogger<MemoryOutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            logger.LogInformation("Memory outbox worker disabled");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<MemoryOutboxProcessor>().ProcessDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Memory outbox processing iteration failed");
            }
            try { await Task.Delay(TimeSpan.FromSeconds(options.PollSeconds), stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}
