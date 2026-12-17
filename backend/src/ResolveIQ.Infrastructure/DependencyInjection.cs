using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ResolveIQ.Application;
using ResolveIQ.Application.Abstractions;
using ResolveIQ.Application.Services;
using ResolveIQ.Infrastructure.Groq;
using ResolveIQ.Infrastructure.Hindsight;
using ResolveIQ.Infrastructure.Outbox;
using ResolveIQ.Infrastructure.Persistence;

namespace ResolveIQ.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddResolveIqInfrastructure(
        this IServiceCollection services, string connectionString, ResolveIqOptions app, HindsightOptions hindsight,
        GroqOptions groq, OutboxWorkerOptions outbox)
    {
        services.AddSingleton(app);
        services.AddSingleton(hindsight);
        services.AddSingleton(groq);
        services.AddSingleton(outbox);

        services.AddDbContext<AppDbContext>(o => o.UseSqlite(connectionString));
        services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

        if (hindsight.IsLiveConfigured)
        {
            services.AddHttpClient("hindsight", c => c.Timeout = TimeSpan.FromSeconds(hindsight.TimeoutSeconds));
            services.AddSingleton(sp => new McpStreamableHttpClient(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient("hindsight"),
                new Uri(hindsight.McpUrl!), hindsight.ApiKey!,
                sp.GetRequiredService<ILoggerFactory>().CreateLogger<McpStreamableHttpClient>()));
            services.AddScoped<IHindsightMemoryService, HindsightMcpMemoryService>();
        }
        else
        {
            services.AddSingleton(new LocalFileMemoryService(hindsight.OfflineStorePath));
            services.AddSingleton<IHindsightMemoryService>(sp => sp.GetRequiredService<LocalFileMemoryService>());
        }

        services.AddHttpClient<ILlmAnalysisService, GroqLlmAnalysisService>(c => c.Timeout = TimeSpan.FromSeconds(groq.TimeoutSeconds + 15));

        services.AddScoped<IncidentInvestigationService>();
        services.AddScoped<FeedbackService>();
        services.AddScoped<MemoryOutboxProcessor>();
        services.AddScoped<IncidentQueryService>();
        services.AddScoped<InsightsService>();
        services.AddHostedService<MemoryOutboxWorker>();
        return services;
    }
}
