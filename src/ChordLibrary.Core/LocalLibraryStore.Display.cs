using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace ChordLibrary.Core;

public sealed record SongDisplayPatch(int? TransposeSteps = null, int? FontSize = null, bool? TwoColumn = null);

public sealed partial class LocalLibraryStore
{
    // Patch the current database row, never the frozen performance copy.
    public Task<bool> PatchSongDisplayAsync(string profile, string songId, SongDisplayPatch patch, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(songId);
        if (patch.TransposeSteps is < -11 or > 11 || patch.FontSize is < 10 or > 24)
            throw new ArgumentOutOfRangeException(nameof(patch));
        return WithProfileDatabaseAsync(profile, true, (db, tx) =>
        {
            var record = ReadRecords(db, tx, "songs", SongFields, ct, songId).SingleOrDefault();
            if (record is null) return false;
            var song = LibraryValidation.ValidateRecord(record, "songs");
            if (LibraryValidation.IsDeleted(song))
                throw new LibraryValidationException("Deleted records must not appear in the visible library.");
            var changed = false;
            void Set<T>(string key, T value)
            {
                var node = JsonValue.Create(value);
                if (JsonNode.DeepEquals(song[key], node)) return;
                song[key] = node; changed = true;
            }
            if (patch.TransposeSteps is { } transpose) Set("transposeSteps", transpose);
            if (patch.FontSize is { } font) Set("fontSize", font);
            if (patch.TwoColumn is { } columns) Set("twoColumn", columns);
            if (!changed) return true;
            var key = Key("songs", songId);
            var state = ReadSongSyncMetadata(db, tx, songId, key);
            var newest = Math.Max(LibraryValidation.Modified(song), state.RemoteModified.GetValueOrDefault(key));
            song["updatedAt"] = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), checked(newest + 1));
            QueueChange(state, "songs", songId, song, false);
            var pending = state.PendingChanges[key];
            ValidatePendingChange(key, pending);

            // Only display columns, extras and the outbox can change. Leave editorial content,
            // history, membership and ordering alone even if a sync arrived during the performance.
            var extra = (JsonObject)song.DeepClone();
            foreach (var field in SongFields) extra.Remove(field.Name);
            Execute(db, tx, """
                UPDATE songs SET transpose_steps=$steps, two_column=$columns, updated_at=$time, extra_json=$extra
                WHERE id=$id
                """, ("$steps", LibraryValidation.ReadInteger(song, "transposeSteps", 0)),
                ("$columns", song["twoColumn"]!.GetValue<bool>() ? 1 : 0), ("$time", LibraryValidation.Modified(song)),
                ("$extra", extra.ToJsonString(SerializerOptions)), ("$id", songId));
            WritePendingChange(db, tx, pending);
            ValidateDisplayWriteSize(db, tx, ct);
            return true;
        }, ct);
    }

    // The same QueueChange logic as a full save needs only this song's previous pending
    // version and remote metadata. In particular, a pending null revision must stay null.
    private static PersistedState ReadSongSyncMetadata(SqliteConnection db, SqliteTransaction tx, string songId, string key)
    {
        var state = new PersistedState();
        using (var command = Command(db, tx, """
            SELECT collection, record_id, payload_json, deleted, expected_revision, local_version
            FROM pending_changes WHERE collection='songs' AND record_id=$id
            """, ("$id", songId)))
        using (var reader = command.ExecuteReader())
            if (reader.Read())
            {
                var existing = ReadPendingChange(reader);
                ValidatePendingChange(key, existing);
                state.PendingChanges.Add(key, existing);
            }
        using (var command = Command(db, tx, """
            SELECT remote_revision, modified_at FROM remote_records WHERE collection='songs' AND record_id=$id
            """, ("$id", songId)))
        using (var reader = command.ExecuteReader())
            if (reader.Read())
            {
                if (!reader.IsDBNull(0)) state.RemoteRevisions.Add(key, reader.GetInt64(0));
                if (!reader.IsDBNull(1)) state.RemoteModified.Add(key, ReadModifiedTime(reader, 1));
            }
        return state;
    }

    // octet_length on a TEXT column reads its stored size without loading its content.
    // Six bytes per input byte covers JSON escaping. Reserve 256 per record for field names,
    // punctuation, booleans and timestamps, plus three per membership for quotes and a comma.
    // Metadata includes up to three entries per remote key, as counted by ValidateState.
    private static void ValidateDisplayWriteSize(SqliteConnection db, SqliteTransaction tx, CancellationToken ct)
    {
        const long limit = LibraryValidation.MaximumSnapshotBytes;
        using var command = Command(db, tx, """
            SELECT 4 + coalesce(sum(256 + 6*(octet_length(id)+octet_length(title)+octet_length(artist)+octet_length(extra_json))),0)
                + (SELECT coalesce(sum(256 + 6*(octet_length(id)+octet_length(name)+octet_length(description)+octet_length(extra_json))),0) FROM setlists)
                + (SELECT coalesce(sum(3 + 6*octet_length(song_id)),0) FROM setlist_songs)
                + (SELECT coalesce(sum(octet_length(value)),0) FROM preferences),
                coalesce(sum(octet_length(content)),0),
                (SELECT coalesce(sum(128 + octet_length(collection)+1+octet_length(record_id)+octet_length(local_version)+6*octet_length(payload_json)),0) FROM pending_changes)
                + (SELECT coalesce(sum(3*(octet_length(collection)+1+octet_length(record_id)+32)),0) FROM remote_records)
            FROM songs
            """);
        long overhead, content, metadata;
        using (var reader = command.ExecuteReader())
        {
            reader.Read();
            overhead = reader.GetInt64(0);
            content = reader.GetInt64(1);
            metadata = reader.GetInt64(2);
        }
        if (metadata <= 3 * limit && overhead + content <= limit)
        {
            if (overhead + 6 * content <= limit) return;
            // Large plain-text libraries often fit comfortably once actual escapes are counted.
            using var sheets = Command(db, tx, "SELECT CAST(content AS BLOB) FROM songs");
            using var reader = sheets.ExecuteReader();
            var buffer = new ArrayBufferWriter<byte>();
            using var writer = new Utf8JsonWriter(buffer);
            while (reader.Read() && overhead <= limit)
            {
                ct.ThrowIfCancellationRequested();
                writer.WriteStringValue(reader.GetFieldValue<byte[]>(0));
                overhead += writer.BytesCommitted + writer.BytesPending - 2; // quotes included in the fixed overhead
                writer.Reset();
                buffer.ResetWrittenCount();
            }
            if (overhead <= limit) return;
        }
        // Near a limit, use the exact validators inside the transaction. A failure rolls back both rows.
        _ = ReadDatabase(db, tx, ct);
    }
}
