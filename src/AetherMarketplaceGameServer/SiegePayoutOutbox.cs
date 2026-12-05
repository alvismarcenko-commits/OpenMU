// <copyright file="SiegePayoutOutbox.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("AetherMarketplaceGameServer.Tests")]

namespace AetherMarketplaceGameServer;

using System.IO;
using System.Text.Json;
using System.Threading;

/// <summary>Persists isolated Alpha results until the database acknowledges settlement.</summary>
/// <param name="directory">The binding-specific local directory.</param>
/// <param name="gate">The process-local gate shared by publication and draining.</param>
internal sealed class SiegePayoutOutbox(string directory, SemaphoreSlim gate)
{
    private readonly string _directory = directory;
    private readonly SemaphoreSlim _gate = gate;

    /// <summary>Writes an immutable pending result.</summary>
    /// <param name="payout">The witnessed result to save.</param>
    /// <returns>A task completed when the entry is ready for replay.</returns>
    internal async Task EnqueueAsync(PendingPayout payout)
    {
        await this._gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(this._directory);
            var path = Path.Combine(this._directory, payout.FileName);
            var temporary = Path.Combine(this._directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    await JsonSerializer.SerializeAsync(stream, payout).ConfigureAwait(false);
                    await Task.Run(() => stream.Flush(flushToDisk: true)).ConfigureAwait(false);
                }

                try
                {
                    File.Move(temporary, path);
                }
                catch (IOException) when (File.Exists(path))
                {
                    var existing = JsonSerializer.Deserialize<PendingPayout>(await File.ReadAllTextAsync(path).ConfigureAwait(false));
                    if (existing != payout)
                    {
                        throw;
                    }
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        finally
        {
            this._gate.Release();
        }
    }

    /// <summary>Attempts to settle the oldest pending result.</summary>
    /// <param name="settle">The idempotent database operation.</param>
    /// <returns>A task completed after processing or skipping the queue.</returns>
    internal async Task DrainAsync(Func<PendingPayout, Task> settle)
    {
        if (!Directory.Exists(this._directory) || !await this._gate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            foreach (var path in Directory.EnumerateFiles(this._directory, "*.json").Order(StringComparer.Ordinal).Take(1))
            {
                var payout = JsonSerializer.Deserialize<PendingPayout>(await File.ReadAllTextAsync(path).ConfigureAwait(false));
                if (payout is null || Path.GetFileName(path) != payout.FileName)
                {
                    throw new InvalidDataException("Invalid Alpha C outbox entry.");
                }

                await settle(payout).ConfigureAwait(false);
                File.Delete(path);
            }
        }
        finally
        {
            this._gate.Release();
        }
    }

    /// <summary>A durable scheduled Siege result.</summary>
    /// <param name="EndUtcTicks">The scheduled UTC completion time.</param>
    /// <param name="Cycle">The stable settlement identity.</param>
    /// <param name="Winner">The native Guild identity, if any.</param>
    internal sealed record PendingPayout(long EndUtcTicks, Guid Cycle, Guid? Winner)
    {
        /// <summary>Gets the sortable file identity for the pending result.</summary>
        internal string FileName => FormattableString.Invariant($"{this.EndUtcTicks:D19}-{this.Cycle:N}.json");
    }
}
