# Performance mode

Open a song or setlist and choose **Start performance**. Empty sets cannot start. If a set refers to missing songs, ChordKeep shows the number missing and asks before skipping them. Each occurrence of a repeated song keeps its own scroll position.

## Reading and navigation

- Use **Previous** and **Next**, swipe horizontally, or use the left and right arrow keys. Navigation stops at either end of a set. Standalone songs hide setlist navigation.
- Choose **Play** to start scrolling. Press Space with the sheet focused to pause or resume. Touching or manually scrolling the sheet, changing songs, opening settings or leaving the foreground pauses scrolling. Returning leaves it paused.
- Open **Display settings → Sheet** to transpose, reset, change font size (10–24), toggle two columns or choose one of five scroll speeds. Speed stays on this device. Transposition, font size and columns are saved with the song and shared by its duplicate entries.
- Use **Close**, Escape or Android Back to dismiss settings. Escape or Back again exits the performance. Tab stays inside the active dialog. Short windows scroll the settings vertically.
- The reader preserves line breaks and clips long lines. Check the longest line before starting and reduce the font size or switch to one column if necessary.

## Live controls

Open **Display settings → Live controls**. Only available controls appear. Full screen, second screen and automatic advancement start off each time.

| Control | Behavior |
| --- | --- |
| Pedal keys | For a keyboard-emulating pedal, select Page Up / Page Down or Up / Down for previous and next. Left / Right always work. ChordKeep remembers the choice on this device. Held keys, modified shortcuts and presses while settings are open do not turn songs. |
| After scrolling | **Stop** is the default. In a set, choose a delay of 3, 5 or 10 seconds. After Play reaches the bottom, a countdown offers **Cancel**. Pausing, manual navigation, sheet input, opening settings or leaving the foreground also cancels it. The next song opens paused. Songs that already fit, manual scrolling and the last song never start a countdown. |
| Full screen | Hides the Windows frame or Android system bars where supported. Browser preview uses the browser's fullscreen feature when available. |
| Second screen | Available in the native app. Connect one extended Windows monitor or one Android presentation display. Multiple eligible destinations are ambiguous, so the app leaves output off. The main reader remains usable if no suitable screen is available. |

**Check the audience and the connected display before enabling Second screen.** The output includes the current title and the full rendered sheet, including lyrics and notes. It uses large, single-column plain text. It follows the local scroll percentage, so line positions can differ between screens. The audience view has no editing controls, account information or other library entries. Ordinary OS screen mirroring is controlled separately by the device.

The native app requests screen-awake only during a foreground performance. Backgrounding, exit and disposal release the request and end native display output. Re-enable screen options explicitly after returning. If the selected external screen disconnects, check the connection and switch output on again.

## Storage and synchronization

Entry flushes outstanding local writes, reads SQLite and copies the set order and required song fields into memory. It works offline and does not wait for a cloud refresh. Restarting the app returns to the normal reader.

Event-driven synchronization continues in storage. Downloaded edits, removals and reordering stay out of the active performance. On exit the latest library opens at the current song, its setlist, or Home if both were removed.

`LocalLibraryStore.PatchSongDisplayAsync` reads the current song inside a SQLite transaction. It writes only changed display data, the update time and the pending upload. Editorial content, history and unknown metadata are preserved. A deleted song receives session-only adjustments. Failed saves appear in settings and again on exit if unresolved. Font size uses the existing extension fields (`extra_json` locally and `extra_fields` remotely). No schema migration is required.

## Verification

Run the Core, Shared, Native and Supabase tests, then `node --test tests/bridge-tests.cjs tests/performance-tests.cjs`. Serve the repository on loopback and open `tests/ui-performance.html`, optionally with `?theme=light`. The fixture uses shipped markup and scripts, disposable data and a simulated native boundary.

For physical acceptance, test on both native targets with a disposable set and a connected display.

1. Check that the screen stays awake, pairing works with the pedal's actual key codes, one press moves once and holding a switch cannot skip a song.
2. Enable full screen and external output. Check title, transposed text, font, long lines, resumed scroll position and absence of account or library controls. Disconnect the display and verify the sheet disappears. Reconnect and confirm output requires an explicit action. Check that multiple eligible screens prevent opening.
3. Start and cancel a countdown, then let it finish once. Verify the next song is paused. Repeat with suspension during the countdown.
4. Check Android Back, touch and rotation, and Windows focus and presenter restoration. Background and exit with both screen options on. Verify the audience view closes, system controls return, and normal screen timeout resumes.
