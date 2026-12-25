using System.Text;
using System.Text.Json.Nodes;
using ChordLibrary.Core;
using Microsoft.Data.Sqlite;

namespace ChordLibrary.Tests;

public sealed partial class LocalLibraryStoreTests
{
    [Fact]
    public async Task DisplayPatchStillUsesLatestUpdateWinsIncludingRemoteDeletion()
    {
        await Store.MergeSyncRemoteAsync("user:a", "songs", "a", Song("a", "Original", 10), false, 1, true);
        await Store.PatchSongDisplayAsync("user:a", "a", new(3));
        var local = (await Store.ReadDocumentAsync("user:a")).Songs[0];
        var timestamp = LibraryValidation.Modified(local);
        await Store.MergeSyncRemoteAsync("user:a", "songs", "a", Song("a", "Older", 20), false, 2, true);
        Assert.Equal("Original", (await Store.ReadDocumentAsync("user:a")).Songs[0]["title"]!.GetValue<string>());
        await Store.MergeSyncRemoteAsync("user:a", "songs", "a", Song("a", "Deleted", timestamp + 1), true, 3, true);
        Assert.Empty((await Store.ReadDocumentAsync("user:a")).Songs);
        Assert.Empty((await Store.ReadSyncStateAsync("user:a")).PendingChanges);
    }

    [Fact]
    public async Task RepeatedDisplayPatchIsNoOpAndConcurrentIndependentPatchesAreRetained()
    {
        await Store.SaveDocumentAsync("guest", new() { Songs = [Song("a", "A", 10)] });
        await Task.WhenAll(
            Store.PatchSongDisplayAsync("guest", "a", new(2)),
            Store.PatchSongDisplayAsync("guest", "a", new(FontSize:20)),
            Store.PatchSongDisplayAsync("guest", "a", new(TwoColumn:true)));
        var song = (await Store.ReadDocumentAsync("guest")).Songs[0];
        Assert.Equal(2, song["transposeSteps"]!.GetValue<long>());
        Assert.Equal(20, song["fontSize"]!.GetValue<int>());
        Assert.True(song["twoColumn"]!.GetValue<bool>());
        await Store.PatchSongDisplayAsync("guest", "a", new(2, 20, true));
        Assert.Equal(LibraryValidation.Modified(song), LibraryValidation.Modified((await Store.ReadDocumentAsync("guest")).Songs[0]));
    }

