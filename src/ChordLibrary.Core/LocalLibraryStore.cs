using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChordLibrary.Core;

public sealed class PendingLibraryChange
{
    public string Collection { get; set; } = "";
    public string Id { get; set; } = "";
    public JsonObject Payload { get; set; } = new();
    public bool Deleted { get; set; }
    public long? ExpectedRevision { get; set; }
    public string LocalVersion { get; set; } = Guid.NewGuid().ToString("N");
}

public sealed class LibrarySyncState
{
    public Dictionary<string, string> Snapshot { get; set; } = new(StringComparer.Ordinal);
    public List<PendingLibraryChange> PendingChanges { get; set; } = [];
    public Dictionary<string, long> RemoteRevisions { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> DownloadCursors { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> RemoteModified { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>Account-scoped SQLite storage. Record edits and their sync state commit in one transaction.</summary>
public sealed partial class LocalLibraryStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false, MaxDepth = 80 };
    private readonly string _directory;
    private readonly LibraryImportService _imports = new();
    // Undo is scoped to the last action in the running client. Its save can arrive in the
    // same millisecond as a deletion, even after that deletion has been acknowledged.
    private sealed record ClientDeletion(string Key, long Timestamp);
    private readonly ConcurrentDictionary<string, ClientDeletion> _lastDeletion = new(StringComparer.Ordinal);

    public LocalLibraryStore(string dataDirectory)
    {
        _directory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(_directory);
    }

    public Task<Dictionary<string, string>> ReadSnapshotAsync(string profileId, CancellationToken ct = default) =>
        WithStateAsync(profileId, false, state => new Dictionary<string, string>(state.Snapshot, StringComparer.Ordinal), ct);

    public Task<LibraryDocument> ReadDocumentAsync(string profileId, CancellationToken ct = default) =>
        WithStateAsync(profileId, false, state => LibraryDocument.FromSnapshot(state.Snapshot), ct);

    public Task<LibrarySyncState> ReadSyncStateAsync(string profileId, CancellationToken ct = default) =>
        WithStateAsync(profileId, false, state => new LibrarySyncState
        {
            Snapshot = new(state.Snapshot, StringComparer.Ordinal),
            PendingChanges = state.PendingChanges.Values.Select(CloneChange).ToList(),
            RemoteRevisions = new(state.RemoteRevisions, StringComparer.Ordinal),
            DownloadCursors = new(state.DownloadCursors, StringComparer.Ordinal),
            RemoteModified = new(state.RemoteModified, StringComparer.Ordinal)
        }, ct);

    public Task SaveSnapshotAsync(string profileId, IReadOnlyDictionary<string, string> snapshot, CancellationToken ct = default) =>
        WithStateAsync(profileId, true, state => { SetSnapshot(state, snapshot); return true; }, ct);

    /// <summary>
    /// Merges only client edits relative to the last snapshot that client actually saw. Remote records
    /// downloaded meanwhile survive, and a concurrent edit of the same record retains its old revision
    /// for timestamp reconciliation during synchronization.
    /// </summary>
    public async Task SaveClientSnapshotAsync(string profileId, IReadOnlyDictionary<string, string> baselineSnapshot,
        IReadOnlyDictionary<string, string> nextSnapshot, IReadOnlyDictionary<string, long> baselineRemoteRevisions,
        CancellationToken ct = default)
    {
        var deletion = await WithStateAsync(profileId, true, state =>
        {
            _lastDeletion.TryGetValue(profileId, out var previous);
            return SaveClientSnapshot(state, baselineSnapshot, nextSnapshot, baselineRemoteRevisions, previous);
        }, ct).ConfigureAwait(false);
        if (deletion is not null) _lastDeletion[profileId] = deletion;
    }

    private static ClientDeletion? SaveClientSnapshot(PersistedState state, IReadOnlyDictionary<string, string> baselineSnapshot,
        IReadOnlyDictionary<string, string> nextSnapshot, IReadOnlyDictionary<string, long> baselineRemoteRevisions,
        ClientDeletion? previous)
    {
        var baseline = NormalizeSnapshot(baselineSnapshot, out var baselineDocument);
        var next = NormalizeSnapshot(nextSnapshot, out var nextDocument);
        if (baselineRemoteRevisions.Values.Any(revision => revision <= 0))
            throw new LibraryValidationException("Known remote revisions must be positive.");
        var currentDocument = LibraryDocument.FromSnapshot(state.Snapshot);
        var (songDeletion, restoredSongId) = ApplyClientChanges(state, "songs", baselineDocument.Songs, nextDocument.Songs,
            currentDocument.Songs, baselineRemoteRevisions, previous);
        var removed = baselineDocument.Songs.Select(LibraryValidation.Id)
            .Except(nextDocument.Songs.Select(LibraryValidation.Id), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        // The UI also removes these members when deleting a song. Exclude that automatic
        // difference from its edit set and apply the removal to the latest lists below.
        if (removed.Count != 0)
            foreach (var list in baselineDocument.Setlists.Concat(nextDocument.Setlists))
                RemoveMembers(list, removed.Contains);
        var (listDeletion, _) = ApplyClientChanges(state, "setlists", baselineDocument.Setlists, nextDocument.Setlists,
            currentDocument.Setlists, baselineRemoteRevisions, previous, restoredSongId);
        if (removed.Count != 0)
            RepairMemberships(state, currentDocument.Setlists, removed.Contains);

        foreach (var key in baseline.Keys.Union(next.Keys, StringComparer.Ordinal))
        {
            if (key is LibraryStorageKeys.Songs or LibraryStorageKeys.Setlists or LibraryStorageKeys.LegacyPlaylists) continue;
            var wasPresent = baseline.TryGetValue(key, out var before);
            var isPresent = next.TryGetValue(key, out var after);
            if (wasPresent == isPresent && before == after) continue;
            if (isPresent) state.Snapshot[key] = after!; else state.Snapshot.Remove(key);
        }
        // WithStateAsync validates the combined size and records before committing.
        currentDocument.WriteTo(state.Snapshot);
        return listDeletion ?? songDeletion;
    }

    public Task SaveDocumentAsync(string profileId, LibraryDocument document, CancellationToken ct = default) =>
        WithStateAsync(profileId, true, state =>
        {
            var snapshot = new Dictionary<string, string>(state.Snapshot, StringComparer.Ordinal);
            LibraryValidation.Validate(document).WriteTo(snapshot);
            SetSnapshot(state, snapshot);
            return true;
        }, ct);

    public Task<ImportPreview> PreviewImportAsync(string profileId, string json, bool regenerateIds = false, CancellationToken ct = default) =>
        WithStateAsync(profileId, false, state => _imports.Preview(json, LibraryDocument.FromSnapshot(state.Snapshot), regenerateIds), ct);

    /// <summary>Parses and validates the whole file before any mutation; a malformed record never partially imports.</summary>
    public Task<ImportPreview> ImportAsync(string profileId, string json, bool regenerateIds = false, CancellationToken ct = default) =>
        WithStateAsync(profileId, true, state =>
        {
            var preview = _imports.Preview(json, LibraryDocument.FromSnapshot(state.Snapshot), regenerateIds);
            var snapshot = new Dictionary<string, string>(state.Snapshot, StringComparer.Ordinal);
            preview.Document.WriteTo(snapshot);
            SetSnapshot(state, snapshot);
            return preview;
        }, ct);

    /// <summary>Remote changes only replace clean records. A dirty local version always remains available.</summary>
    public Task<bool> AcceptRemoteAsync(string profileId, string collection, string id, JsonObject payload,
        bool deleted, long revision, CancellationToken ct = default) => WithStateAsync(profileId, true, state =>
            ApplyRemote(state, collection, id, payload, deleted, revision), ct);

    /// <summary>
    /// Resolves competing edits by updatedAt (cloud wins ties). A download checkpoint is committed
    /// in the same transaction as its record, deletion, or rebased pending upload.
    /// Upload responses must not advance it: other records can have intervening revisions.
    /// </summary>
    public Task<PendingLibraryChange?> MergeSyncRemoteAsync(string profileId, string collection, string id,
        JsonObject payload, bool deleted, long revision, bool checkpoint = false, CancellationToken ct = default) =>
        WithStateAsync(profileId, true, state =>
        {
            var document = LibraryDocument.FromSnapshot(state.Snapshot);
            var result = MergeSyncRemote(state, document, collection, id, payload, deleted, revision, checkpoint);
            document.WriteTo(state.Snapshot);
            return result;
        }, ct);

    /// <summary>Commits a bounded download page and its checkpoint together. Invalid pages roll back in full.</summary>
    public Task MergeSyncBatchAsync(string profileId, IReadOnlyList<Supabase.RemoteDocument> records, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0) return Task.CompletedTask;
        if (records.Count > 500) throw new ArgumentException("A sync batch may contain at most 500 records.");
        return WithStateAsync(profileId, true, state =>
        {
            var document = LibraryDocument.FromSnapshot(state.Snapshot);
            long previous = 0;
            var collection = records[0].Collection;
            foreach (var record in records)
            {
                ct.ThrowIfCancellationRequested();
                if (record.Collection != collection || record.Revision <= previous)
                    throw new LibraryValidationException("Sync batches must contain one collection in increasing revision order.");
                MergeSyncRemote(state, document, collection, record.Id, record.Payload, record.Deleted, record.Revision, true);
                previous = record.Revision;
            }
            document.WriteTo(state.Snapshot);
            return true;
        }, ct);
    }

    private static PendingLibraryChange? MergeSyncRemote(PersistedState state, LibraryDocument document,
        string collection, string id, JsonObject payload, bool deleted, long revision, bool checkpoint)
    {
        if (revision <= 0) throw new LibraryValidationException("Remote revisions must be positive.");
        var item = ValidateRemote(collection, id, payload, deleted);
        var key = Key(collection, id);
        if (state.RemoteRevisions.GetValueOrDefault(key) <= revision)
        {
            // A client with an older clock or older app can publish an earlier edit with a
            // higher server revision. Retain our newer saved version, including deletions.
            if (!state.PendingChanges.ContainsKey(key))
            {
                var current = Records(document, collection)
                    .FirstOrDefault(record => LibraryValidation.Id(record) == id);
                if (current is null && state.RemoteDeleted.Contains(key) && state.RemoteModified.TryGetValue(key, out var deletedAt))
                    current = new JsonObject { ["id"] = id, ["updatedAt"] = deletedAt, ["deleted"] = true };
                if (current is not null && LibraryValidation.Modified(current) > LibraryValidation.Modified(item))
                    QueueChange(state, collection, id, current, LibraryValidation.IsDeleted(current));
            }
            if (state.PendingChanges.TryGetValue(key, out var pending)
                && LibraryValidation.Modified(pending.Payload) > LibraryValidation.Modified(item))
            {
                pending.ExpectedRevision = revision;
                state.RemoteRevisions[key] = revision;
                state.RemoteModified[key] = LibraryValidation.Modified(item);
                if (pending.Deleted) state.RemoteDeleted.Add(key); else state.RemoteDeleted.Remove(key);
                if (collection == "songs" && pending.Deleted) RepairMemberships(state, document.Setlists, songId => songId == id);
            }
            else
            {
                // Compare against the current pending version under the profile lock, including
                // edits made while the network request was running.
                var hadPending = state.PendingChanges.Remove(key);
                ApplyRemote(state, collection, id, item, deleted, revision, force: hadPending, sharedDocument: document);
            }
        }
        if (checkpoint)
            state.DownloadCursors[collection] = Math.Max(state.DownloadCursors.GetValueOrDefault(collection), revision);
        return state.PendingChanges.TryGetValue(key, out var remaining) ? CloneChange(remaining) : null;
    }

    /// <summary>Accepts a reviewed cloud conflict only while the local version is still the version shown to the user.</summary>
    public Task<bool> AcceptConflictRemoteAsync(string profileId, string collection, string id, string localVersion,
        JsonObject payload, bool deleted, long revision, CancellationToken ct = default) => WithStateAsync(profileId, true, state =>
    {
        var key = Key(collection, id);
        if (!state.PendingChanges.TryGetValue(key, out var pending) || pending.LocalVersion != localVersion
            || state.RemoteRevisions.GetValueOrDefault(key) > revision) return false;
        // Validate before removing the local change. Exceptions leave the profile file untouched.
        ValidateRemote(collection, id, payload, deleted);
        state.PendingChanges.Remove(key);
        return ApplyRemote(state, collection, id, payload, deleted, revision, force: true);
    }, ct);

    private static bool ApplyRemote(PersistedState state, string collection, string id, JsonObject payload,
        bool deleted, long revision, bool force = false, LibraryDocument? sharedDocument = null)
    {
        if (revision <= 0) throw new LibraryValidationException("Remote revisions must be positive.");
        var item = ValidateRemote(collection, id, payload, deleted);
        var key = Key(collection, id);
        if (state.PendingChanges.ContainsKey(key)) return false;
        if (!force && state.RemoteRevisions.GetValueOrDefault(key) >= revision) return true;

        var document = sharedDocument ?? LibraryDocument.FromSnapshot(state.Snapshot);
        var records = Records(document, collection);
        records.RemoveAll(x => LibraryValidation.Id(x) == id);
        if (!deleted) records.Add(item);
        state.RemoteRevisions[key] = revision;
        state.RemoteModified[key] = LibraryValidation.Modified(item);
        if (deleted) state.RemoteDeleted.Add(key); else state.RemoteDeleted.Remove(key);

        if (collection == "songs" && deleted) RepairMemberships(state, document.Setlists, songId => songId == id);
        if (collection == "setlists" && !deleted)
            RepairMemberships(state, [item], songId => SongIsDeleted(state, songId));
        if (sharedDocument is null) document.WriteTo(state.Snapshot);
        return true;
    }

    /// <summary>An upload only clears the exact local version sent; later edits retain their pending state.</summary>
    public Task AcknowledgeAsync(string profileId, string collection, string id, string localVersion,
        long remoteRevision, CancellationToken ct = default, long? modifiedAt = null) =>
        AcknowledgeBatchAsync(profileId, [new(collection, id, localVersion, remoteRevision, modifiedAt)], ct);

    public sealed record SyncAcknowledgment(string Collection, string Id, string LocalVersion, long Revision, long? ModifiedAt);

    public Task AcknowledgeBatchAsync(string profileId, IReadOnlyList<SyncAcknowledgment> acknowledgments, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(acknowledgments);
        if (acknowledgments.Count == 0) return Task.CompletedTask;
        if (acknowledgments.Count > 500) throw new ArgumentException("An acknowledgment batch may contain at most 500 records.");
        return WithStateAsync(profileId, true, state =>
        {
            foreach (var acknowledgment in acknowledgments)
            {
                ct.ThrowIfCancellationRequested();
                Acknowledge(state, acknowledgment.Collection, acknowledgment.Id, acknowledgment.LocalVersion,
                    acknowledgment.Revision, acknowledgment.ModifiedAt);
            }
            return true;
        }, ct);
    }

    private static void Acknowledge(PersistedState state, string collection, string id, string localVersion,
        long remoteRevision, long? modifiedAt)
    {
        if (remoteRevision <= 0) throw new LibraryValidationException("Remote revisions must be positive.");
        var key = Key(collection, id);
        state.RemoteRevisions[key] = Math.Max(state.RemoteRevisions.GetValueOrDefault(key), remoteRevision);
        if (state.PendingChanges.TryGetValue(key, out var pending))
        {
            if (modifiedAt is not null) state.RemoteModified[key] = modifiedAt.Value;
            else if (pending.LocalVersion == localVersion) state.RemoteModified[key] = LibraryValidation.Modified(pending.Payload);
            if (pending.LocalVersion == localVersion)
            {
                if (pending.Deleted) state.RemoteDeleted.Add(key); else state.RemoteDeleted.Remove(key);
                state.PendingChanges.Remove(key);
            }
            else pending.ExpectedRevision = state.RemoteRevisions[key];
        }
    }

    /// <summary>Explicitly keeps the local item after the user has reviewed a remote conflict.</summary>
    public Task RebasePendingAsync(string profileId, string collection, string id, long remoteRevision,
        CancellationToken ct = default, string? expectedLocalVersion = null) => WithStateAsync(profileId, true, state =>
    {
        var key = Key(collection, id);
        if (remoteRevision <= 0) throw new LibraryValidationException("Remote revisions must be positive.");
        if (state.PendingChanges.TryGetValue(key, out var pending))
        {
            if (expectedLocalVersion is not null && pending.LocalVersion != expectedLocalVersion)
                throw new InvalidOperationException("The local item changed after this conflict was shown. Sync again to review the latest versions.");
            pending.ExpectedRevision = remoteRevision;
            state.RemoteRevisions[key] = remoteRevision;
        }
        else if (expectedLocalVersion is not null)
            throw new InvalidOperationException("This conflict has already been resolved. Sync again to refresh.");
        return true;
    }, ct);

    private static void SetSnapshot(PersistedState state, IReadOnlyDictionary<string, string> supplied)
    {
        var next = NormalizeSnapshot(supplied, out var nextDocument);
        var previousDocument = LibraryDocument.FromSnapshot(state.Snapshot);
        TrackChanges(state, "songs", previousDocument.Songs, nextDocument.Songs);
        TrackChanges(state, "setlists", previousDocument.Setlists, nextDocument.Setlists);
        state.Snapshot = next;
    }

    private static Dictionary<string, string> NormalizeSnapshot(IReadOnlyDictionary<string, string> supplied) =>
        NormalizeSnapshot(supplied, out _);

    private static Dictionary<string, string> NormalizeSnapshot(IReadOnlyDictionary<string, string> supplied,
        out LibraryDocument nextDocument)
    {
        if (supplied.Count > 100) throw new LibraryValidationException("Too many app preferences.");
        var totalBytes = 0L;
        foreach (var (key, value) in supplied)
        {
            if (!key.StartsWith("chord-library-", StringComparison.Ordinal) || key.Length > 200 || value is null)
                throw new LibraryValidationException("The snapshot contains an invalid app storage key.");
            totalBytes += Encoding.UTF8.GetByteCount(value);
        }
        if (totalBytes > LibraryValidation.MaximumSnapshotBytes)
            throw new LibraryValidationException("Local library data exceeds the 25 MiB limit.");
        var next = new Dictionary<string, string>(supplied, StringComparer.Ordinal);
        nextDocument = LibraryDocument.FromSnapshot(next);
        EnsureUnique(nextDocument.Songs);
        EnsureUnique(nextDocument.Setlists);
        if (nextDocument.Songs.Any(LibraryValidation.IsDeleted) || nextDocument.Setlists.Any(LibraryValidation.IsDeleted))
            throw new LibraryValidationException("Deleted records must not appear in the visible library.");
        nextDocument.WriteTo(next);
        // Escapes and default fields can expand a compact client snapshot during normalization.
        if (next.Values.Sum(value => (long)Encoding.UTF8.GetByteCount(value)) > LibraryValidation.MaximumSnapshotBytes)
            throw new LibraryValidationException("Local library data exceeds the 25 MiB limit.");
        return next;
    }

    private static (ClientDeletion? Deleted, string? RestoredId) ApplyClientChanges(PersistedState state, string collection,
        List<JsonObject> baseline, List<JsonObject> next, List<JsonObject> current, IReadOnlyDictionary<string, long> baselineRevisions,
        ClientDeletion? previous, string? restoredSongId = null)
    {
        ClientDeletion? deletion = null;
        string? restored = null;
        var before = baseline.ToDictionary(LibraryValidation.Id, StringComparer.Ordinal);
        var after = next.ToDictionary(LibraryValidation.Id, StringComparer.Ordinal);
        var latest = current.ToDictionary(LibraryValidation.Id, StringComparer.Ordinal);
        foreach (var id in before.Keys.Union(after.Keys, StringComparer.Ordinal))
        {
            before.TryGetValue(id, out var oldItem);
            after.TryGetValue(id, out var newItem);
            if (JsonNode.DeepEquals(oldItem, newItem)) continue;
            latest.TryGetValue(id, out var latestItem);
            if (JsonNode.DeepEquals(latestItem, newItem)) continue;
            if (restoredSongId is not null && oldItem is not null && newItem is not null && !JsonNode.DeepEquals(oldItem, latestItem))
            {
                newItem = MergeRestoredMemberships(oldItem, newItem, latestItem, restoredSongId);
                if (newItem is null) continue;
            }
            var deleted = newItem is null;
            var payload = (JsonObject)(newItem ?? oldItem!).DeepClone();
            var key = Key(collection, id);
            state.PendingChanges.TryGetValue(key, out var pending);
            if (deleted)
            {
                latest.Remove(id);
                payload["deleted"] = true;
                // A device clock can lag behind the edit the user actually saw. A newer
                // unseen edit must still compete using its own timestamp.
                deletion = new(key, AfterVisibleEdit(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), LibraryValidation.Modified(oldItem!)));
                payload["updatedAt"] = deletion.Timestamp;
            }
            else
            {
                // Only advance past this client's own tombstone. An unseen remote deletion
                // still competes on its timestamp, and backup imports never enter this path.
                if (oldItem is null && previous?.Key == key)
                {
                    restored = id;
                    var deletedAt = pending is { Deleted: true } ? LibraryValidation.Modified(pending.Payload)
                        : state.RemoteDeleted.Contains(key) ? state.RemoteModified.GetValueOrDefault(key) : (long?)null;
                    if (latestItem is null && deletedAt == previous.Timestamp)
                        payload["updatedAt"] = AfterVisibleEdit(LibraryValidation.Modified(payload), previous.Timestamp);
                }
                if (collection == "setlists") RemoveMembers(payload, songId => SongIsDeleted(state, songId));
                latest[id] = payload;
            }
            var basis = pending is not null ? pending.ExpectedRevision
                : baselineRevisions.TryGetValue(key, out var revision) ? revision : (long?)null;
            state.PendingChanges[key] = new PendingLibraryChange
            {
                Collection = collection,
                Id = id,
                Payload = (JsonObject)payload.DeepClone(),
                Deleted = deleted,
                ExpectedRevision = basis,
                LocalVersion = Guid.NewGuid().ToString("N")
            };
        }
        current.Clear();
        current.AddRange(latest.Values);
        return (deletion, restored);
    }

    private static long AfterVisibleEdit(long proposed, long visible) =>
        Math.Max(proposed, Math.Min(LibraryValidation.MaximumTimestampMilliseconds, visible + 1));

    // The WebView may still show the pre-sync list during an Undo toast. Restore the
    // song positions without copying stale metadata or bringing back a deleted list.
    private static JsonObject? MergeRestoredMemberships(JsonObject before, JsonObject after, JsonObject? latest, string songId)
    {
        var withoutSong = (JsonObject)after.DeepClone();
        withoutSong["updatedAt"] = LibraryValidation.Modified(before);
        if (!RemoveMembers(withoutSong, id => id == songId) || !JsonNode.DeepEquals(withoutSong, before))
            return after; // Other explicit list edits use ordinary conflict handling.
        if (latest is null || LibraryValidation.Modified(latest) >= LibraryValidation.Modified(after)) return null;
        var merged = (JsonObject)latest.DeepClone();
        var members = merged["songIds"]!.AsArray();
        if (members.Any(member => member!.GetValue<string>() == songId)) return null;
        var requested = after["songIds"]!.AsArray();
        for (var i = 0; i < requested.Count; i++)
            if (requested[i]!.GetValue<string>() == songId)
                members.Insert(Math.Min(i, members.Count), songId);
        merged["updatedAt"] = LibraryValidation.Modified(after);
        return merged;
    }

    private static void TrackChanges(PersistedState state, string collection, List<JsonObject> prior, List<JsonObject> next)
    {
        var previous = prior.ToDictionary(LibraryValidation.Id, StringComparer.Ordinal);
        var current = next.ToDictionary(LibraryValidation.Id, StringComparer.Ordinal);
        foreach (var (id, item) in current)
        {
            if (previous.TryGetValue(id, out var old) && JsonNode.DeepEquals(old, item)) continue;
            QueueChange(state, collection, id, item, false);
        }
        foreach (var (id, item) in previous)
        {
            if (current.ContainsKey(id)) continue;
            var tombstone = (JsonObject)item.DeepClone();
            tombstone["deleted"] = true;
            tombstone["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            QueueChange(state, collection, id, tombstone, true);
        }
    }

    private static void QueueChange(PersistedState state, string collection, string id, JsonObject item, bool deleted)
    {
        var key = Key(collection, id);
        // Retain the revision on which the first unsynced change was based.
        var basis = state.PendingChanges.TryGetValue(key, out var prior) ? prior.ExpectedRevision
            : state.RemoteRevisions.TryGetValue(key, out var revision) ? revision : (long?)null;
        state.PendingChanges[key] = new PendingLibraryChange
        {
            Collection = collection,
            Id = id,
            Payload = (JsonObject)item.DeepClone(),
            Deleted = deleted,
            ExpectedRevision = basis,
            LocalVersion = Guid.NewGuid().ToString("N")
        };
    }

    private static bool SongIsDeleted(PersistedState state, string id)
    {
        var key = Key("songs", id);
        return state.PendingChanges.TryGetValue(key, out var song) ? song.Deleted : state.RemoteDeleted.Contains(key);
    }

    private static bool RemoveMembers(JsonObject setlist, Func<string, bool> remove)
    {
        var ids = setlist["songIds"]!.AsArray();
        var count = ids.Count;
        for (var i = count - 1; i >= 0; i--)
            if (remove(ids[i]!.GetValue<string>())) ids.RemoveAt(i);
        return ids.Count != count;
    }

    private static void RepairMemberships(PersistedState state, IEnumerable<JsonObject> lists, Func<string, bool> remove)
    {
        foreach (var setlist in lists)
        {
            if (!RemoveMembers(setlist, remove)) continue;
            // Preserve the authored timestamp, even across interrupted downloads. A newer
            // or equal cloud list wins, then has its own deleted references pruned. The
            // expected revision guards uploading a repair of an otherwise unchanged list.
            QueueChange(state, "setlists", LibraryValidation.Id(setlist), setlist, false);
        }
    }

    private Task<T> WithStateAsync<T>(string profileId, bool write, Func<PersistedState, T> operation, CancellationToken ct) =>
        WithProfileDatabaseAsync(profileId, write, (db, tx) =>
        {
            var state = ReadDatabase(db, tx, ct);
            var before = write ? CloneState(state) : null;
            var result = operation(state);
            if (write)
            {
                ValidateState(state);
                WriteChanges(db, tx, before!, state, ct);
            }
            return result;
        }, ct);

    private string ProfilePath(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || profileId.Length > 512)
            throw new ArgumentException("A nonempty account profile identifier is required.", nameof(profileId));
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId))).ToLowerInvariant();
        return Path.Combine(_directory, digest + ".sqlite3");
    }

    private static async Task<PersistedState> LoadLegacyAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) return new PersistedState();
        if (new FileInfo(path).Length > LibraryValidation.MaximumSnapshotBytes * 4L)
            throw new LibraryValidationException("The local profile exceeds the supported storage limit.");
        try
        {
            var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            var state = JsonSerializer.Deserialize<PersistedState>(json, SerializerOptions)
                ?? throw new LibraryValidationException("The local profile is empty or damaged.");
            if (state.SchemaVersion != 1) throw new LibraryValidationException("This local profile version is not supported.");
            if (state.Snapshot is null || state.PendingChanges is null || state.RemoteRevisions is null || state.RemoteDeleted is null
                || state.RemoteModified is null || state.DownloadCursors is null
                || state.DownloadCursors.Any(x => x.Key is not ("songs" or "setlists") || x.Value < 0))
                throw new LibraryValidationException("The local profile is damaged.");
            var document = LibraryDocument.FromSnapshot(state.Snapshot);
            EnsureUnique(document.Songs);
            EnsureUnique(document.Setlists);
            return state;
        }
        catch (JsonException ex)
        {
            throw new LibraryValidationException($"Local data could not be read; the original file was preserved. {ex.Message}");
        }
    }

    private static JsonObject ValidateRemote(string collection, string id, JsonObject payload, bool deleted)
    {
        var copy = (JsonObject)payload.DeepClone();
        if (copy["id"] is not null && copy["id"]!.GetValue<string>() != id)
            throw new LibraryValidationException("Remote record ID does not match its payload.");
        copy["id"] = id;
        if (deleted) copy["deleted"] = true; else copy.Remove("deleted");
        return LibraryValidation.ValidateRecord(copy, collection);
    }

    private static void EnsureUnique(List<JsonObject> records)
    {
        if (records.Select(LibraryValidation.Id).Distinct(StringComparer.Ordinal).Count() != records.Count)
            throw new LibraryValidationException("The library contains duplicate IDs. Import a backup to merge duplicate records.");
    }

    private static List<JsonObject> Records(LibraryDocument document, string collection) => collection switch
    {
        "songs" => document.Songs,
        "setlists" => document.Setlists,
        _ => throw new LibraryValidationException("Unknown library collection.")
    };

    private static string Key(string collection, string id)
    {
        if (collection is not ("songs" or "setlists") || string.IsNullOrWhiteSpace(id))
            throw new LibraryValidationException("Invalid library record identity.");
        return collection + ":" + id;
    }

    private static PendingLibraryChange CloneChange(PendingLibraryChange change) => new()
    {
        Collection = change.Collection,
        Id = change.Id,
        Payload = (JsonObject)change.Payload.DeepClone(),
        Deleted = change.Deleted,
        ExpectedRevision = change.ExpectedRevision,
        LocalVersion = change.LocalVersion
    };

    private sealed class PersistedState
    {
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, string> Snapshot { get; set; } = new(StringComparer.Ordinal)
        {
            [LibraryStorageKeys.Songs] = "[]",
            [LibraryStorageKeys.Setlists] = "[]"
        };
        public Dictionary<string, PendingLibraryChange> PendingChanges { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> RemoteRevisions { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> DownloadCursors { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> RemoteModified { get; set; } = new(StringComparer.Ordinal);
        public HashSet<string> RemoteDeleted { get; set; } = new(StringComparer.Ordinal);
    }
}
