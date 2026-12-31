using System;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Services;

/// <summary>A newer version of ByteHop, found by <see cref="IAppUpdater.CheckAsync"/>.</summary>
/// <param name="Version">For example "1.2.0".</param>
/// <param name="Source">What the updater needs to download and install it.</param>
public sealed record AppUpdate(string Version, object Source);

/// <summary>Checking, downloading or installing an update did not work, for example without internet.</summary>
public sealed class AppUpdateException(string message, Exception inner) : Exception(message, inner);

/// <summary>Updates ByteHop from its releases on GitHub.</summary>
public interface IAppUpdater
{
    /// <summary>Only a copy set up with the installer updates itself, not one started from the build folder.</summary>
    bool CanUpdate { get; }

    /// <summary>
    /// True on computers: the update installs and ByteHop starts again without a question, so it can also
    /// run at the start. False on phones, where Android asks before every installation.
    /// </summary>
    bool InstallsWithoutAsking { get; }

    /// <summary>For example "1.2.0"; null where <see cref="CanUpdate"/> is false.</summary>
    string? CurrentVersion { get; }

    /// <returns>Null if this is the newest version.</returns>
    /// <exception cref="AppUpdateException" />
    Task<AppUpdate?> CheckAsync();

    /// <param name="progress">0 to 100.</param>
    /// <exception cref="AppUpdateException" />
    Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken);

    /// <summary>
    /// False if ByteHop may not install apps yet; then the system settings for it are open, and the user tries
    /// again afterwards. Always true on computers.
    /// </summary>
    bool EnsureInstallAllowed();

    /// <summary>
    /// On computers: closes ByteHop at once, installs the downloaded update and starts the new version.
    /// On phones: hands the downloaded app to Android, which asks the user and then replaces ByteHop.
    /// </summary>
    /// <exception cref="AppUpdateException" />
    void InstallAndRestart(AppUpdate update);
}
