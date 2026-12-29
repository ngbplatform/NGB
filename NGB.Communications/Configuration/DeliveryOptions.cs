namespace NGB.Communications.Configuration;

public sealed class DeliveryOptions
{
    private const int MaxBatchSize = 100;
    private const int MaxParallelism = 32;
    private const int MaxPollIntervalSeconds = 300;
    private const int MaxTimeoutSeconds = 900;
    private const int MaxAttemptCount = 20;
    private const int MaxRateLimitPerMinute = 100_000;
    private const int AttachmentCountLimit = 100;
    private const long AttachmentSizeLimitBytes = 100L * 1024 * 1024;

    public int BatchSize { get; init; } = 20;
    public int Parallelism { get; init; } = 4;
    public int PollIntervalSeconds { get; init; } = 2;
    public int TimeoutSeconds { get; init; } = 60;
    public int MaxAttempts { get; init; } = 5;
    public int RateLimitPerMinute { get; init; }
    public int MaxAttachments { get; init; } = 10;
    public long MaxAttachmentsSizeBytes { get; init; } = 15L * 1024 * 1024;

    public bool IsValid => BatchSize is >= 1 and <= MaxBatchSize
        && Parallelism is >= 1 and <= MaxParallelism
        && PollIntervalSeconds is >= 1 and <= MaxPollIntervalSeconds
        && TimeoutSeconds is >= 1 and <= MaxTimeoutSeconds
        && MaxAttempts is >= 1 and <= MaxAttemptCount
        && RateLimitPerMinute is >= 0 and <= MaxRateLimitPerMinute
        && MaxAttachments is >= 0 and <= AttachmentCountLimit
        && MaxAttachmentsSizeBytes is >= 0 and <= AttachmentSizeLimitBytes;
}
