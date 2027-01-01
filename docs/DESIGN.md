# UpdateKit design (stage 1)

Status: design only. No library code yet. Standards referenced by section id are from \`arostad/handoffs\` \`02 Standards/standards--updater.md\`, \`standards--updates.md\` and \`standards--licensing.md\` (read Jan 1 2027).

Scope of v1: Windows only. The matching Swift package for macOS (Wipeout, YardCast) comes later and is out of scope here.

Decisions in this doc that the standards leave open are marked **(decided here)**. Open questions for Andy are in section 20.

## 1. Goals and non-goals

- One shared, open-source .NET updater that every Windows app with an in-app updater uses (\`standards.update-shared-library\`).
- Core is UI-agnostic. Thin adapters for WinUI 3, WPF and WinForms. The updating notice is a native Win32 window.
- The helper is a byte-identical copy of the app's own signed exe, started with an update argument. No separate helper binary, no PowerShell, no \`.cmd\`, no scripts.
- No token anywhere: not in the library, not needed to fetch it (public repo, git submodule).
- The library never raises or lowers elevation.
- Non-goals for v1: manifest signing service (Azure Function stays off until the library ships; the client-side verifier is included), Beta channels for apps that don't have one, macOS.

## 2. Project layout

\`\`\`
UpdateKit/
  README.md, LICENSE (MIT)
  .github/CODEOWNERS, .github/workflows/ci.yml, .github/workflows/release.yml
  docs/DESIGN.md, docs/ADOPTING.md (written with the code), docs/TRACEABILITY.md (generated from section 19)
  src/
    UpdateKit.Core/            net10.0-windows, no UI framework reference, plain C# (no source generators, no XAML)
    UpdateKit.WinUI/           net10.0-windows10.0.19041.0, Windows App SDK
    UpdateKit.Wpf/             net10.0-windows, UseWPF
    UpdateKit.WinForms/        net10.0-windows, UseWindowsForms
  samples/
    Sample.WinUI/  Sample.Wpf/  Sample.WinForms/     each: app + Inno Setup script + portable publish
  tests/
    UpdateKit.Core.Tests/      unit tests (versions, manifest, counting, paths, sanitizing)
    UpdateKit.E2E/             end-to-end harness driving the sample apps (section 17)
    fixtures/                  section 17.3
  tools/
    Check-Submodule.ps1        for consuming apps: pin is a full SHA, folder not empty, SHA reachable from library main
    New-Manifest.ps1           builds update-manifest.json from final signed bytes (for app release flows)
\`\`\`

- Core targets \`net10.0-windows\` because it calls Win32 (WinVerifyTrust, version resources, mutexes, the notice window). It references no WinUI, WPF or WinForms assembly.
- Core stays plain C# so IPbind can compile the pinned source into its single exe with \`csc\`. The Win32 notice uses \`DllImport\`/\`LibraryImport\` only.
- Adapters depend on Core only. Apps reference the adapter project (or compile its sources) from the submodule.
- The library carries no signing, and CI never signs. Signed fixtures are test certificates made in CI (section 17.3).

## 3. Public API (sketch)

Namespace \`UpdateKit\`. All public types are in Core unless noted.

\`\`\`csharp
public enum UpdateChannel { Stable, Beta }
public enum PortablePackage { SingleExe, Zip }          // Zip only when the app cannot ship a single-file exe
public readonly record struct RgbColor(byte R, byte G, byte B);

public sealed class UpdateKitConfig
{
    public required string AppName { get; init; }          // repo name without spaces; User-Agent prefix, e.g. "BatchMuxer"
    public required string DisplayName { get; init; }      // shown in prompts and the notice, e.g. "BatchMuxer"
    public required string GitHubRepo { get; init; }       // "arostad/BatchMuxer"; fixed, used for every GitHub URL
    public string? WorkerHost { get; init; }               // "batchmuxer-update-pings.dataspike.workers.dev"; null for licensed apps
    public UpdateChannel Channel { get; init; } = UpdateChannel.Stable;   // fixed at build time
    public RgbColor? AccentColor { get; init; }            // notice progress bar and banner accent; null = system accent
    public Func<bool>? IsBusy { get; init; }               // busy predicate; null = never busy
    public required string SettingsDirectory { get; init; } // app's own settings/data folder (markers, count date, snooze, state)
    public required string StagingDirectory { get; init; }  // app's own per-user folder for downloads, helper copy, backup
    public required string InnoAppId { get; init; }         // for install-type detection via HKCU Uninstall InstallLocation
    public required string RunningMutexName { get; init; }  // "<App>.Running" / "<App>Beta.Running"
    public PortablePackage PortablePackage { get; init; } = PortablePackage.SingleExe;
    public Func<string, string>? InstalledAssetName { get; init; }  // default: "<App>-Installer-v<ver>.exe" (+ "-beta")
    public Func<string, string>? PortableAssetName { get; init; }   // default: "<App>-Portable.exe" (+ "-beta")
    public IReadOnlyList<string> LegacyErrorFilePaths { get; init; } = [];  // older locations of update-error.txt
    public IUpdateSource? Source { get; init; }            // default: public GitHub releases (section 14)
    public IUpdateStateStore? StateStore { get; init; }    // default: JSON file in SettingsDirectory
    public Func<bool>? AutomaticChecksEnabled { get; init; } // the "Check for updates at launch" setting; default true
    public UpdateStrings Strings { get; init; } = UpdateStrings.English;
    public UpdateTestOverrides? TestOverrides { get; init; } // only honored in builds compiled with UPDATEKIT_TEST (section 16)
}

public sealed class UpdateStrings   // every user-visible string; English defaults match the standards
{
    public string PromptTitle { get; init; }            // "Update available"
    public string PromptBody { get; init; }             // "{0} {1} is available. You have {2}."
    public string Update { get; init; }                 // "Update"
    public string Later { get; init; }                  // "Later"
    public string Cancel { get; init; }                 // "Cancel"
    public string WhatsNew { get; init; }               // "What's new"
    public string FullReleaseNotes { get; init; }       // "Full release notes"
    public string Downloading { get; init; }            // "Downloading update…"
    public string UpdatingNotice { get; init; }         // "Updating {0}…"
    public string UpdatedBanner { get; init; }          // "Updated to v{0}"
    public string UpToDate { get; init; }               // "You're up to date (v{0})"
    public string Unreachable { get; init; }            // "Couldn't reach the update server"
    public string OtherCopiesOpen { get; init; }        // "Close the other open copies of {0} to update."
    public string WhatsNewUnavailable { get; init; }    // short inline message for fetch failures
}

// Hooks the app implements or subscribes to.
public interface IUpdateUi   // implemented by each adapter
{
    Task<PromptChoice> ShowPromptAsync(UpdateOffer offer, CancellationToken ct);   // Update / Later / closed; Later hidden when offer.Mandatory
    IProgressView ShowProgress(string title);                                      // progress with Cancel
    Task ShowWhatsNewAsync(WhatsNewContent content);                               // plain text view + Full release notes link
    void ShowBanner(string text, TimeSpan visibleFor);                             // non-modal, never takes focus, fades out
    Task ShowMessageAsync(string text);                                            // manual-check results, errors, other-copies prompt
    object? DispatcherTarget { get; }                                              // adapter marshals to its UI thread
}
public enum PromptChoice { Update, Later, Dismissed }

public interface IUpdateSource { /* section 14 */ }

public interface IUpdateStateStore
{
    string? Read(string key);
    void Write(string key, string? value);   // atomic replace
}

public sealed class Updater : IDisposable
{
    public Updater(UpdateKitConfig config, IUpdateUi ui);
    public Task OnAppLaunchedAsync();                 // helper cleanup, rollback-if-needed, error/banner, launch check, start daily timer
    public Task<ManualCheckResult> CheckManuallyAsync(); // About "Check for updates"; always a clear result; ignores Later snooze
    public Task StartUpdateAsync(UpdateOffer offer);  // download with progress + Cancel, verify, stage helper, exit app
    public void NotifyStartupHealthy();               // app calls after main window shown and startup init done
    public event EventHandler<UpdateOffer>? UpdateAvailable;
    public static int? TryRunHelper(string[] args);   // call first in Main; returns exit code when this process is the helper
    public static bool IsHelperProcess { get; }
}

public sealed record UpdateOffer(AppVersion Version, bool Mandatory, bool HasWhatsNew, InstallMode Mode);
public sealed record ManualCheckResult(ManualCheckStatus Status, AppVersion? Version, UpdateOffer? Offer);
public enum ManualCheckStatus { UpToDate, UpdateAvailable, Unreachable }
public readonly record struct AppVersion(int Major, int Minor, int Patch, bool Beta) : IComparable<AppVersion>;
\`\`\`

App entry point, every framework **(decided here)**:

\`\`\`csharp
if (Updater.TryRunHelper(args) is int code) return code;   // helper mode: no UI framework init, no mutex, no settings writes except markers
\`\`\`

The app calls \`NotifyStartupHealthy()\` after its main window has opened and startup initialization has completed (licensed apps: after the license or activation screen has opened). Helper mode never writes \`update-healthy.txt\`.

## 4. Update check, counting and privacy

- Order: Worker \`GET /version.txt?t=<unix_ms>\` first (public apps), then GitHub \`version.txt\` on the channel's rolling tag (\`latest\` or \`beta\`) if the Worker fails. Licensed apps use their source only and never fall back to GitHub.
- User-Agent is \`<AppName>/<running version>\`, which starts with \`<AppName>\` so the Worker counts it.
- Once-a-day counting: the first check of each local calendar day is counted (no \`count\`); every later check that day, manual included, adds \`&count=0\`. Only the local date of the last counted check is stored, and only after a successful Worker response. Missing or unreadable date means counted.
- Ping URLs carry no IDs, versions or error codes.
- The manifest (\`update-manifest.json\`, and \`.sig\` when present) is fetched from GitHub (or the license server), never from the Worker.
- \`whatsnew.txt\` is fetched only when the user clicks What's new.
- When \`Check for updates at launch\` is off, every automatic fetch is skipped: Worker, GitHub \`version.txt\`, manifest, and the daily timer. Manual checks still work.
- Test isolation: if \`<APPNAME>_SKIP_UPDATE_PING=1\` is set (env name derived from \`AppName\`, upper-cased), every Worker request is sent with \`count=0\` or skipped, and automatic checks are off. Tests use a local source.
- Launch check on start, then while the app stays open and launch checks are on, once every 24 hours **(decided here: a timer started at launch, reset by nothing else)**.
- Automatic check errors stay silent. A manual check shows "You're up to date (vX.Y.Z)", "Couldn't reach the update server", or the prompt, and shows an available update even during a Later snooze.

## 5. Versions, version.txt and the manifest

### 5.1 Versions
- Parse \`major.minor.patch\` with optional trailing \`b\`; tolerate BOM, surrounding whitespace and an optional leading \`v\`. Strip \`b\`, compare the three numbers numerically. Invalid or unreadable \`version.txt\` is a failed check.
- Offer or apply only a strictly newer version. Never equal or older.
- Only line 1 is the version. Line 2 holds \`whatsnew=1\` and/or \`min=X.Y.Z\`; unknown keys ignored; invalid \`min\` ignored.

### 5.2 Manifest
- Fields read: \`schema\`, \`app\`, \`channel\`, \`version\`, \`min_version\`, \`published\`, \`expires\`, \`capabilities[]\`, \`library_sha\`, \`assets[]\` (\`name\`, \`kind\`, \`sha256\`, \`size\`), \`whatsnew_sha256\`, \`key_id\`, \`revoked[]\`. Unknown fields ignored. Size cap 256 KB **(decided here)**.
- Reject: unknown \`schema\`, wrong \`app\` or \`channel\`, version not newer than running, version in \`revoked[]\`, version older than the stored highest accepted manifest version, asset hash or size mismatch, bad signature (section 5.3).
- Expired manifest (\`expires\` in the past): fall back to \`version.txt\`, Authenticode and the file-version check. Still verify a present signature, and keep highest-version and revoked checks. An invalid manifest is rejected and gets no fallback.
- Manifest absent (404): use \`version.txt\` and line 2.
- Disagreement between manifest \`version\` and \`version.txt\` line 1: take the lower version, stay quiet, offer it only if newer than running, and download from that version's permanent \`v<ver>\` release when the rolling assets don't match it. Differing mandatory floors: use the lower minimum.
- Mandatory: when the manifest is present and not expired, \`min_version\` is the floor; otherwise line 2 \`min=\`. Running version below the floor: prompt without Later, even if a Later snooze is active. The user still chooses Update.
- What's new availability: manifest lists \`whatsnew\` in \`capabilities\`; when manifest absent or expired, line 2 \`whatsnew=1\`.
- Stored state (in the state store): highest accepted manifest version, and "a signed manifest was accepted" flag.
- \`library_sha\` is recorded for auditors; the client does not enforce it **(decided here)**.

### 5.3 Manifest signature
- Verify ES256 (ECDSA P-256 + SHA-256) over the exact manifest bytes, using \`update-manifest.json.sig\`.
- Two embedded public keys, current and next, each with a \`key_id\`. Unknown \`key_id\` is rejected.
- While signing is not required: a missing signature is accepted; a present signature must verify. Once the client has accepted a signed manifest, every later manifest must carry a valid signature.
- **(decided here)** v1 ships with no keys embedded, because no manifest key exists yet. With no keys, any present signature has an unknown \`key_id\` and is rejected, which is safe. The keys are added in a library release when the signer is set up. Signature format **(decided here)**: the \`.sig\` file is the base64 IEEE P1363 (r||s, 64 bytes) signature, with \`key_id\` read from the manifest.

## 6. Install type and assets

- Installed when the running exe's folder matches its own HKCU Uninstall entry (\`<InnoAppId>_is1\`, \`InstallLocation\`), or when it sits beside its own Inno uninstaller (\`unins000.exe\`). Otherwise portable. Detected from the running exe, never from arguments.
- Installed: download \`<App>-Installer-v<ver>.exe\` (Beta \`-v<ver>b-beta.exe\`), run with \`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NORESTARTAPPLICATIONS /SP- /DIR="<installDir>"\`.
- Portable: download \`<App>-Portable.exe\` (Beta \`-Portable-beta.exe\`) and swap it in place under the current filename. Zip only when configured \`PortablePackage.Zip\`.
- Asset-name overrides exist for apps whose published names differ today **(decided here)**. Context Menu Manager currently publishes \`ContextMenuManagerSetup.exe\` and \`ContextMenuManager.zip\`; its adoption PR either switches to the standard names or sets the overrides.
- Zip rules: canonical path of each entry stays under the canonical destination plus a separator; reject absolute, drive, UNC, \`..\`, \`:\`, device names, symlink/junction entries and destinations; cap entries (10,000) and total extracted size (2 GB) **(decided here)**; check the contained exe's signature and version before any swap; back up the whole portable folder and restore on failure, preserving user data.

## 7. Download, hosts and redirects

- HTTPS only. Allowlist, exact host match: the app's own Worker host, \`github.com\`, \`objects.githubusercontent.com\`, \`release-assets.githubusercontent.com\`; plus the license server host for a licensed source.
- Automatic redirects off. Each hop re-checked against the allowlist; at most 5 redirects; reject any URL with userinfo; reject non-HTTPS.
- Artifact plus its GNU-style \`.sha256\` sidecar always from GitHub (or the license server), never the Worker.
- Minimum size: from the manifest \`size\` when present, else 1 MB **(decided here, matches Context Menu Manager today)**; hard maximum 500 MB. Stream to disk with a running byte count and abort past the limit.
- Hash mismatch: retry the download once, then fail.
- Progress reported to the progress view; Cancel stops the download, deletes the partial file, and leaves the app open and unchanged.

## 8. Verification

- Double SHA-256: the app hashes the download and compares with the sidecar (and manifest \`sha256\`/\`size\` when present). The helper hashes again before using the file.
- Check, then use: open the pending file with deny-write and deny-delete sharing, hash and verify the signature through that same handle, keep it open until the file is moved into place or handed to the installer. If the lock isn't possible, copy into a private folder and verify the copy.
- Authenticode: WinVerifyTrust with \`dwProvFlags = 0\` (\`0x1000\` cache-only allowed only to avoid network; never \`0x4\`). Signer must be \`Andrew Rostad\`, compared with \`GetNameInfo(SimpleName)\` using Ordinal comparison, never by splitting the subject. Applies to the portable exe, the exe inside a zip, the installer, and every backup before restore.
- File version: first three numeric parts of the downloaded file's version must equal the advertised version and be newer than the running version (strip trailing \`b\`, ignore the fourth part). Applied to the exe in a zip and to backups.
- Never start, run, relaunch or restore a file that a check refused. The only exception is the unsigned-test escape, compiled only into \`UPDATEKIT_TEST\` builds.
- Staging: download, helper copy and backup only in the app's own per-user staging folder, unique names, create-new. Never \`%TEMP%\` or a shared folder.
- Processes start with \`UseShellExecute = false\` and \`ArgumentList\`. Never \`cmd\`, PowerShell, a shell, or a built-up \`Arguments\` string.

## 9. Helper flow

1. App: user clicks Update. Busy check. Download, verify (section 8), stage.
2. Other running copies: if any other copy holds \`<App>.Running\`, ask the user to close them or wait, while the updating app stays open. Recheck before continuing. Never force-close a busy or unknown copy. Cancel or copies still open: leave the install unchanged.
3. App copies its own exe byte for byte to \`<Staging>\UpdateKit-helper-<32 hex>.exe\` (create-new), starts it, and exits.
4. Arguments, fixed count **(decided here: 6 total)**: \`--apply-update\` or \`--apply-installer-update\`, pending file name, target folder, 64-hex SHA-256, parent PID, advertised version. The verb is chosen by the app from its own install-type detection; the helper re-detects the install type itself and refuses if they disagree. Anything else is rejected, including a pending name outside the pattern \`<asset>.<32 hex>.(exe|zip)\`, a target folder that is neither the install folder nor the exe folder, and a pending path equal to the target. Every path is fully resolved; reparse points are rejected. No elevation or install-type flag is trusted from arguments.
5. Helper shows the native updating notice (section 10), waits for the parent PID to exit (timeout 60 s, then abort with nothing changed **(decided here)**).
6. Helper takes the updater lock (\`<App>.UpdateKit.Lock\` mutex), re-verifies hash, signature and file version through the locked handle.
7. Helper writes \`update-pending.txt\` (previous and new versions) to the settings folder, removes any old healthy marker, and backs up: the portable exe (or whole portable folder for zip), or the installed app files.
8. Apply: portable swap in place, or run the installer and wait. Nonzero installer exit is a failure. Retry briefly on locked files; if still locked, leave the install unchanged.
9. On apply failure: restore the backup, write \`update-error.txt\`, close the notice, relaunch the previous version.
10. On apply success: write \`update-success.txt\` with the new version, close the notice, launch the new version with \`--updatekit-first-start\`, and stay alive until it writes a matching \`update-healthy.txt\`, exits, or 60 seconds pass.
11. Healthy: delete backup, pending record, downloads. Helper file is deleted by the relaunched app or on a later launch. Only updater-created files are deleted.
12. Not healthy (crash, exit before marker, or 60 s timeout after one more marker check): stop only the new process it launched, restore the backup after verifying it, write \`update-error.txt\`, remove any success marker, relaunch the previous version.
13. Helper gone (reboot): the next user launch sees a started \`update-pending.txt\` with no matching healthy marker and rolls back before starting normally, under the same updater lock. Never restore over a version that wrote a matching healthy marker. Never roll back user data.
14. Backup checks before any restore: Authenticode publisher, version equals the version recorded at backup time, not newer than the running version, not older than the replaced version.
- Markers are untrusted hints: never take a path from a marker; write with create-new or atomic replace; ignore symlink or reparse-point markers.
- The helper never holds \`<App>.Running\`, so it cannot block its own installer.
- First adoption: the previous version's old helper installs the first library release and writes no pending record, so that one update cannot auto-roll back. Auto-rollback applies from the next update.

## 10. Native Win32 updating notice

- A small top-level window created with raw Win32 (\`RegisterClassEx\`, \`CreateWindowEx\`), run on its own thread with its own message loop inside the helper process.
- Text "Updating <App>…" (from \`Strings\`), optional indeterminate accent bar in \`AccentColor\`. Centered on the monitor that held the app window **(decided here: the helper records the parent's monitor before the app exits; falls back to the primary monitor)**.
- Per-monitor-v2 DPI aware; sized to its text at the current DPI, no fixed pixel sizes. Follows Windows light/dark through the system colors **(decided here)**.
- No activation (\`WS_EX_NOACTIVATE\`, \`WS_EX_TOOLWINDOW\`), topmost, no taskbar button.
- Closed before the app relaunches. Works the same for installed and portable updates and in every framework.

## 11. After the update: banner, What's new, errors

- Success banner: on launch, after the healthy first start, if \`update-success.txt\` matches the running version, show "Updated to vX.Y.Z" (Beta \`b\`) as a brief non-modal banner that fades after about 4 seconds **(decided here)**, never takes focus, needs no click, and shows even when launch checks are off. Delete the marker after showing. Delete stale or mismatched markers silently.
- \`update-error.txt\`: helper writes a short plain-text explanation (what went wrong, whether the previous version is still in place; if restore failed, say so and keep the backup). Next launch reads it, shows it once as plain text, deletes it. Legacy locations from \`LegacyErrorFilePaths\` are also read and removed. A successful update removes any stale error file.
- Failures before the app closes (download or verification) are shown in the running app, which stays unchanged.
- What's new: small in-app view, plain text control, no automatic link detection. Stop reading at 16 KB + 1 byte; reject over 16 KB; strict UTF-8; strip C0/C1 controls except newline and tab, bidi overrides and isolates (U+202A–U+202E, U+2066–U+2069), and zero-width characters. First line must be the offered version. With a manifest \`whatsnew_sha256\`, check the hash. 404 hides the link; too large, unreadable or wrong version hides the link; other failures show a short inline message. None of these block Update. \`Full release notes\` opens \`https://github.com/<GitHubRepo>/releases/tag/v<ver>\` (Beta \`v<ver>b\`), built only from the validated version and fixed repo, opened only on click.

## 12. Prompt, Later, busy guard

- Prompt or banner offers Update, Later, and What's new when notes exist. No Skip this version. Same behavior for launch, daily and manual checks.
- Update starts the download immediately.
- Later hides the prompt until the next launch or 24 hours, whichever comes first **(decided here: store the snooze time; a new process start clears it)**.
- Busy guard: the library checks \`IsBusy\` before showing the prompt or banner, before downloading, and again before closing the app to launch the helper. While busy, the prompt is held and shown when work finishes (polled every 5 s while held **(decided here)**).

## 13. Channels

- Channel fixed at build. Stable reads only \`latest\`, Beta only \`beta\`, including GitHub fallback. No in-app channel switch. Beta apps use their own Worker host, mutex, AppId and asset names through config.

## 14. Pluggable download source

\`\`\`csharp
public interface IUpdateSource
{
    Task<SourceResponse> GetVersionTextAsync(VersionRequest request, CancellationToken ct);  // request.Counted tells the source whether this is the day's counted check
    Task<SourceResponse> GetManifestAsync(CancellationToken ct);
    Task<SourceResponse?> GetManifestSignatureAsync(CancellationToken ct);
    Task<SourceResponse> GetWhatsNewAsync(CancellationToken ct);
    Task DownloadAssetAsync(string assetName, string? permanentTag, Stream destination, IProgress<long>? progress, CancellationToken ct);
    Task<string> GetAssetChecksumAsync(string assetName, string? permanentTag, CancellationToken ct);
    IReadOnlyCollection<string> AllowedHosts { get; }
}
public sealed record VersionRequest(bool Counted);
public sealed record SourceResponse(int StatusCode, byte[] Body);
\`\`\`

- Default \`GitHubReleaseSource\`: Worker first for \`version.txt\`, GitHub fallback, assets from the channel's rolling tag or a permanent \`v<ver>\` tag. Uses the allowlist and redirect rules in section 7.
- A licensed app supplies a source that talks to its license server and attaches its license and activation ID in a header or POST body, never in the URL. It asks for assets by fixed name only. Its allowlist is its license server host. Unreachable server: quiet failed check, no GitHub fallback. No stats.
- The library never embeds a token, and never passes one to a source. Verification (sections 5 and 8) always runs in the library regardless of source; the source is delivery, not trust.
- Every response body is size-capped by the library after the source returns it.

## 15. Adapters and samples

- Each adapter implements \`IUpdateUi\` with the framework's native controls and marshals to its UI thread. No updater logic lives in an adapter.
  - WinUI 3: \`ContentDialog\` in the app's \`XamlRoot\` for the prompt, a progress dialog with Cancel, an \`InfoBar\` for the banner with a fade animation, a text view for What's new.
  - WPF and WinForms: the same pieces with their own dialogs and controls.
- Layout sizes to content; checked at 100%, 150%, 200%, 225%, 250%, 300%, 350% and 400% on MateBookX for each sample.
- Samples: one small app per adapter with an About window that has Check for updates, an Inno Setup script (per-user, \`PrivilegesRequired=lowest\`, \`AppMutex\`, \`CloseApplications=yes\`, \`RestartApplications=no\`), and a portable publish. They publish to a local test source only.
- About window content and the privacy disclaimer stay the app's job; the library only supplies the manual check call and its result.

## 16. Test overrides

- \`UpdateTestOverrides\` (local source URL, clock, state folder) is honored only when the library is compiled with \`UPDATEKIT_TEST\`. Release builds of apps compile the library without it, so the override code is absent **(decided here)**.
- The unsigned-test escape for signature checks exists only in \`UPDATEKIT_TEST\` builds.

## 17. Tests

### 17.1 Library unit tests (headless, CI)
Named to match the standards' audit evidence table: \`Versions_CompareFirstThreeParts\`, \`Manifest_RulesExpiryAndMismatch\`, \`Busy_DefersEveryUpdateUi\`, \`Check_DailyWhileRunning\`, \`Later_SnoozesUntilLaunchOr24h\`, \`Download_ProgressAndCancel\`, \`Check_ManualResults\`, \`Security_Fixtures\`, \`WhatsNew_SanitizesAndLinks\`, \`Errors_ShowOnceOnNextLaunch\`, \`Privacy_OptOutSkipsAllFetches\`.

### 17.2 Library end-to-end tests (CI, file-level, plus MateBookX for visible windows)
- \`Helper_UpgradeInstalledAndPortable\`: N-1 to N for installed and portable, using the sample apps.
- \`Instances_NeverCloseBusyCopies\`.
- \`Rollback_FailedFirstStart\`: crash, exit before marker, 60 s timeout; and installer nonzero exit.
- \`Rollback_PreservesUserData\`.
- \`Banner_ShowsOnceAndFades\`.
- Refused or unsigned target never launched, run per-user and elevated (\`requireAdministrator\` sample). If a CI runner cannot run elevated, run it on MateBookX and record it.
- Restore from tampered backup refused: unsigned, wrong version, out of range.
- Helper argument schema and path fixtures.

### 17.3 Fixtures
Signed (CI test certificate with subject \`Andrew Rostad\`), unsigned, wrong-publisher, comma-spoofed subject, non-code-signing certificate, file swapped after verification, helper arguments with quotes, \`..\` or a reparse point, tampered markers, old signed exe served under a higher \`version.txt\`, zip entries with \`../\`, absolute paths or symlinks, off-list redirect hops, userinfo URLs, \`whatsnew.txt\` over 16 KB or with bidi or control characters, bad, expired or wrong-app manifest, wrong channel, unknown schema, hash or size mismatch, revoked version, replayed older manifest, bad manifest signature.
Test certificates are generated in CI and never trusted on a real machine; tests that need a trusted chain use the \`UPDATEKIT_TEST\` escape or run the real signed candidate on MateBookX **(decided here)**.

### 17.4 Per-app integration test
Each adopting app keeps one thin test: its config, helper entry point, busy predicate and UI adapter work with its pinned library; plus one silent upgrade from the previous published release to the candidate.

### 17.5 Visible checks
Updating notice, success banner and What's new view are checked with screenshots on MateBookX before a library release, at the eight scales, in light and dark.

## 18. CI, releases and consumption

### 18.1 CI
- \`ci.yml\` on PRs and main: restore, build core, three adapters and three samples (warnings as errors), unit tests, headless E2E, fixture tests. \`windows-latest\`.
- Upload artifacts with \`retention-days: 1\`. Release binaries go on Releases, not artifacts.
- Actions pinned by full SHA.

### 18.2 Library releases
- Tag \`vX.Y.Z\` per library release, only when Andy says so. Tags are labels; apps pin the full SHA.
- After gilfoyle's audit and paul blart's security review.

### 18.3 Submodule consumption (for ADOPTING.md)
- \`.gitmodules\` URL is exactly \`https://github.com/arostad/UpdateKit.git\`.
- Gitlink pinned to the full 40-character SHA. Record it as \`library_sha\` in the app's manifest, release log and handoff, and in release notes when there are any.
- CI and local builds: \`actions/checkout\` with \`submodules: true\` or \`git submodule update --init\`; fail if the library folder is empty (\`tools/Check-Submodule.ps1\`).
- CI checks the pinned SHA is reachable from library \`main\` (\`git merge-base --is-ancestor <sha> origin/main\` after fetching library main).
- Each bump is its own reviewed PR showing the library diff.
- Security fixes: every app on an older pin gets a bump PR within 7 days.

## 19. Requirement-to-section map

| Standard | Requirement | Design section |
|---|---|---|
| update-shared-library | shared open-source library, no token, neutral name | 1, 2 |
| update-shared-library | covers check, counting, count=0, allowlisted downloads, double SHA-256, Authenticode, helper, notice, banner, What's new, rollback, update-error.txt, busy hook, daily check, Later, progress + Cancel, mandatory, pluggable source | 4, 5, 7, 8, 9, 10, 11, 12, 14 |
| update-shared-library | UI-agnostic core, thin WinForms/WPF/WinUI 3 adapters, native Win32 notice | 2, 10, 15 |
| update-shared-library | app supplies config and UI strings | 3 |
| update-shared-library | helper is byte-identical copy of app exe, no separate binary | 1, 9 |
| update-shared-library | submodule, full SHA pin, library_sha records, canonical HTTPS URL, fail on empty folder, reachable from main | 18.3 |
| update-shared-library | library carries E2E tests; app keeps thin integration test | 17 |
| update-shared-library | no client token; never raise or lower elevation | 1, 6, 9, 14 |
| update-versions | version.txt format, parsing, numeric compare, newer only, line 1 only, mandatory min= | 5.1, 5.2 |
| update-manifest | fields, rejection rules, highest version, expiry fallback, disagreement, line 2 fallback, min_version, signature verification and signed-once flag, revoked | 5.2, 5.3 |
| update-install-modes | detect install type, installer asset and switches, portable swap, zip rules, user-started updates | 6, 9 |
| update-prompt-ux | prompt buttons, Update starts download, progress + Cancel, Later, busy guard, daily check, manual results, What's new rules, updating notice | 4, 10, 11, 12 |
| update-channels | fixed channel, latest vs beta | 13 |
| update-helper-mechanics | self-copy helper, argument rules, Authenticode details, file version, never run refused file, backup and rollback, restart, auto-rollback, markers, cleanup | 8, 9 |
| update-security | staging, check then use, process start, redirects, no token, elevation, check privacy | 4, 7, 8, 9 |
| update-errors-and-confirmation | banner, success marker, failed update, error file location and legacy location, show once | 11 |
| update-publishing-order | manifest generated from final bytes (tools/New-Manifest.ps1); client reads published files | 2, 5.2 |
| update-testing | mutex and other copies, CI scope, named tests, fixtures, elevated test, per-app test | 9, 17 |
| update-client | Worker first, UA prefix, once-a-day counting, GitHub artifacts, allowlist, double hash, size limits, test isolation | 4, 7, 8 |
| update-check-opt-out | automatic checks off skips every automatic fetch; manual still works | 4 |
| update-ping-privacy-disclaimer | About text stays app-owned | 15 |
| licensing-updates | pluggable source, license in header, fixed asset names, no GitHub fallback, license server host, no token | 14 |

## 20. Open questions for Andy

None blocking. Decisions made here are marked "(decided here)". One thing to confirm when convenient, not blocking: Context Menu Manager publishes \`ContextMenuManagerSetup.exe\` and a portable zip today, not the standard \`<App>-Installer-v<ver>.exe\` and \`<App>-Portable.exe\`. The design lets its adoption PR either switch names or use the asset-name overrides.


## 21. Stage 2 implementation notes

Differences and clarifications from the stage 2 build (branch core):

- WinVerifyTrust is called with dwProvFlags = 0x1000 (cache-only URL retrieval) so verification never goes to the network. 0x4 is never set.
- The signer simple name is read from the PE certificate table through the same locked handle used for hashing and WinVerifyTrust, using System.Security.Cryptography.Pkcs (SignedCms). Core therefore has one NuGet dependency, System.Security.Cryptography.Pkcs.
- expires is a required manifest field. A manifest without it is invalid and gets no fallback.
- An accepted expired manifest, and an accepted manifest that disagrees with version.txt, still record HighestAcceptedManifestVersion (the manifest's own version, never lowered) and the signed-once flag.
- The Authenticode fixtures are self-signed test certificates, so no fixture is both trusted and signed by Andrew Rostad. The accept path (trusted chain plus matching signer) is not exercised by a test yet; the refusal paths are.
- Not in stage 2: the helper flow, the Win32 notice, adapters, samples, What's new sanitizing, the prompt flow, CI, and the submodule check script.

