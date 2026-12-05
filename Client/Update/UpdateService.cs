using Velopack;
using Velopack.Sources;

namespace AionDPS.Update;

/// <summary>
/// Self-updating, via Velopack. The meter installs per-user under %LOCALAPPDATA%, so it can
/// replace its own files without elevation: an update downloads in the background and is swapped
/// in on the next start, with no installer to run and no UAC prompt. That is the entire reason
/// the WiX/MSI packaging was dropped -- a per-machine install under Program Files is only
/// writable by an elevated process, and this app deliberately stopped asking for that when the
/// packet-capture path was removed.
///
/// <para>
/// Prereleases are included on purpose. Every release of this project so far is marked prerelease,
/// and the default is to skip them -- the same trap that made GitHub's own /releases/latest
/// endpoint answer 404 for this repo. With that flag off, the update check would silently never
/// find anything, which is indistinguishable from being up to date.
/// </para>
/// </summary>
public static class UpdateService
{
    // StacysView's build: updates come from this fork's releases, not from SkeeveAN's original.
    private const string RepositoryUrl = "https://github.com/StacysView/Aion-DPS-Meter";

    // Built on first use, not in the type initializer: StagedVersion is read by the settings window,
    // and a failing UpdateManager there would take the whole type (and the window) down with it.
    private static UpdateManager? _manager;

    private static UpdateManager Manager => _manager ??= new(new GithubSource(RepositoryUrl, accessToken: null, prerelease: true));

    /// <summary>
    /// False for a build that Velopack did not install -- a "dotnet run" during development, or a
    /// copy someone unzipped by hand. There is nothing to update in place there, and asking would
    /// only produce errors, so every entry point checks this first.
    /// </summary>
    public static bool CanUpdate => Manager.IsInstalled;

    /// <summary>
    /// Version already downloaded and waiting, or null. Velopack applies it by itself at the next
    /// start of the meter (SetAutoApplyOnStartup, see Program.cs); only used to say so in the UI.
    /// </summary>
    public static string? StagedVersion { get; set; }

    /// <summary>Newest release if it is newer than what is running, null if up to date.</summary>
    public static Task<UpdateInfo?> CheckAsync() => Manager.CheckForUpdatesAsync();

    /// <summary>
    /// Fetches the update into Velopack's staging area. Delta packages mean this is usually a
    /// fraction of the full app, and nothing is swapped until <see cref="ApplyAndRestart"/> runs,
    /// so an interrupted download leaves the installed version untouched.
    /// </summary>
    public static Task DownloadAsync(UpdateInfo update, Action<int>? progress = null) =>
        Manager.DownloadUpdatesAsync(update, progress);

    /// <summary>
    /// The meter is closing and a version is downloaded (Stacy, 2026-12-06: « s'il est fermé, ça installe la mise à jour la plus récente »): the swap
    /// is handed to Velopack's updater, which waits for this process to end, installs quietly and does NOT relaunch, so the next start is the new version.
    /// A failure here must never stop the meter from closing.
    /// </summary>
    public static void ApplyOnExit(UpdateInfo update)
    {
        try
        {
            Manager.WaitExitThenApplyUpdates(update, silent: true, restart: false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // the update still applies at the next start (SetAutoApplyOnStartup)
        }
    }

    /// <summary>
    /// Swaps in the downloaded version and relaunches, without Velopack's progress window. This exits the process, so callers must
    /// treat it as the last thing they do -- anything that still needs saving has to be saved
    /// before the call, not after it.
    /// </summary>
    public static void ApplyAndRestart(UpdateInfo update)
    {
        // Silent (Stacy, 2026-12-05: « cette fenêtre... on peut la faire mieux ? ») : Velopack's own progress dialog ("Mise à jour de ...,
        // veuillez patienter") is not shown; the meter closes, the new version swaps in and opens again by itself.
        try
        {
            Manager.WaitExitThenApplyUpdates(update, silent: true, restart: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // the quiet way failed to start: the usual one (with its dialog) still updates
            Manager.ApplyUpdatesAndRestart(update);
            return;
        }

        Environment.Exit(0);
    }
}
