namespace ChordLibrary.Core.Supabase;

public sealed record LibrarySyncConflict(PendingLibraryChange Local, RemoteDocument Remote);
public sealed record LibrarySyncIssue(string Collection, string Id, string Code, string DisplayName);
public sealed record LibrarySyncResult(int Pulled, int Uploaded, IReadOnlyList<LibrarySyncConflict> Conflicts, int Remaining = 0)
{
    public IReadOnlyList<LibrarySyncIssue> Issues { get; init; } = [];
}

/// <summary>Explicit account-scoped synchronization. Network errors never clear pending edits or tombstones.</summary>
public sealed class LibrarySyncCoordinator(LocalLibraryStore store, SupabaseDataClient remote, SupabaseAuthClient auth)
{
    // Setlist memberships reference song rows. Keep both download and upload passes in this order,
    // including when a setlist entered the local pending queue before its referenced song.
    private static readonly string[] CollectionsInDependencyOrder = ["songs", "setlists"];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<LibrarySyncResult> SyncAsync(string profileId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = await auth.GetSessionAsync(cancellationToken).ConfigureAwait(false);
            var owner = session.User.Id;
            if (!string.Equals(profileId, "user:" + owner, StringComparison.Ordinal))
                throw new InvalidOperationException("Only the signed-in account's local library can sync. Import guest data explicitly first.");
            var pulled = 0;
            var cursors = await store.ReadDownloadCursorsAsync(profileId, cancellationToken).ConfigureAwait(false);
            var previousListCursor = cursors.GetValueOrDefault("setlists");
            // Bound extra reads shared by all repairs in this pass, even under continuous writes.
            var repairReadsLeft = 5;
            async Task<bool> PullAsync(string collection, bool verifyingRepair = false)
            {
                if (verifyingRepair && repairReadsLeft == 0) return false;
                await foreach (var page in remote.PullPagesAsync(collection, cursors.GetValueOrDefault(collection),
                    cancellationToken: cancellationToken, expectedOwner: owner).ConfigureAwait(false))
                {
                    EnsureAccount(owner);
                    await store.MergeSyncBatchAsync(profileId, page, cancellationToken).ConfigureAwait(false);
                    cursors[collection] = page[^1].Revision;
                    pulled += page.Count;
                    if (verifyingRepair && --repairReadsLeft == 0) return false;
                }
                if (verifyingRepair) repairReadsLeft--; // Final empty page.
                return true;
            }
            foreach (var collection in CollectionsInDependencyOrder)
                await PullAsync(collection).ConfigureAwait(false);

            // Revisions for both collections share one ordered sequence per owner. The first
            // song pass covers lists from the previous sync, but a device can restore a song
            // and its list between reads. Never publish a cleanup based on that stale deletion.
            var songsCheckedThrough = Math.Max(previousListCursor, cursors.GetValueOrDefault("songs"));
            async Task<PendingLibraryChange?> MergeForUploadAsync(PendingLibraryChange attempted, RemoteDocument? current)
            {
                if (current is null || current.Revision < attempted.ExpectedRevision)
                    throw new InvalidOperationException("Could not confirm the latest library revision. Refresh to retry.");
                Task<PendingLibraryChange?> MergeAsync() => store.MergeSyncRemoteAsync(profileId, current.Collection,
                    current.Id, current.Payload, current.Deleted, current.Revision, ct: cancellationToken);
                var pending = await MergeAsync().ConfigureAwait(false);
                // Cloud wins ties. An equal-time pending list after reconciliation is a new
                // membership repair. Explicit user edits retain ordinary conflict handling.
                if (pending is null || current.Collection != "setlists" || current.Deleted || pending.Deleted
                    || current.Revision <= songsCheckedThrough
                    || LibraryValidation.Modified(pending.Payload) != LibraryValidation.Modified(current.Payload))
                    return pending;

                // Read the unobserved song delta to an empty page. A later edit can push the
                // restored song past the list's revision. If too busy, keep the repair pending
                // for the next normal sync. Durable cursors advance only on committed pages.
                var before = pulled;
                var verified = await PullAsync("songs", verifyingRepair: true).ConfigureAwait(false);
                EnsureAccount(owner);
                if (before != pulled) pending = await MergeAsync().ConfigureAwait(false);
                if (!verified) return null;
                songsCheckedThrough = Math.Max(current.Revision,
                    Math.Max(cursors.GetValueOrDefault("songs"), cursors.GetValueOrDefault("setlists")));
                return pending;
            }

            var uploaded = 0;
            var issues = new List<LibrarySyncIssue>();
            var acknowledgments = new List<LocalLibraryStore.SyncAcknowledgment>();
            async Task FlushAcknowledgments()
            {
                await store.AcknowledgeBatchAsync(profileId, acknowledgments, cancellationToken).ConfigureAwait(false);
                acknowledgments.Clear();
            }
            foreach (var collection in CollectionsInDependencyOrder)
            {
                // Song downloads or upload conflicts can repair setlist memberships. Read their queue
                // after songs finish, and always upload referenced songs before their setlists.
                var queue = await store.ReadUploadQueueAsync(profileId, collection, cancellationToken).ConfigureAwait(false);
                try
                {
                    foreach (var change in queue.PendingChanges)
                    {
                        try
                        {
                            PendingLibraryChange? pending = change;
                            var key = collection + ":" + change.Id;
                            if (pending.ExpectedRevision is not null && (!queue.RemoteModified.TryGetValue(key, out var knownTime)
                                || LibraryValidation.Modified(pending.Payload) <= knownTime))
                            {
                                // An older/equal local timestamp can conflict even when the revision matches.
                                // A membership repair keeps the authored timestamp. Merge the actual cloud
                                // list first, then upload only if it still references deleted songs.
                                var current = await remote.GetAsync(collection, pending.Id, cancellationToken, expectedOwner: owner).ConfigureAwait(false);
                                EnsureAccount(owner);
                                pending = await MergeForUploadAsync(pending, current).ConfigureAwait(false);
                            }
                            // Concurrent writers may race again. Bound this pass; the durable pending queue
                            // retries on the next sync without prompting or reporting it as fully synced.
                            for (var attempt = 0; pending is not null && attempt < 5; attempt++)
                            {
                                EnsureAccount(owner);
                                var result = await remote.ApplyAsync(pending.Collection, pending.Id, pending.Payload, pending.Deleted,
                                    pending.ExpectedRevision, cancellationToken, expectedOwner: owner).ConfigureAwait(false);
                                EnsureAccount(owner);
                                if (result.Applied)
                                {
                                    if (result.Document.Revision <= 0 || result.Document.Revision < pending.ExpectedRevision)
                                        throw new InvalidOperationException("The cloud returned an older upload revision. Refresh to retry.");
                                    acknowledgments.Add(new(pending.Collection, pending.Id, pending.LocalVersion,
                                        result.Document.Revision, LibraryValidation.Modified(pending.Payload)));
                                    if (acknowledgments.Count >= 50) await FlushAcknowledgments().ConfigureAwait(false);
                                    uploaded++;
                                    break;
                                }
                                pending = await MergeForUploadAsync(pending, result.Document).ConfigureAwait(false);
                            }
                        }
                        catch (SupabaseException error) when (IsRecordFailure(error))
                        {
                            EnsureAccount(owner);
                            var label = change.Payload[collection == "songs" ? "title" : "name"]?.GetValue<string>() ?? change.Id;
                            issues.Add(new(collection, change.Id, error.ErrorCode!, label.Length > 100 ? label[..100] + "..." : label));
                        }
                    }
                }
                finally
                {
                    // Successful requests remain acknowledged even if a later request fails.
                    // Cancellation may leave them pending; the server's idempotent apply safely replays them.
                    await FlushAcknowledgments().ConfigureAwait(false);
                }
            }
            var remaining = await store.ReadLocalSyncStatusAsync(profileId, cancellationToken).ConfigureAwait(false);
            EnsureAccount(owner);
            await store.MarkCloudCheckedAsync(profileId, cancellationToken).ConfigureAwait(false);
            return new LibrarySyncResult(pulled, uploaded, [], remaining.Pending) { Issues = issues };
        }
        finally { _gate.Release(); }
    }

    private static bool IsRecordFailure(SupabaseException error) =>
        (error.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict)
        && (error.ErrorCode is "23503" or "23514" or "22023" or "23505");

    private void EnsureAccount(string owner)
    {
        if (!string.Equals(auth.User?.Id, owner, StringComparison.Ordinal))
            throw new InvalidOperationException("The account changed during sync. Your local changes remain saved.");
    }
}
