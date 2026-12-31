using System;
using System.Threading;
using System.Threading.Tasks;
using ByteHop.Services;
using Velopack;
using Velopack.Sources;

namespace ByteHop.Desktop;

/// <summary>
/// Updates through Velopack from the releases of the public GitHub repository. Each processor type is a
/// channel of its own (win-x64, linux-arm64, …); the installed copy knows its channel and asks only for it.
/// </summary>
internal sealed class VelopackUpdater : IAppUpdater
{
    private const string Repository = "https://github.com/eternaltestsystem/ByteHop";

    private readonly UpdateManager _manager = new(new GithubSource(Repository, null, false));

    public bool CanUpdate => _manager.IsInstalled;

    public bool InstallsWithoutAsking => true;

    public bool EnsureInstallAllowed() => true;

    public string? CurrentVersion => CanUpdate ? _manager.CurrentVersion?.ToString() : null;

    public async Task<AppUpdate?> CheckAsync()
    {
        var found = await Guard(() => _manager.CheckForUpdatesAsync()).ConfigureAwait(false);
        return found is null ? null : new AppUpdate(found.TargetFullRelease.Version.ToString(), found);
    }

    public Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken) =>
        Guard(async () =>
        {
            await _manager.DownloadUpdatesAsync((UpdateInfo)update.Source, progress, cancellationToken).ConfigureAwait(false);
            return true;
        });

    public void InstallAndRestart(AppUpdate update)
    {
        try
        {
            _manager.ApplyUpdatesAndRestart(((UpdateInfo)update.Source).TargetFullRelease);
        }
        catch (Exception e)
        {
            throw new AppUpdateException("Installing the update failed.", e);
        }
    }

    /// <summary>
    /// Velopack reports failures with many exception types (network, GitHub, files, checksums); for the user
    /// interface each of them only means "did not work".
    /// </summary>
    private static async Task<T> Guard<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new AppUpdateException("Updating failed.", e);
        }
    }
}
