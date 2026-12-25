using Microsoft.Data.Sqlite;

namespace ChordLibrary.Core;

public sealed partial class LocalLibraryStore
{
    // A sync with no changes needs only the cursors, pending rows and final count.
    // Read the queue after each dependency pass, under the same gate as local saves.
    internal Task<Dictionary<string, long>> ReadDownloadCursorsAsync(string profile, CancellationToken ct) =>
        WithProfileDatabaseAsync(profile, false, ReadDownloadCursors, ct);

    private static Dictionary<string, long> ReadDownloadCursors(SqliteConnection db, SqliteTransaction tx)
    {
        var cursors = new Dictionary<string, long>(StringComparer.Ordinal);
        using var command = Command(db, tx, "SELECT collection, revision FROM download_checkpoints");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var collection = reader.GetString(0);
            var revision = reader.GetInt64(1);
            if (collection is not ("songs" or "setlists") || revision < 0)
                throw new LibraryValidationException("The local profile contains damaged synchronization metadata.");
            cursors.Add(collection, revision);
        }
        return cursors;
    }

    internal sealed record UploadQueue(List<PendingLibraryChange> PendingChanges, Dictionary<string, long> RemoteModified);

    internal Task<UploadQueue> ReadUploadQueueAsync(string profile, string collection, CancellationToken ct) =>
        WithProfileDatabaseAsync(profile, false, (db, tx) =>
        {
            var queue = new UploadQueue([], new(StringComparer.Ordinal));
            using var command = Command(db, tx, """
                SELECT p.collection, p.record_id, p.payload_json, p.deleted, p.expected_revision, p.local_version, r.modified_at
                FROM pending_changes AS p
                LEFT JOIN remote_records AS r USING (collection, record_id)
                WHERE p.collection = $collection
                ORDER BY p.rowid
                """, ("$collection", collection));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var change = ReadPendingChange(reader);
                var key = Key(change.Collection, change.Id);
                ValidatePendingChange(key, change);
                queue.PendingChanges.Add(change);
                if (!reader.IsDBNull(6)) queue.RemoteModified.Add(key, ReadModifiedTime(reader, 6));
            }
            return queue;
        }, ct);

    private static long ReadModifiedTime(SqliteDataReader reader, int column)
    {
        var modified = reader.GetInt64(column);
        if (modified is < LibraryValidation.MinimumTimestampMilliseconds or > LibraryValidation.MaximumTimestampMilliseconds)
            throw new LibraryValidationException("The local profile contains damaged synchronization metadata.");
        return modified;
    }

    private static PendingLibraryChange ReadPendingChange(SqliteDataReader reader) => new()
    {
        Collection = reader.GetString(0), Id = reader.GetString(1), Payload = ParseObject(reader.GetString(2)),
        Deleted = reader.GetInt64(3) != 0, ExpectedRevision = reader.IsDBNull(4) ? null : reader.GetInt64(4),
        LocalVersion = reader.GetString(5)
    };

    private static void ValidatePendingChange(string key, PendingLibraryChange change)
    {
        if (change is null || change.Payload is null || key != Key(change.Collection, change.Id)
            || string.IsNullOrWhiteSpace(change.LocalVersion) || change.ExpectedRevision is <= 0)
            throw new LibraryValidationException("The local profile contains damaged pending changes.");
        ValidateRemote(change.Collection, change.Id, change.Payload, change.Deleted);
    }
}
