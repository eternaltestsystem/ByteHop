using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.Core.Content;
using ByteHop.Core.Updates;
using ByteHop.Services;
using AndroidSettings = Android.Provider.Settings;
using AndroidUri = Android.Net.Uri;

namespace ByteHop.Android.Services;

/// <summary>
/// Updates ByteHop on Android from the newest release on GitHub: downloads the APK into the cache and hands it
/// to the Android installer, which asks the user. Android only replaces the app with an APK signed with the
/// same key, so a changed download is refused there.
/// </summary>
internal sealed class AndroidAppUpdater(Context context) : IAppUpdater
{
    /// <summary>The name the APK has in every release (see publish.ps1).</summary>
    private const string AssetName = "ByteHop.apk";

    /// <summary>Declared as provider in AndroidManifest.xml, with the folder in Resources/xml/update_paths.xml.</summary>
    private const string ProviderAuthority = "io.github.eternaltestsystem.bytehop.updates";

    private static readonly HttpClient Http = CreateClient();

    private DirectoryInfo Folder => new(Path.Combine(context.CacheDir!.AbsolutePath, "updates"));

    public bool CanUpdate => true;

    public bool InstallsWithoutAsking => false;

    public string? CurrentVersion
    {
        get
        {
            try
            {
                var manager = context.PackageManager!;
                var info = OperatingSystem.IsAndroidVersionAtLeast(33)
                    ? manager.GetPackageInfo(context.PackageName!, PackageManager.PackageInfoFlags.Of(0L))
                    : GetPackageInfoBefore33(manager, context.PackageName!);
                return info?.VersionName;
            }
            catch (PackageManager.NameNotFoundException)
            {
                return null;
            }
        }
    }

    public async Task<AppUpdate?> CheckAsync()
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, GitHubRelease.LatestUrl);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            var release = GitHubRelease.Parse(json, AssetName);
            return release is not null && GitHubRelease.IsNewer(release.Version, CurrentVersion)
                ? new AppUpdate(release.Version.ToString(3), release)
                : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or Java.Lang.Exception)
        {
            throw new AppUpdateException("Checking for updates failed.", e);
        }
    }

    public async Task DownloadAsync(AppUpdate update, Action<int> progress, CancellationToken cancellationToken)
    {
        var release = (GitHubRelease)update.Source;
        var target = ApkFile(update);
        if (target.Exists && target.Length == release.Size)
        {
            // Loaded before, for example before the user allowed installing or cancelled Android's question.
            progress(100);
            return;
        }

        try
        {
            var folder = Folder;
            if (folder.Exists)
            {
                folder.Delete(recursive: true); // older downloads
            }

            folder.Create();
            var part = new FileInfo(target.FullName + ".part");
            using (var response = await Http.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead,
                       cancellationToken).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var file = part.Create();
                var buffer = new byte[81920];
                long done = 0;
                var lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    done += read;
                    if (done > release.Size)
                    {
                        throw new IOException("The download is larger than announced.");
                    }

                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    var percent = (int)(done * 100 / release.Size);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress(percent);
                    }
                }

                if (done != release.Size)
                {
                    throw new IOException("The download is incomplete.");
                }
            }

            part.MoveTo(target.FullName);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or Java.Lang.Exception
                                      || (e is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw new AppUpdateException("Downloading the update failed.", e);
        }
    }

    public bool EnsureInstallAllowed()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            return true; // Android 7 asks for unknown sources in its own installer
        }

        if (context.PackageManager!.CanRequestPackageInstalls())
        {
            return true;
        }

        // "Install unknown apps" for ByteHop; the user comes back and taps the button again.
        var intent = new Intent(AndroidSettings.ActionManageUnknownAppSources,
            AndroidUri.Parse("package:" + context.PackageName));
        intent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(intent);
        return false;
    }

    public void InstallAndRestart(AppUpdate update)
    {
        var apk = ApkFile(update);
        if (!apk.Exists)
        {
            throw new AppUpdateException("The update was not downloaded.", new FileNotFoundException(null, apk.FullName));
        }

        try
        {
            var uri = FileProvider.GetUriForFile(context, ProviderAuthority, new Java.IO.File(apk.FullName));
            var intent = new Intent(Intent.ActionView);
            intent.SetDataAndType(uri, "application/vnd.android.package-archive");
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
        catch (Exception e) when (e is Java.Lang.Exception or ActivityNotFoundException)
        {
            throw new AppUpdateException("Starting the installation failed.", e);
        }
    }

    private FileInfo ApkFile(AppUpdate update) => new(Path.Combine(Folder.FullName, $"ByteHop-{update.Version}.apk"));

#pragma warning disable CA1422 // the replacement exists from Android 13 on only
    private static PackageInfo? GetPackageInfoBefore33(PackageManager manager, string name) =>
        manager.GetPackageInfo(name, 0);
#pragma warning restore CA1422

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        // GitHub answers API requests without a User-Agent with an error.
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ByteHop", "1"));
        return client;
    }
}
