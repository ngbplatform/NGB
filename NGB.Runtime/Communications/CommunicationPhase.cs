using Microsoft.Extensions.DependencyInjection;
using NGB.Persistence.UnitOfWork;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationPhase<T>(IServiceProvider services, bool isolateStorageOperations)
    where T : notnull
{
    public T Current => services.GetRequiredService<T>();

    public async Task<TResult> RunAsync<TResult>(Func<T, Task<TResult>> action, bool requiresStorage = true)
    {
        // A caller-owned transaction must keep its own services and existing transaction guards.
        if (!requiresStorage
            || !isolateStorageOperations
            || services.GetRequiredService<IUnitOfWork>().HasActiveTransaction)
        {
            return await action(Current);
        }

        await using var scope = services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<T>());
    }
}
