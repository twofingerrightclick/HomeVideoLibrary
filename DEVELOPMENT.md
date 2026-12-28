# Development guide

Build, run, test, and understand Longplay, installed as **Home Video Library**. For a product overview, see the [README](README.md).

Longplay is the project brand. Keep **Home Video Library** as the installed app name, window title, and launcher label. Solution names, namespaces, executable names, bundle identifiers, and library paths continue to use `HomeVideoLibrary`.

## Build and run

Install a .NET 10 SDK. On Linux, also install the system libraries required by Avalonia desktop (including X11 and fontconfig). Restore packages once with network access:

```sh
dotnet restore HomeVideoLibrary.sln
dotnet build HomeVideoLibrary.sln --no-restore
dotnet run --project src/HomeVideoLibrary.Desktop
```

Run the tests (the media tests need FFmpeg, ffprobe and MKVToolNix on PATH, or in a standard Homebrew bin directory on macOS):

```sh
dotnet test HomeVideoLibrary.sln
dotnet test tests/HomeVideoLibrary.Tests --filter FullyQualifiedName~ImportTests
```

`HomeVideoLibrary.Tests` covers the services and view models, `HomeVideoLibrary.UI.Tests` the component library, and `HomeVideoLibrary.Desktop.UiTests` the app's views in a headless Avalonia session. The tests that drive the real Trash (macOS) or Recycle Bin (Windows) are skipped unless `HVL_REAL_TRASH=1`.

With no library open, the shelf offers two keys. **CREATE LIBRARY** asks where to put the library and creates a `HomeVideoLibrary` folder there, or uses the chosen folder itself when that is its name and it is empty. If the chosen folder already is or holds a library, it asks whether to open that one or create another beside it; a library, or its own `Videos` or `.cache` folder, can only be opened; an existing `HomeVideoLibrary` folder that is in use is left alone and the new library goes in `HomeVideoLibrary 2`. **OPEN LIBRARY** opens a library folder you choose. If the folder holds one library or is inside one, it offers to open that one; if it holds several, it names them; if there is none, it asks before creating one. With a library open, **OPEN…** and **CREATE NEW…** in **Settings** do the same, and the library you leave stays as it is. Then use **IMPORT VIDEOS** to copy media into it. The library reopens on the next launch; when its folder is unavailable (a disconnected drive, say) or it cannot open, the shelf names the folder and offers the same two keys. Sources remain untouched. Imports run as background jobs listed behind the **Activity** key at the bottom right, where each can be cancelled; a cancelled import keeps only previously completed files. Closing the window with jobs running asks whether to wait for them, cancel them, or keep the app open.

Install FFmpeg and ffprobe for import (`brew install ffmpeg` on macOS; use your Linux package manager or Windows FFmpeg distribution elsewhere). Install MKVToolNix for metadata editing, trim, split and merge, and native libVLC for embedded playback (on macOS, a local VLC installation supplies libVLC; the VLC GUI is not used as the player).

Import probes the source and skips it when the same file (by a content fingerprint, not its name) is already in the library. Successful Trash moves and permanent deletions retain only the source fingerprint, title, removal date, deletion kind and unique removal revision in the catalog's `deletion_history` table (one latest record per fingerprint). Import skips these sources by default and shows **Previously trashed · Removed <date>** (or **Previously permanently deleted**) in Activity, with **IMPORT ANYWAY** and dismiss. Other imports continue. Import anyway queues a normal cancellable import in the original open library, bypassing only the exact removal shown in that prompt; a later deletion needs fresh consent and live duplicates still win. Skips are counted separately from imported videos in the completion message. History persists after reimport. Failed removals and missing-file cleanup create no history, and older deletions cannot be recovered. A crash between file removal and the catalog transaction can leave a missing row without history; cleanup does not guess whether its file was trashed. The embedded source fingerprint tag remains metadata; source matching uses the source bytes, so a remuxed library MKV is a different source from its original input. Matroska sources are copied byte-for-byte, keeping all embedded tags and attachments, unless they need a lossless mkvmerge rewrite (WebM, no seek index, a timeline that does not start at zero). Other sources are remuxed with ffmpeg: every stream Matroska can hold is copied; audio it cannot hold becomes FLAC (PCM, ALAC) or AAC 192 kbit/s, text subtitles become SRT, and video is re-encoded with libx264 (`-preset medium -crf 18`) only as a last resort, after ffmpeg rejects the earlier attempts. Cover art, data tracks and bitmap subtitles ffmpeg cannot convert are dropped with a warning. Before publication, import checks output duration and stream count, then decodes every video and audio stream and compares the decoded duration to the source's. This catches truncated files whose headers still declare their original length, and adds a full playback scan to import time. Damaged frames are reported as a warning and the video is still imported. The conversion stage has a 24-hour timeout, probing 5 minutes. All stages support cancellation, and on failure the source is preserved and the staged output removed.

