namespace McpSentinel.Application.Common;

/// <summary>
/// Optimistic concurrency between parallel writers of the same execution (workers posting results, the scheduler, a
/// cancel): on a rowversion conflict the unit of work is discarded and the whole operation runs again on fresh data.
/// Only for operations that are idempotent when repeated from the start.
/// </summary>
public static class ConcurrencyRetry
{
    public static async Task<T> RunAsync<T>(IUnitOfWork unitOfWork, Func<Task<T>> operation, int attempts = 8)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (ConcurrencyConflictException) when (attempt < attempts)
            {
                unitOfWork.DiscardChanges();
                await Task.Delay(Random.Shared.Next(5, 25 * attempt));
            }
        }
    }

    public static Task RunAsync(IUnitOfWork unitOfWork, Func<Task> operation, int attempts = 8) =>
        RunAsync(unitOfWork, async () =>
        {
            await operation();
            return true;
        }, attempts);
}
