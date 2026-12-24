using System.Diagnostics;
using Azure;

namespace TableStorage.EntityFrameworkCore.Migrations.Internal;

/// <summary>
/// Renews the stored lock in the background until it's released or lost.
/// </summary>
/// <param name="etag">The ETag of the acquired lock.</param>
/// <param name="lifetime">How long the stored lock is valid after each renewal.</param>
/// <param name="acquiredAt">The <see cref="Stopwatch"/> timestamp from before the lock was written.</param>
internal abstract class RenewingMigrationLock(ETag etag, TimeSpan lifetime, long acquiredAt) : IStorageMigrationLock
{
    // Neither source is disposed, because the renewal loop can still use them after the lock is released.
    private readonly CancellationTokenSource _stopRenewal = new();
    private readonly CancellationTokenSource _lockLost = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ETag _etag = etag;
    private long _renewedAt = acquiredAt;
    private bool _released;

    public CancellationToken LockLostToken => _lockLost.Token;

    private TimeSpan Remaining => lifetime - Stopwatch.GetElapsedTime(Volatile.Read(ref _renewedAt));

    public void ThrowIfLost()
    {
        if (_lockLost.IsCancellationRequested || Remaining <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                "The migration lock was lost, because it couldn't be renewed in time or was taken over by another process. The migration was stopped before making further changes.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stopRenewal.CancelAsync();
        await _gate.WaitAsync();

        try
        {
            if (!_released)
            {
                _released = true;
                await ReleaseAsync(_etag);
            }
        }
        catch (RequestFailedException ex) when (ex.Status is 404 or 412)
        {
            // The lock expired and was taken over by another process.
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    protected void StartRenewal() => _ = Task.Run(RenewUntilReleasedAsync);

    /// <summary>
    /// Extends the stored lock, and returns its new ETag or <see langword="null"/> when it's owned by another process.
    /// </summary>
    protected abstract Task<ETag?> RenewAsync(ETag etag, CancellationToken cancellationToken);

    protected abstract Task ReleaseAsync(ETag etag);

    private async Task RenewUntilReleasedAsync()
    {
        TimeSpan interval = lifetime / 3;

        try
        {
            while (true)
            {
                TimeSpan remaining = Remaining;
                await Task.Delay(remaining < interval ? TimeSpan.FromTicks(Math.Max(0, remaining.Ticks)) : interval, _stopRenewal.Token);

                if (!await TryRenewAsync())
                {
                    // Runs outside the gate, because callbacks can release the lock.
                    await _lockLost.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (_stopRenewal.IsCancellationRequested)
        {
            // The lock is being released.
        }
    }

    private async Task<bool> TryRenewAsync()
    {
        // Not cancelled by a release, because the ETag would be unknown if the request was already processed.
        await _gate.WaitAsync();

        try
        {
            if (_released)
            {
                return true;
            }

            TimeSpan remaining = Remaining;
            if (remaining <= TimeSpan.Zero)
            {
                return false;
            }

            using CancellationTokenSource expiry = new(remaining);
            long startedAt = Stopwatch.GetTimestamp();

            if (await RenewAsync(_etag, expiry.Token) is not { } etag)
            {
                return false;
            }

            _etag = etag;
            Volatile.Write(ref _renewedAt, startedAt);
            return true;
        }
        catch (Exception)
        {
            // Possibly transient, so it's tried again for as long as the lock is still valid.
            return Remaining > TimeSpan.Zero;
        }
        finally
        {
            _ = _gate.Release();
        }
    }
}