    [Fact]
    public async Task DisplayPatchPreservesNewCloudEditorialFieldsAndQueuesNewerChange()
    {
        var cloud = Song("a", "New cloud title", DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds());
        cloud["content"] = "New cloud lyrics";
        cloud["future"] = "keep";
        await Store.MergeSyncRemoteAsync("user:a", "songs", "a", cloud, false, 4, true);
        Assert.True(await Store.PatchSongDisplayAsync("user:a", "a", new(2, 20, true)));
        var state = await Store.ReadSyncStateAsync("user:a");
        var pending = Assert.Single(state.PendingChanges);
        Assert.Equal("New cloud title", pending.Payload["title"]!.GetValue<string>());
        Assert.Equal("New cloud lyrics", pending.Payload["content"]!.GetValue<string>());
        Assert.Equal("keep", pending.Payload["future"]!.GetValue<string>());
        Assert.Equal(20, pending.Payload["fontSize"]!.GetValue<int>());
        Assert.True(LibraryValidation.Modified(pending.Payload) > LibraryValidation.Modified(cloud));
        Assert.Equal(4, pending.ExpectedRevision);
        Assert.Equal(4, state.DownloadCursors["songs"]);
        Assert.Empty(await Store.ReadSongHistoryAsync("user:a", "a"));
        Assert.False(await Store.PatchSongDisplayAsync("user:other", "a", new(1)));
        var reopened = new LocalLibraryStore(_directory);
        Assert.Equal(20, (await reopened.ReadDocumentAsync("user:a")).Songs[0]["fontSize"]!.GetValue<int>());
    }
    [Fact]
    public async Task DisplayPatchDoesNotResurrectDeletedSongs()
    {
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", Song("a", "Before", 10), false, 1, true);
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", Song("a", "Deleted", 20), true, 2, true);
        Assert.False(await Store.PatchSongDisplayAsync("guest", "a", new(2)));
        Assert.Empty((await Store.ReadDocumentAsync("guest")).Songs);
        Assert.Empty((await Store.ReadSyncStateAsync("guest")).PendingChanges);
    }
    [Fact]
    public async Task DisplayPatchesPreserveUnspecifiedSettingsAndRejectInvalidValues()
    {
        await Store.SaveDocumentAsync("guest", new() { Songs = [Song("a", "A", 10)] });
        await Store.PatchSongDisplayAsync("guest", "a", new(3, 22, true));
        await Store.PatchSongDisplayAsync("guest", "a", new(FontSize:18));
        var song = (await Store.ReadDocumentAsync("guest")).Songs[0];
        Assert.Equal(3, song["transposeSteps"]!.GetValue<long>());
        Assert.True(song["twoColumn"]!.GetValue<bool>());
        Assert.Equal(18, song["fontSize"]!.GetValue<int>());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Store.PatchSongDisplayAsync("guest", "a", new(99)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(4L)]
    public async Task DisplayPatchKeepsOriginalUploadBasisAndWritesOnlyDisplayColumns(long? originalRevision)
    {
        var original = Song("a", "First title", 10);
        original["extra"] = new JsonObject { ["tags"] = new JsonArray("one", "é") };
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", original, false, 4, true);
        await Store.MergeSyncRemoteAsync("guest", "songs", "b", Song("b", "Other"), false, 5, true);
        var seen = await Store.ReadSyncStateAsync("guest");
        if (originalRevision is null) seen.RemoteRevisions.Remove("songs:a");
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", Song("a", "Unseen", 20), false, 6, true);
        var edited = LibraryDocument.FromSnapshot(seen.Snapshot);
        edited.Songs[0]["title"] = "Edited";
        edited.Songs[0]["updatedAt"] = 30L;
        var snapshot = new Dictionary<string, string>();
        edited.WriteTo(snapshot);
        await Store.SaveClientSnapshotAsync("guest", seen.Snapshot, snapshot, seen.RemoteRevisions);
        var before = await Store.ReadSyncStateAsync("guest");
        var pending = Assert.Single(before.PendingChanges);
        Assert.Equal(originalRevision, pending.ExpectedRevision);
        var history = await Store.ReadSongHistoryAsync("guest", "a");
        using (var db = OpenDatabase())
            Sql(db, """
                CREATE TRIGGER forbid_editorial_writes BEFORE UPDATE OF title, artist, content, created_at, ordinal ON songs
                    BEGIN SELECT RAISE(ABORT,'unexpected editorial write'); END;
                CREATE TRIGGER forbid_other_writes BEFORE UPDATE ON songs WHEN old.id <> 'a'
                    BEGIN SELECT RAISE(ABORT,'unexpected song write'); END;
                """);

        Assert.True(await Store.PatchSongDisplayAsync("guest", "a", new(FontSize: 18)));
        var after = await Store.ReadSyncStateAsync("guest");
        var updated = Assert.Single(after.PendingChanges);
        Assert.Equal(originalRevision, updated.ExpectedRevision);
        Assert.NotEqual(pending.LocalVersion, updated.LocalVersion);
        Assert.Equal(before.RemoteModified, after.RemoteModified);
        Assert.Equal(before.RemoteRevisions, after.RemoteRevisions);
        Assert.Equal(before.DownloadCursors, after.DownloadCursors);
        Assert.Equal("Edited", updated.Payload["title"]!.GetValue<string>());
        Assert.True(JsonNode.DeepEquals(original["extra"], updated.Payload["extra"]));
        Assert.True(JsonNode.DeepEquals(updated.Payload, LibraryDocument.FromSnapshot(after.Snapshot).Songs.Single(s => LibraryValidation.Id(s) == "a")));
        Assert.Equal(history.Select(h => h.Version), (await Store.ReadSongHistoryAsync("guest", "a")).Select(h => h.Version));
    }

    [Fact]
    public async Task DisplayPatchRollsBackSongWhenQueueWriteFails()
    {
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", Song("a", "Kept"), false, 1, true);
        var before = await Store.ReadSyncStateAsync("guest");
        using (var db = OpenDatabase())
            Sql(db, "CREATE TRIGGER fail_queue BEFORE INSERT ON pending_changes BEGIN SELECT RAISE(ABORT,'outbox failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => Store.PatchSongDisplayAsync("guest", "a", new(4, 18, true)));
        var after = await Store.ReadSyncStateAsync("guest");
        Assert.Equal(before.Snapshot, after.Snapshot);
        Assert.Empty(after.PendingChanges);
    }

    [Fact]
    public async Task DisplayPatchValidatesExactEscapedSnapshotSizeBeforeCommitting()
    {
        var song = Song("a", "España", DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds());
        // Raw UTF-8 fits with room left, while JSON escaping uses the last few bytes.
        song["content"] = new string('中', 300) + "\n<text> & 😀";
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", song, false, 2, true);
        var snapshot = await Store.ReadSnapshotAsync("guest");
        var spare = LibraryValidation.MaximumSnapshotBytes - snapshot.Values.Sum(Encoding.UTF8.GetByteCount);
        var added = Encoding.UTF8.GetByteCount(",\"fontSize\":18");
        // Fill the remaining allowance without constructing a second large library in the test.
        using (var db = OpenDatabase())
            Sql(db, $"INSERT INTO preferences VALUES('chord-library-padding',printf('%*s',{spare - added + 1},''))");
        await Assert.ThrowsAsync<LibraryValidationException>(() => Store.PatchSongDisplayAsync("guest", "a", new(FontSize: 18)));
        using (var db = OpenDatabase())
        {
            Assert.Equal(0L, Query(db, "SELECT count(*) FROM pending_changes"));
            Assert.Equal("{}", Query(db, "SELECT extra_json FROM songs WHERE id='a'"));
            Sql(db, $"UPDATE preferences SET value=printf('%*s',{spare - added},'')");
        }
        Assert.True(await Store.PatchSongDisplayAsync("guest", "a", new(FontSize: 18)));
        using var verified = OpenDatabase();
        Assert.Equal(1L, Query(verified, "SELECT count(*) FROM pending_changes"));
        Assert.Equal(18L, Query(verified, "SELECT json_extract(extra_json,'$.fontSize') FROM songs WHERE id='a'"));
    }

    [Fact]
    public async Task DisplayPatchRejectsUnrepresentableNextTimestampWithoutQueueing()
    {
        var song = Song("a", "At limit", LibraryValidation.MaximumTimestampMilliseconds);
        await Store.MergeSyncRemoteAsync("guest", "songs", "a", song, false, 1, true);
        await Assert.ThrowsAsync<LibraryValidationException>(() => Store.PatchSongDisplayAsync("guest", "a", new(2)));
        Assert.Empty((await Store.ReadSyncStateAsync("guest")).PendingChanges);
    }
}