The folder contains `library.sqlite3`, `Videos/` with unique MKV names, and `.cache/` for disposable data (scratch files, extracted previews and the shelf's hover strips). SQLite owns catalog paths and albums; the library reads each video's title, description, tags and chapters from its MKV into an in-memory model that search and the shelf use, so everything but paths and albums is rebuildable from the MKVs. **Settings** shows a per-file error list and has **REFRESH** (re-read changed files) and **REBUILD FROM MKVS** (re-read every file). Opening a library also refreshes changed files in the background.

## macOS packaging

Build an all-in-one Finder-launchable `.app` on an **Apple Silicon Mac**, targeting **macOS 15.0 or later**:

```sh
bash scripts/package-macos.sh                    # osx-arm64; automatic release/build identity
bash scripts/package-macos.sh osx-arm64
```

Build prerequisites are the .NET 10 SDK, Python 3.9 or later, Apple's command-line tools, `/opt/homebrew/bin/{ffmpeg,ffprobe,mkvmerge,mkvextract,mkvpropedit}`, and VLC **3** at `/Applications/VLC.app`. The source-only helper `bash scripts/install-macos-dependencies.command` can install the media dependencies on the build machine. The package does not include or run that installer. Intel and universal packages are not supported.

The output is `artifacts/macos/HomeVideoLibrary-<version>-build.<number>-g<revision>-osx-arm64/`, plus a ZIP preserving the bundle and executable permissions. Existing outputs are never overwritten. Drag `Home Video Library.app` into Applications or another folder; users need **no Homebrew, VLC, .NET runtime, or SDK installation**.

Release versions come from the latest reachable Git tag named `vMAJOR.MINOR.PATCH`. Without a reachable tag, the desktop project's `VersionPrefix` supplies the version; bump it to match each release. Only an intentional release changes that version: rebuilding does not. Each packaging invocation allocates a separate increasing build number in `artifacts/macos/.build-number`; retain that file between builds. CI can provide a greater `HVL_BUILD_NUMBER` (1–9999). Failed builds may leave gaps. `CFBundleShortVersionString` stores the release version, `CFBundleVersion` stores the build number, and .NET informational metadata records both the build and Git revision. `Contents/Resources/build-info.json` records the full revision, source tag, UTC build time and whether the working tree had changes. A release tag is created deliberately, never by the build script.

| Dependency | How this package supplies it |
| --- | --- |
| .NET runtime | Self-contained publish; native runtime and managed libraries inside the app |
| Avalonia, LibVLCSharp, SQLite and other NuGet dependencies | Included in publish output; available notices and versions in `Contents/Resources/ManagedNotices` |
| FFmpeg + ffprobe | Executables and transitive dylibs in `Contents/Resources/Native` |
| MKVToolNix | Three command-line tools, dylibs, QtCore framework/resources and translations |
| Native LibVLC 3 | Engine, full plugins/data tree, and referenced frameworks; no VLC GUI installation needed |

`MediaTools` checks `Contents/Resources/Native/bin` relative to the executable before developer Homebrew paths or PATH. Playback honors `HOME_VIDEO_LIBRARY_LIBVLC` first, then the bundled `Native/vlc/lib`, then a system VLC installation. It configures matching plugin/data paths unless the corresponding startup `VLC_PLUGIN_PATH` or `VLC_DATA_PATH` is explicit. For ordinary packaged use, leave those overrides unset. Discovery does not depend on the current working directory or app filename.

`scripts/bundle-macos-native.py` recursively inspects Mach-O load commands, copies the dependency closure, preserves framework/resources and VLC plugins/share, thins universal dependencies to arm64, rewrites non-system load references to relative bundle paths, removes build-machine rpaths and stale plugin caches, and signs native files. It rejects missing arm64 slices, deployment targets above 15.0, unresolved or external non-system dependencies, and broken/escaping symlinks. The final audit covers the .NET publish output too. It does not change the installed Homebrew/VLC files.

Prepared native trees are cached at `artifacts/macos/native-cache/<content-hash>/`. Input hashes cover the exact native binaries, copied resource trees, formula/license metadata, notices and bundling script; cache reuse verifies every output file's hash, mode and symlink target. Upgrading dependencies or changing the bundling script invalidates the cache. Timestamps alone are never trusted. Normal source builds use installed developer dependencies and do not need repackaging. To inspect an existing package:

```sh
python3 scripts/bundle-macos-native.py '/path/Home Video Library.app' --audit
codesign --verify --deep --strict '/path/Home Video Library.app'
bash scripts/smoke-test-macos-package.sh '/path/Home Video Library.app'
```

The smoke test copies and renames the app into a temporary folder, compiles a small harness against the packaged assemblies, then runs it with the **packaged .NET runtime**, temporary working files and a system-only PATH. It uses an explicit temporary catalog and never loads user library settings; setting HOME alone does not redirect .NET's macOS LocalApplicationData folder. It checks the application's actual tool discovery, generates H.264/AAC media, imports it without changing the source, probes/remuxes MKV, round-trips metadata/chapters/JPEGs, and decodes video through the application's LibVLC initializer. It verifies loaded LibVLC/plugin paths from dyld. The shipping app and installed dependencies are untouched; the SDK is needed only to build the test harness.

The manifest at `Contents/Resources/Native/manifest.json` records versions, original binary hashes/load paths and component provenance. Available Homebrew notices, exact formulas, installation receipts, SBOMs and additional upstream license texts accompany it. See [the third-party notice](docs/macos-third-party.txt): this is **not yet a completed redistribution compliance package**. Before distributing to others, assemble exact corresponding sources/build scripts/patches and complete notices and LGPL replacement/relinking information. The FFmpeg build is GPLv3-or-later; the VLC plugins tree must not be described as entirely LGPL. Upstream URLs and version manifests alone do not meet source-delivery obligations.

The script signs every nested Mach-O and framework, then the app, with an **ad-hoc local signature**. This is a local/test build, not a Gatekeeper-ready public release. For public distribution, use a bundle identifier you control, arrange native code in Apple's standard signing locations as needed (the current local package keeps the native tree in Resources), sign with **Developer ID Application**, enable the hardened runtime with the required .NET entitlements, notarize with `xcrun notarytool`, and staple Apple's ticket. Validate on a clean macOS 15 Mac, including launching from Finder, importing, playback, metadata saves and editing. See [Avalonia's signing guide](https://docs.avaloniaui.net/docs/deployment/macos). Self-contained apps also need rebuilding to receive .NET and native dependency security patches.

### macOS Apple Silicon auto-updates (Velopack)

Packaged `osx-arm64` builds support GitHub Releases auto-updates via **Velopack** (`1.2.161`) without changing how FFmpeg, MKVToolNix, or LibVLC are bundled:

- `Program.Main` runs `VelopackApp.Build().Run();` before Avalonia initializes (a fast no-op for `dotnet run` and non-Velopack builds) so Velopack's startup hooks run before AppKit/Avalonia spins up.
- `AppUpdater` checks GitHub Releases on the `osx-arm64` channel once silently at startup (only when running from a Velopack-packaged macOS ARM64 app) and exposes **Current version**, **CHECK FOR UPDATES**, and **DOWNLOAD & RESTART** in **Settings**.
- **Avalonia + Velopack shutdown & threading nuance:** `UpdateManager.ApplyUpdatesAndRestart` exits the process immediately (`Environment.Exit(0)`), which bypasses Avalonia's desktop lifetime shutdown, native LibVLC teardown, hover-strip worker cleanup, and SQLite/library lock release. Instead, `AppUpdater` marshals its busy check and `MainWindowViewModel.RequestCloseAsync()` onto the UI thread (outside the updater lock), arms `UpdateManager.WaitExitThenApplyUpdates(..., silent: false, restart: true)` (which launches `UpdateMac` to wait up to 60 s for the current PID to exit), and then posts `desktop.Shutdown()` onto `Dispatcher.UIThread` so Avalonia, AppKit, and `desktop.Exit` clean up normally before `UpdateMac` swaps the `.app` and relaunches. Restarting is blocked while jobs, library refresh, or unsaved edits are active, and the pending/downloaded release is preserved for retry.
- `scripts/package-macos-velopack.sh` invokes `scripts/package-macos.sh` to assemble and audit `Home Video Library.app` (including `Contents/Resources/Native`), verifies required files, and passes that `.app` bundle directly to `vpk pack --packId HomeVideoLibraryApp --channel osx-arm64 --runtime osx-arm64`. Because native tools rarely change between app updates, subsequent releases produce small delta `.nupkg` patches.
- `.github/workflows/release-macos.yml` runs on `v*.*.*` tags or `workflow_dispatch` with a `version` job (resolves the version and validates its release notes) and parallel `test` (`macos-15` full test suite with Homebrew FFmpeg/MKVToolNix) and `build-macos` (`macos-15` Homebrew FFmpeg/MKVToolNix/VLC 3, macOS-specific media/LibVLC tests, Velopack delta download/pack, codesign verification, and smoke test) jobs, followed by a `publish` (`macos-15`) job that uploads to GitHub Releases only after both succeed. The same workflow then adds the [Windows](#windows-packaging) files. Every release requires `docs/releases/v<VERSION>.md` containing summary text followed by key bullet points (validated fail-fast by `scripts/validate-release-notes.py` and applied to the GitHub Release).

```sh
dotnet tool install --global vpk --version 1.2.161 --allow-roll-forward
bash scripts/package-macos-velopack.sh 0.2.0
```

Set `APPLE_SIGN_APP_IDENTITY`, `APPLE_SIGN_INSTALL_IDENTITY`, and `APPLE_NOTARY_PROFILE` when signing and notarizing a public release so Gatekeeper accepts downloaded updates automatically.

## Windows packaging

The Windows x64 beta is one `Setup.exe` with the app, .NET, FFmpeg, MKVToolNix and LibVLC. Users on 64-bit Windows 10 or 11 install nothing else. With the .NET 10 SDK, Python 3, Git, PowerShell 7.4 or later and `vpk` 1.2.161:

```powershell
dotnet tool install --global vpk --version 1.2.161 --allow-roll-forward
./scripts/package-windows-velopack.ps1                 # Setup.exe, Portable.zip and the update feed
./scripts/smoke-test-windows-package.ps1 -PortableZip artifacts/windows/velopack-releases/HomeVideoLibraryApp-win-x64-Portable.zip
```

The packaging script also runs with `pwsh` on macOS and Linux, where `vpk` cross-packs. That checks the layout, but only Windows can run the result. The version comes from `-Version`, `HVL_VERSION`, a tag on `HEAD`, or `VersionPrefix`, in that order.

`scripts/prepare-windows-native.ps1` downloads the publishers' own builds from versioned URLs, checks each archive's SHA-256 before extracting it, and never runs them. Archives are cached in `artifacts/windows/downloads` and hashed again on every use. To update one, change its version, URL and hash in that script and in [the third-party notice](docs/windows-third-party.txt).

| Installed under `%LocalAppData%\HomeVideoLibraryApp\current` | Contents |
| --- | --- |
| `HomeVideoLibrary.exe` and DLLs | Self-contained .NET publish output |
| `native\bin` | `ffmpeg`, `ffprobe` (9.0.2), `mkvmerge`, `mkvextract`, `mkvpropedit` (103.0) |
| `native\vlc` | LibVLC 3.0.24 and its plugins |
| `soft_oal.dll` | OpenAL Soft 1.23.1; the NuGet package's build needs the Visual C++ runtime, this one does not |
| `licenses`, `build-info.json` | Licence texts, notices and provenance; build identity |

`MediaTools` uses `native\bin` before PATH. Playback honors `HOME_VIDEO_LIBRARY_LIBVLC`, then `native\vlc`, then an installed VLC. An update replaces the whole `current` folder, so the app never writes there: settings and logs are in `%LocalAppData%\HomeVideoLibrary`, and libraries are where the user put them. `app.manifest` must keep declaring Windows 10 support; without it Avalonia cannot create the window LibVLC draws into, and packaging fails if it is missing.

`.github/workflows/windows-build.yml` runs all tests on Windows with the shipped tools, packages the app, runs the shared smoke harness (`scripts/package-smoke`) against the packed files, then installs, starts and uninstalls `Setup.exe`. Pull requests that touch the app or its packaging run it through `windows-pr.yml` and keep the installer as an artifact. Releases run it from `release-macos.yml`: after `publish` has created the release, `publish-windows` adds the `win-x64` files to it with `vpk upload github --merge`, leaving it published or draft as it was. If Windows fails, the macOS release still goes out; fix the cause and re-run the failed jobs. To add Windows to a release that already exists without rebuilding macOS, run the workflow by hand with that `version` and `windows_only`. After adding files to a published release, the workflow redeploys the website. Each platform reads only its own update feed (`releases.osx-arm64.json`, `releases.win-x64.json`).

`scripts/test-windows-installer.ps1` installs and removes the real app, so it refuses to run outside CI without `-Force`.

Still open for the beta: the installer and app are **not code signed**, so SmartScreen warns; there is no Windows on ARM build; and, as on macOS, the notices are not a completed redistribution review (corresponding source for the GPL and LGPL components).

## The library

The window has a collapsible drawer (search, All videos, albums, Settings), a toolbar, a selection bar that appears with a selection, and the shelf. The shelf is one virtualized column of VHS spines, one per row in a centered stack, oldest first, with a month divider before the first tape of each month and a pill pinned at the top that shows the month at the top of the viewport. Each spine shows the video's description or title, falling back to the imported filename. Click a spine to open the video; check its box, or Cmd/Ctrl- or Shift-click, to select. Just imported tapes glow blue until you close the notice that counts them, at the top right of the shelf. Arrow keys move between tapes, Space toggles the focused tape and Enter opens it. Layout, sizes and the full shortcut table are in [DESIGN.md](DESIGN.md).

The two keys beside **IMPORT VIDEOS** switch between this stack and the **shelf** view, which is the default and fits more tapes: they stand upright side by side, with label-maker dates on the board below. Click a tape there (or press Enter) to take it out and turn it horizontal; then scrub it or click it to open, or click beside it (or press Esc) to put it back. The choice is remembered in the app's settings.

Move the pointer along a spine to scrub through a preview of the video above the pointer. The previews are pre-built hover strips: for each video a low-priority background task captures 20 small frames, one for each twentieth of the video, into `.cache/strips/`. A strip is keyed by the file's media identity, so a metadata save keeps it and a changed file builds a new one. Strips build while a tape is hovered or, when the app is otherwise idle, in the background (not while jobs run); a tape whose strip is not ready yet shows "Preparing preview". Strips are a cache: nothing is written into the MKV, and the thumbnails you choose in the FRAMES tab are not used on the shelf.

## Albums and search

Select videos, then choose **NEW ALBUM** (Cmd/Ctrl+N) in the selection bar to create an album with them, or **ADD TO ALBUM** to add them to an existing one. The **+** key beside ALBUMS in the drawer creates an empty "New album" and opens its name for editing; rows also rename with F2 or from their context menu (Rename, Add selected videos, Delete album). Drag selected tapes onto an album row to add them. Deleting an album never deletes videos.

Open an album and choose **ADD VIDEOS…** to switch the shelf to the videos not already in it. Select some and choose **ADD n**, then **DONE**. **REMOVE FROM ALBUM** removes membership only.

The drawer's search box (Cmd/Ctrl+F; Esc clears it) searches titles, descriptions, video tags, the recording year shown on the shelf, and chapter titles, descriptions and tags, in memory over the library model, within the current album when one is shown. Words match case- and diacritic-insensitively as word prefixes and all must match; if nothing matches, the words are retried as substrings. `"a phrase"` matches as a substring and `tag:name` or `tag:"two words"` requires a video or chapter tag. Type `1998` to find that recording year, or combine it with other terms such as `1998 birthday` or `1998 tag:family`. Results are oldest first. A tape whose chapter matched shows a "▸ 12:34 · title" line that opens the video at that chapter.

## Deleting videos

**Move to Trash** (selection bar, context menu, the video page's More menu, Delete or Backspace in the library, ⌘⌫ or Ctrl+Delete anywhere on the shelf) asks first, then moves the MKV files to the system Trash (Recycle Bin on Windows) in a background job. Inside an album, Delete only removes videos from the album. To undo, restore the file from the Trash and import it again: it comes back with its title, date, description, tags and chapters, which live in the MKV, but **not with its albums**, which live in the library database. Libraries on network shares or removable drives have no Trash; the app then asks separately before deleting those files permanently. A video whose file has gone missing offers **Remove from library** instead.

When a library opens, background jobs (in slices, so your own edits and trashes go between them) write the title and recorded date into older videos that only had them in the database, so a video file moved out of the library still describes itself. Only missing tags are added; nothing else in the file changes, and videos imported by this version are never touched. Once every video has been checked, the library records it in `.cache/identity-backfill.done` and the jobs stop appearing.

## Video page

Click a tape (or press Enter) to open its page: the video and a transport deck styled like a VCR (scrub bar, track search, rewind and fast-forward, LCD time and total, MOMENT, volume, fullscreen), and an inspector on the right that can be hidden (Cmd/Ctrl+\) and resized. The toolbar has **LIBRARY** (Esc), an UNSAVED light, **REVERT**, **SAVE**, and a **More** menu (Add to album, Show file location, Move to Trash).

Hovering the scrub bar shows a tooltip above it with the chapter title, time and a frame; chapters appear as marks on the bar. Fullscreen (F) hides the toolbar and inspector; the deck's controls are drawn by a transparent native window over the video, and hide after 2.5 s without pointer movement while the video plays.

The inspector's tabs switch with Cmd/Ctrl+1 to 5:

- **INFO**: title, description, optional recording date (`1997`, `1997-07` or `1997-07-03`), file details and the albums the video is in.
- **CHAPTERS AND MOMENTS**: press **C** to add a chapter or **M** (or MOMENT) to add a moment at the playhead; its row opens in place with the title focused. Click a chapter or moment title or time to seek there while preserving playing/paused state. Use Edit (or F2) to open its editor (one row open at a time; Esc collapses it). Each row has Edit and Remove (Delete) keys; no separate play key. Moments show only Time and Set time; chapters have start/end playhead and boundary controls. Enter commits and collapses a moment title, while chapter titles stay open.
- **TAGS**: video tags as chips with suggestions from the rest of the library, and the chapter tags in use, each linking to its chapter.
- **FRAMES**: **CAPTURE** (Shift+C) chooses the frame at the playhead as one of up to twenty thumbnails stored in the MKV; trims, splits and merges carry them along. Click one to play from it.
- **EDIT**: trim, remove a part, or split (below).

Transport keys: Space or K play/pause; Left/Right seek 5 s (Shift: 1 s); J/L seek 10 s; Home/End; [ and ] (or Page Up/Down) previous and next chapter; Up/Down volume; 0 mute; F fullscreen. I and O set the in and out points for a trim or removal.

Nothing is written until **SAVE** (Cmd/Ctrl+S): it embeds the edited text, chapters and chosen frames in the MKV, verifying the result and rolling the file back on failure. On Windows, playback is released during the save. **REVERT** discards the edits. Leaving the page or closing with unsaved changes asks whether to save, discard or keep editing; errors keep the edits. SAVE is unavailable while an edit job is reading the video, and if the file changes outside the app the page says so and SAVE keeps your version.

Playback uses the embedded **LibVLC 3 native engine** through LibVLCSharp; installing or launching the VLC desktop app is not a product requirement. Deployments can bundle a matching native runtime and its plugins. For local development:

- Set `HOME_VIDEO_LIBRARY_LIBVLC` to the native library directory for the app's architecture. On Windows this folder contains `libvlc.dll`, `libvlccore.dll`, and a `plugins` directory; distribute the native runtime alongside the app or point to an existing matching runtime.
- On macOS, an explicit runtime path takes precedence. Otherwise the app uses its bundled `Contents/Resources/Native/vlc/lib`, then `/Applications/VLC.app/Contents/MacOS/lib` when present. It discovers the matching sibling/nested plugins directory before initializing native LibVLC. Existing startup `VLC_PLUGIN_PATH` values are respected.
- On Linux, install your distribution's LibVLC 3 engine and video/audio plugins, or set the explicit native directory for a bundled runtime. `VLC_PLUGIN_PATH` can identify a nonstandard plugin directory.

Missing/incompatible runtimes produce an actionable message in the player; importing and embedded metadata remain available. See [VideoLAN's LibVLCSharp requirements](https://docs.videolan.me/libvlcsharp/docs/getting_started.html) for native deployment requirements. Native video occupies its own surface, so Avalonia content cannot draw over it; the fullscreen controls and the scrub bar's tooltip are native windows (see [DESIGN.md](DESIGN.md)), following the [Avalonia integration guidance](https://github.com/videolan/libvlcsharp/blob/3.x/src/LibVLCSharp.Avalonia/README.md).

Native playback was smoke-tested on macOS ARM64; Windows/Linux runtime and window integration still need platform verification.

## Trim, remove, split, and merge

The **EDIT** tab (or **EDIT** in the selection bar, with one video selected) edits the open video. Three cards at the top choose the mode: **TRIM**, **REMOVE** or **SPLIT**. Trim and remove share the in and out points, so switching between them keeps the marked range. **MERGE** (Cmd/Ctrl+Shift+M, with two or more selected) opens the Merge page. Neither modifies the originals: each produces new library videos.

- **Trim**: set in and out points at the playhead (I, O) or type them as `h:mm:ss.fff`; the range must be at least 0.1 s. **PRECISE** (on by default) cuts at the exact frames by re-encoding only the frames between each cut and its nearest keyframe and copying the rest (matching the source's profile, pixel format and colour); sources where that cannot be done safely fall back to keyframe cuts, as does turning PRECISE off. A keyframe cut snaps outward to the nearest keyframes, so nothing requested is lost.
- **Remove** takes out the part between the in and out points (a camera left running in its bag) and joins what is before and after it into one new video. The timeline strikes the range out in red, and **PREVIEW** plays a few seconds up to the cut and straight on after it. With only one point set, the range runs to that end of the video. PRECISE works as for a trim. A keyframe cut snaps inward, so nothing outside the range is lost; it needs a whole group of frames inside the range. Where a source allows only keyframe cuts and has open-GOP keyframes (some camcorders), the picture may hold for up to about half a second at the join. Videos with an unusual track (ALAC, TTA or WavPack sound, WebVTT or image subtitles) are only cut at keyframes, and a part cannot be removed from their middle; the plan names the format.
- **Split** at the playhead saves two videos. It is always lossless, at the keyframe nearest the playhead.
- **Merge** joins the clips in the order you arrange (Move up/down, Alt+Up/Down). Clips whose video and audio formats agree are joined without re-encoding. Otherwise the clips that differ are re-encoded to the format of the others (H.264 or HEVC at CRF 18, scaled down or padded to the target size without enlarging, at the target frame rate), and clips without sound receive silence. Clips with WebVTT subtitles are only merged when they can be joined without that; otherwise the plan names the format.

Before any work starts, a plan is computed from the actual file and shown live. The commit button reads **SAVE** when no picture needs real re-encoding (a stream copy, including a precise cut that re-encodes only the frames at the cuts), and **RENDER** when it does (no keyframe inside a trimmed range, or a merge clip that must be converted). The info button next to it says in plain words what will happen and why, including the snapped range and any fallback.

The edit runs as a **render job** in the Activity drawer. Render jobs (edits, Trash moves, the identity backfill) run one at a time in the order started; the others show as "Queued (#n)" with a cancel key, and imports run in a separate lane alongside them. A finished job has **OPEN** for its output, and a chime plays when button sounds are on. Keep using the app meanwhile; closing the window asks first. Cancellation or failure removes every uncommitted output; a successful edit publishes all its outputs in one catalog transaction.

Single-source edits keep every track, track tag and attachment from the original (edits that copy the sound separately, described below, do not keep foreign track tags). Title, description, tags, recording date, chapters and chosen thumbnails are rewritten on the new timeline: ranges are intersected with retained footage and both timestamps shift; a chapter whose middle is removed stays one chapter; moments use the half-open retained interval so a moment at a split belongs only to the second output. Merged clips with a leading range gap receive a chapter named after the clip. mkvmerge cuts the whole file where it can. Otherwise (a precise cut, a removal, or FLAC sound, which mkvmerge refuses to split) the picture is cut on its own (H.264 and HEVC as raw pieces with their own frame times) and ffmpeg copies the sound and subtitles onto its timeline, so a late or broken track never moves the picture. Outputs are staged and validated (track layout, length, and a decode around every cut or join) before publication.

Run focused editing tests with `dotnet test tests/HomeVideoLibrary.Tests --filter FullyQualifiedName~ClipEditing` (and `~EditPlanning` for the planner).

## Embedded metadata service

Install MKVToolNix (`brew install mkvtoolnix` on macOS) for the metadata service. Packaged macOS builds include its tools; source builds discover them on PATH or in the standard macOS Homebrew directories; `MediaTools` also allows explicit executable paths.

`MatroskaMetadataService(catalog, tools)` implements `IVideoMetadataService`:

- `ReadAsync(video)` reads the MKV's title, description, repeated keyword tags, recorded date, default edition's top-level chapters, chapter descriptions/tags, and chosen JPEG attachments.
- `CaptureThumbnailAsync(video, position)` extracts a JPEG into disposable cache and returns its ID, timestamp, and image path. It does not write the MKV; callers can use it for previews or explicitly include the image in a later save.
- `SaveAsync(video, metadata)` edits the standard Matroska tags, chapters and attachments in place with `mkvpropedit` (which rewrites only metadata elements), rereads and verifies the result, and restores the original metadata if verification fails. The metadata model accepts up to twenty timestamped thumbnails and unique nonzero chapter UIDs.

Descriptions, titles, tags, recording dates, chapter UIDs/text/tags, JPEGs, and the versioned thumbnail timestamp/hash manifest are embedded in MKV. No SQLite record is needed to recover them. Unknown tags, other editions, nested chapter content, and external attachments are preserved. The editing model exposes the default edition's top-level chapters; removing a chapter that contains nested external chapters is explicitly refused. Files with unsupported structures fail safely instead of silently dropping data. Per-file reads and writes are serialized within the application; external programs should close a file before saving metadata.

Run only metadata service boundary tests with:

```sh
dotnet test tests/HomeVideoLibrary.Tests --filter FullyQualifiedName~MetadataTests
```

## Structure

- `src/HomeVideoLibrary.Core`: domain types independent of UI and persistence.
- `src/HomeVideoLibrary.Infrastructure`: database, file, and media implementations (import, metadata, editing, search, Trash).
- `src/HomeVideoLibrary.UI`: the VCR-styled component library and theme tokens, with no dependency on the app.
- `src/HomeVideoLibrary.Gallery`: a showcase of every control in every state (`dotnet run --project src/HomeVideoLibrary.Gallery`).
- `src/HomeVideoLibrary.Desktop`: Avalonia views, view models, playback and application composition.
- `tests/HomeVideoLibrary.Tests`: behavioral tests for services and view models.
- `tests/HomeVideoLibrary.UI.Tests`: component-library tests.
- `tests/HomeVideoLibrary.Desktop.UiTests`: headless tests of the app's views.

Follow [CODING_STANDARDS.md](CODING_STANDARDS.md). Original source videos are preserved; content metadata belongs in MKV, while SQLite owns catalog locations and albums.

## Catalog schema and EF Core migrations

EF Core owns schema migrations and runtime catalog, album, cache and import persistence through DbSets. SQLite connection PRAGMAs and read-only schema/history inspection remain explicit SQL. The migration chain starts with `InitialCreate`; subsequent generated migrations add library naming and deletion history. There is no automatic upgrade path for pre-release development catalogs without valid EF history. Create a fresh library directory for development. Keep an old catalog with its original app if its data matters; **the album database is not disposable**. Albums and memberships cannot be reconstructed from MKV metadata. Initialization never deletes, stamps or recreates an unsupported database, and never modifies MKVs.

Restore the pinned local tool before working on schema changes:

```sh
dotnet tool restore
```

Edit `LibraryDbContext` mappings, then generate and review the migration, designer and snapshot together (use an absolute scratch path on your machine):

```sh
dotnet ef migrations add DescribeTheChange --project src/HomeVideoLibrary.Infrastructure --output-dir Migrations -- --database-path /tmp/hvl-schema-development.sqlite3
dotnet ef migrations has-pending-model-changes --project src/HomeVideoLibrary.Infrastructure -- --database-path /tmp/hvl-schema-development.sqlite3
```

The factory requires an explicit absolute database path and never selects a user's library by default. Migration generation does not initialize that path. Do not use `EnsureCreated`, manual schema SQL, `user_version`, or hand-maintained schema versions. Keep the model, generated migrations and snapshot in sync; the catalog migration tests also check for pending model differences. Initialization uses `MigrateAsync` without an enclosing caller transaction, applies local WAL or network DELETE journal policy before migration work and reapplies it afterward. Empty EF bookkeeping left by an interrupted first migration is retryable. EF owns migration locking; caller cancellation is passed through without custom lock checks, timeouts or repairs. See [the accepted scope and verification](docs/ef-core-migration-spec.md).

### Chapters and Moments timing

Chapters store explicit start/end timestamps; moments have equal timestamps and a white dot on the timeline. Older start-only entries read as moments and gain an explicit equal end on their next save. C creates a chapter ending at the earliest of ten minutes later, the clip end, or the next range; M creates a moment. Moments never shorten ranges. SET END TIME edits the selected entry after seeking: equal start/end converts to a moment, later end converts to a chapter. Range insertions shorten a preceding overlap; moving a range retains its end and rejects a start at or after it. Deletion leaves gaps. External overlaps remain visible and must be resolved before saving chapter changes; unrelated video metadata saves preserve them. Shift+C still captures a frame; typing in text fields suppresses C/M shortcuts.

Chapter list icons retain the yellow bookmark; moments use a white dot. Direct dot hover takes priority over the chapter. The timeline retains its original red played fill/glow, chassis track, and segment styling, with playback progress even when there are no ranges.

Start and end times are read-only with millisecond precision. SET START TIME and SET END TIME use the playhead. The separate left-arrow key beneath the start row uses the previous range's end (or clip start); the right-arrow key beneath the end row uses the next range's start (or clip end). Moments never constrain these boundaries. Invalid moves, duplicate timestamps, and starts at or beyond their own range end disable the corresponding action. Moving a moment's start moves both timestamps; setting its end later converts it to a chapter. These keys use the existing outlined tactile VCR styling.
