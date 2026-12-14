namespace PlantOps.Api.Services;

// Coordinates simulator ticks and workflow mutations in this single-instance prototype.
public sealed class PlantOperationGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    public Task WaitAsync(CancellationToken cancellationToken) => _semaphore.WaitAsync(cancellationToken);
    public void Release() => _semaphore.Release();
    public void Dispose() => _semaphore.Dispose();
}
