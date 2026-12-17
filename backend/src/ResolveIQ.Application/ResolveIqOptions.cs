namespace ResolveIQ.Application;

/// <summary>Runtime feature flags bound from environment variables (MEMORY_ENABLED, DEMO_MODE).</summary>
public sealed class ResolveIqOptions
{
    public bool MemoryEnabled { get; set; } = true;
    public bool DemoMode { get; set; } = true;
    public int RecallMaxResults { get; set; } = 8;
    public int OutboxMaxAttempts { get; set; } = 5;
    public int OutboxBaseDelaySeconds { get; set; } = 2;
    public int OutboxMaxDelaySeconds { get; set; } = 300;
}
