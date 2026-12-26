# ChordKeep — .NET MAUI Blazor Hybrid

[Scan handwritten chord sheets](docs/handwriting.md) in the native apps with **Add a song → Scan sheet**. Review the page and correct the text before saving. Recognition works offline, with optional local examples per writer. The [learning dashboard](docs/handwriting.md#learning-dashboard) tracks saved corrections, how often you keep suggestions and estimated accuracy over time.

[Performance mode](docs/performance-mode.md) provides a focused live reader for songs and setlists, with a stable session, saved display settings, keyboard pedal controls, optional timed advancement, full screen and native second-screen output.

**ChordKeep** is a RUACH product for keeping chord sheets and arranging setlists, formerly named Chord Library. The approved Royal Folio crown-and-musical-folio emblem is its distinct app logo. See [identity and upgrade compatibility](docs/identity.md) and [platform asset kit](branding/chordkeep/README.md).

Windows and Android native app mirroring louieje-g/chordlibrary at commit `230ad36e863f3175438a92520b3a567d516c2afe`.

The original HTML, CSS, icons and chord-sheet interaction engine are retained in a shared Razor component. MAUI hosts it in BlazorWebView; C# provides durable offline storage, validated migration, Supabase authentication and conflict-aware synchronization. This is a native MAUI application with bundled assets, not a browser shortcut to the old website.

## Open or run

For installable packages, use **Actions → Release packages → Run workflow**. It creates a draft release with a Windows installer and signed Android APK. See [release setup and distribution](docs/releases.md) for signing, downloads and updates.

Open `ChordLibrary.slnx` in Visual Studio with the .NET MAUI workload. Select `ChordLibrary.Native` and Windows Machine or your Android device.

```powershell
# Windows
 dotnet build src/ChordLibrary.Native/ChordLibrary.Native.csproj -f net10.0-windows10.0.19041.0
# Android debug APK
 dotnet build src/ChordLibrary.Native/ChordLibrary.Native.csproj -f net10.0-android
# Shared UI preview, local development only
 dotnet run --project src/ChordLibrary.Preview --no-launch-profile
```

The preview binds only to `http://127.0.0.1:5288`. It uses the same Razor/JS/CSS and Core services, with a separate `.local/preview-library` folder. Native features (secure storage, file sharing, Android live QR scanning and image import and Google callbacks) belong to the MAUI host. Preview credentials exist only in its circuit memory; the preview is not intended for hosting.

Native Windows output is under `src/ChordLibrary.Native/bin/Debug/net10.0-windows10.0.19041.0/win-x64/`. The signed **development** Android APK is `src/ChordLibrary.Native/bin/Debug/net10.0-android/com.louiejeg.chordlibrary-Signed.apk`; this build is also copied to `artifacts/packages/ChordKeep-Android-debug.apk`. Android assemblies are embedded so the APK does not depend on Visual Studio fast deployment. Android release publishing requires your own signing identity. Windows needs WebView2 and the MAUI Windows runtime dependencies.

## Supabase and existing data

The public connection you supplied for project `ykfmjwlouvbapzqlqczw` is bundled in `src/ChordLibrary.Shared/Assets/supabase-public.json`. It contains only the project URL and publishable key. Backend configuration is internal; Account & sync does not expose connection settings to users. Native refresh tokens are kept in MAUI SecureStorage; they never enter JavaScript, export files, or the library JSON.

The approved schema and Windows/Android redirect URLs are installed in your project; hosted access-isolation and conflict checks passed. The app offers Google sign-in only. Google provider enablement and the authorization redirect were verified on October 4, 2026; follow [Supabase setup](supabase/README.md) for provider settings. Email/password, signup confirmation and recovery controls are not exposed in the app. Each Supabase project and account has a separate durable local store; logging in never silently uploads guest data.

1. In the existing Firebase app, sign in and wait for sync, then choose **Export Data**.
2. In the native app, choose **Continue with Google** and sign in with your Google account.
3. Choose **Import Data**, select the full JSON backup, review the counts, and confirm.
4. Use **Account & sync → Sync now** and verify another signed-in device receives the library.

Version 1 `playlists`, version 2 `setlists`, legacy text IDs, ordered song references, chord text, timestamps, transpose settings and extra JSON fields are preserved. Imports merge by ID and newer update time. Invalid files fail before changing saved data. Single-song JSON and original QR payloads are also supported. On Android, Add song → QR code opens a live scanner with a Choose QR image option for files/screenshots, even when camera permission is denied. QR import is hidden on Windows and in the browser preview; QR sharing remains available. QR sharing intentionally contains chords with lyrics stripped, matching the source; full JSON is the lossless migration format.

Full exports use compact UTF-8 JSON. A backup may contain up to 26,214,528 bytes, allowing the 25 MiB library plus 128 bytes for the wrapper. The combined normalized library must still fit its storage limit. See [backup compatibility](docs/data-compatibility.md) for the limits and legacy formats.

Supabase uses relational PostgreSQL storage: `songs` and `setlists` have typed columns, and `setlist_songs` stores ordered memberships with foreign keys. Dates become `timestamptz` values. The old JSON shape is accepted by the importer and reconstructed for exports/API compatibility; complete Firestore-style documents are not the active database storage. See [data mapping](docs/data-compatibility.md#postgresql-storage-after-import).

Firebase credentials are not part of the old export. Existing users sign into Supabase again, then import their library. The repository contains no private user songs. No real user's library has been migrated just by building this app.

## Local song history and sync status

Open a song's **More → Song history** menu to preview and restore previous title, artist and chord-sheet versions. Up to 30 previous versions are retained per song in the current device/profile's SQLite database. History begins with future saved changes; it cannot reconstruct earlier edits. Display-only changes do not create versions. Restoring creates a fresh pending edit, preserves current display settings, and keeps the replaced content in history. Latest-update-wins still applies when that edit syncs.

History is local only: it is not synced, included in JSON exports, or a substitute for backups. Deleted songs have no history-browser entry; restoring a song deleted during review is rejected. Reimporting the same song ID makes retained versions accessible again.

The account menu and **Account & sync** show pending counts, offline/syncing/attention states, and the last successful cloud check. "Up to date at last check" describes the last observation, not continuous monitoring. Startup, resume, reconnect, saved edits and manual refresh remain the only sync triggers; no interval polling is added.

## Offline and conflicts

Changes are saved transactionally to an account-specific SQLite database before cloud synchronization. Songs, setlists, ordered membership, preferences and sync metadata use relational tables, and only changed rows are written. Existing JSON profiles migrate automatically on first access; their original files and backups are preserved. Pending edits/deletions survive restarts and connection failures. Sync is requested immediately after startup, returning to the app, reconnecting to the Internet, or saving/importing local changes. The header's Refresh library button also requests a sync and shows progress. There is no periodic cloud polling: while you remain in the app, use Refresh library to check for changes from another device. Requests are serialized and bursts coalesce, retaining a follow-up for edits made during a sync. Each account/project keeps separate song and setlist download checkpoints. After the initial download, only records with newer server revisions are fetched, including deletions. Existing profiles without checkpoints need one baseline download after upgrading; subsequent syncs are incremental, including after a restart. Upload acknowledgments never advance download checkpoints, so another device's intervening changes cannot be skipped.

Download pages of up to 500 records are merged in one local transaction with their checkpoint, reading and validating the library once per page instead of once per record. Upload acknowledgments are committed in groups of up to 50 and at the end of each collection, preserving edits made while requests are in flight. Only changed SQLite rows are written; no database migration is required. Interrupted or invalid download pages leave their checkpoint unchanged and are fetched again safely.

Active library HTTP requests retry transient connection failures, timeouts, HTTP 408/429 and selected 5xx responses at most twice, with 1/3-second backoff. Retry-After is honored up to 30 seconds; longer server delays leave the operation pending for the next normal trigger. This is bounded recovery of an active request, not interval polling. Authentication/permission errors and record validation errors are not retried by that policy. Account identity is checked before every retry. Confirmed record-level constraint/validation failures stay pending while independent valid uploads continue; Account & sync identifies up to three affected item names. Invalid downloaded data is not skipped, since advancing past it could permanently lose changes.

The most recently updated song or setlist wins automatically, using its `updatedAt` Unix-millisecond timestamp for both edits and deletions. Equal timestamps keep the cloud version; there are no conflict prompts. Device clocks should be set automatically. A stale/equal local edit may fetch that one record to restore the cloud copy. Revision checks still protect against changes arriving during an upload, with bounded automatic retries and durable pending changes for the next sync. Active editor contents are not refreshed mid-edit. Sync updates the displayed library only when its contents or settings have changed. Songs, setlists and recent items are reconciled by ID: existing rows stay in place, changed text is patched, and additions/deletions affect only their rows. Background updates preserve scroll anchors and keyboard focus, do not replay entrance animations, and leave an unrelated open chord sheet untouched. Selected-song changes patch its content while retaining scroll; setlist changes keep navigation aligned. Displaying downloaded updates waits for edits, open dialogs, undo windows and active setlist drags; releasing those guards delivers the saved updates without another network poll. Empty syncs and upload acknowledgments are silent. A polite screen-reader status announces a batch of actual library changes.

Deleting a song removes its occurrences without changing the setlist's authored time. Sync checks the current cloud list before publishing a cleanup, preserves newer edits and deletions, and rechecks song changes when a restoration could have arrived mid-sync. Undo of a song deletion, setlist deletion or accepted transposition is saved as a fresh edit. Undo preserves subsequent edits and leaves an active draft open.

Account changes clear prior drafts, hidden content, selections and undo actions. Source transposition, layout, search, setlist editing/reorder/navigation, auto-scroll, theme and notation are retained. See [feature parity](docs/feature-parity.md) and [backup compatibility](docs/data-compatibility.md) for deliberate fixes and platform differences.

## Validation

```powershell
./scripts/verify.ps1
```

Tests cover original export compatibility, atomic storage and account boundaries, multi-device conflict cases, real-shaped Supabase HTTP requests through fake handlers, token rotation, PKCE/recovery, pagination, chord/QR logic and JS persistence retries. Supabase SQL/RLS tests are in `supabase/tests/rls_and_revisions.sql` and must be run against an authorized development database.

See `docs/validation.md` for observed build, browser and hosted results. No store release or device testing should be inferred from compilation alone.

The approved RUACH interface is implemented with local Inter/Manrope fonts and shared light/dark styling. Royal Folio retains the approved proposal placements; the top-bar icon is hidden when viewing or editing a song/chord sheet. See the [implemented UI reference](docs/branding-review/index.html).
