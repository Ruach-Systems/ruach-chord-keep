using System.Text.Json.Nodes;
using ChordLibrary.Core;

namespace ChordLibrary.Tests;

public sealed partial class LocalLibraryStoreTests
{
    private static JsonObject Setlist(string name, long updated, params string[] members) => new()
    {
        ["id"] = "set", ["name"] = name, ["updatedAt"] = updated,
        ["songIds"] = new JsonArray(members.Select(id => (JsonNode)id).ToArray())
    };

    [Theory]
    [InlineData(29, true)]
    [InlineData(30, false)]
    [InlineData(31, false)]
    public async Task MembershipCleanupPreservesAuthoredTimeForDirtySetlist(long remoteTime, bool localWins)
    {
        const string profile = "user:alice";
        await Store.MergeSyncBatchAsync(profile, [Row("a", 1), Row("b", 2)]);
        await Store.MergeSyncRemoteAsync(profile, "setlists", "set", Setlist("Original", 10, "a", "b"), false, 3);
        var local = await Store.ReadDocumentAsync(profile);
        local.Setlists[0] = Setlist("My edit", 30, "a", "b", "a", "missing", "b");
        await Store.SaveDocumentAsync(profile, local);
        await Store.MergeSyncBatchAsync(profile, [Row("a", 4, 20, true)]);
        var repair = Assert.Single((await Store.ReadSyncStateAsync(profile)).PendingChanges);
        Assert.Equal(30, LibraryValidation.Modified(repair.Payload));
        Assert.Equal("""["b","missing","b"]""", repair.Payload["songIds"]!.ToJsonString());
        var pending = await Store.MergeSyncRemoteAsync(profile, "setlists", "set", Setlist("Other edit", remoteTime, "b"), false, 5);
        Assert.Equal(localWins ? 5L : null, pending?.ExpectedRevision);
        var saved = Assert.Single((await Store.ReadDocumentAsync(profile)).Setlists);
        Assert.Equal(localWins ? "My edit" : "Other edit", saved["name"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClientSongDeletionAppliesOnlyMemberRemovalToUnseenSetlist(bool deleted)
    {
        const string profile = "user:alice";
        await Store.MergeSyncBatchAsync(profile, [Row("a", 1)]);
        await Store.MergeSyncRemoteAsync(profile, "setlists", "set", Setlist("Original", 10, "a", "b", "a"), false, 2);
        var baseline = await Store.ReadSyncStateAsync(profile);
        var next = LibraryDocument.FromSnapshot(baseline.Snapshot);
        next.Songs.Clear();
        next.Setlists[0]["songIds"] = new JsonArray("b");
        await Store.MergeSyncRemoteAsync(profile, "setlists", "set", Setlist("New", 30, "c", "a", "b", "c"), deleted, 3);
        var snapshot = new Dictionary<string, string>();
        next.WriteTo(snapshot);
        await Store.SaveClientSnapshotAsync(profile, baseline.Snapshot, snapshot, baseline.RemoteRevisions);
        var saved = await Store.ReadSyncStateAsync(profile);
        var lists = LibraryDocument.FromSnapshot(saved.Snapshot).Setlists;
        if (deleted)
        {
            Assert.Empty(lists);
            Assert.DoesNotContain(saved.PendingChanges, change => change.Collection == "setlists");
        }
        else
        {
            var list = Assert.Single(lists);
            Assert.Equal("New", list["name"]!.GetValue<string>());
            Assert.Equal("""["c","b","c"]""", list["songIds"]!.ToJsonString());
            Assert.Equal(30, LibraryValidation.Modified(list));
            Assert.Equal(3, Assert.Single(saved.PendingChanges, change => change.Collection == "setlists").ExpectedRevision);
        }
    }

    [Theory]
    [InlineData("songs", false)]
    [InlineData("songs", true)]
    [InlineData("setlists", false)]
    [InlineData("setlists", true)]
    public async Task ClientUndoOutranksItsOwnDeletionEvenInSameMillisecond(string collection, bool acknowledged)
    {
        const string profile = "user:alice";
        var store = Store;
        var record = collection == "songs" ? Song("a", "Title", 10) : Setlist("Name", 10);
        var id = LibraryValidation.Id(record);
        await store.MergeSyncRemoteAsync(profile, collection, id, record, false, 1, true);
        var before = await store.ReadSyncStateAsync(profile);
        var empty = new Dictionary<string, string>();
        new LibraryDocument().WriteTo(empty);
        await store.SaveClientSnapshotAsync(profile, before.Snapshot, empty, before.RemoteRevisions);
        var deletion = Assert.Single((await store.ReadSyncStateAsync(profile)).PendingChanges);
        var deletedAt = LibraryValidation.Modified(deletion.Payload);
        async Task Acknowledge() => await store.AcknowledgeAsync(profile, collection, id, deletion.LocalVersion, 2, modifiedAt: deletedAt);
        if (acknowledged) await Acknowledge();
        var undo = LibraryDocument.FromSnapshot(before.Snapshot);
        Assert.Single(undo.Songs.Concat(undo.Setlists))["updatedAt"] = deletedAt;
        var restored = new Dictionary<string, string>();
        undo.WriteTo(restored);
        await store.SaveClientSnapshotAsync(profile, empty, restored, before.RemoteRevisions);
        if (!acknowledged) await Acknowledge();
        var pending = await store.MergeSyncRemoteAsync(profile, collection, id, deletion.Payload, true, 2, true);
        Assert.NotNull(pending);
        Assert.Equal(deletedAt + 1, LibraryValidation.Modified(pending.Payload));
        Assert.Equal(2, pending.ExpectedRevision);
        Assert.False(pending.Deleted);
    }

    [Fact]
    public async Task ClientUndoDoesNotBorrowTimestampOfUnseenRemoteDeletion()
    {
        const string profile = "user:alice";
        var store = Store;
        await store.MergeSyncBatchAsync(profile, [Row("a", 1)]);
        var before = await store.ReadSyncStateAsync(profile);
        var empty = new Dictionary<string, string>();
        new LibraryDocument().WriteTo(empty);
        await store.SaveClientSnapshotAsync(profile, before.Snapshot, empty, before.RemoteRevisions);
        var deletion = Assert.Single((await store.ReadSyncStateAsync(profile)).PendingChanges);
        var remote = Row("a", 2, LibraryValidation.Modified(deletion.Payload) + 100, true);
        await store.MergeSyncBatchAsync(profile, [remote]);
        await store.SaveClientSnapshotAsync(profile, empty, before.Snapshot, before.RemoteRevisions);
        await store.MergeSyncBatchAsync(profile, [remote]);
        Assert.Empty((await store.ReadDocumentAsync(profile)).Songs);
        Assert.Empty((await store.ReadSyncStateAsync(profile)).PendingChanges);
    }

    [Theory]
    [InlineData("songs", 10)]
    [InlineData("setlists", 10)]
    [InlineData("songs", 1)]
    [InlineData("setlists", 0)]
    public async Task ClientDeletionAndUndoAdvancePastVisibleEditWithinTimestampRange(string collection, int room)
    {
        const string profile = "user:alice";
        const long limit = LibraryValidation.MaximumTimestampMilliseconds;
        var store = Store;
        var visible = limit - room;
        var record = collection == "songs" ? Song("a", "Title", visible) : Setlist("Name", visible);
        var id = LibraryValidation.Id(record);
        await store.MergeSyncRemoteAsync(profile, collection, id, record, false, 1, true);
        var before = await store.ReadSyncStateAsync(profile);
        var empty = new Dictionary<string, string>();
        new LibraryDocument().WriteTo(empty);
        await store.SaveClientSnapshotAsync(profile, before.Snapshot, empty, before.RemoteRevisions);
        var deletion = Assert.Single((await store.ReadSyncStateAsync(profile)).PendingChanges);
        Assert.Equal(Math.Min(visible + 1, limit), LibraryValidation.Modified(deletion.Payload));
        await store.SaveClientSnapshotAsync(profile, empty, before.Snapshot, before.RemoteRevisions);
        var restored = Assert.Single((await store.ReadSyncStateAsync(profile)).PendingChanges);
        Assert.Equal(Math.Min(visible + 2, limit), LibraryValidation.Modified(restored.Payload));
    }

    [Fact]
    public async Task ClientDeletionDoesNotUseUnseenFutureEditAsItsClock()
    {
        const string profile = "user:alice";
        const long visible = LibraryValidation.MaximumTimestampMilliseconds - 100;
        var store = Store;
        await store.MergeSyncBatchAsync(profile, [Row("a", 1, visible)]);
        var before = await store.ReadSyncStateAsync(profile);
        await store.MergeSyncBatchAsync(profile, [Row("a", 2, visible + 10)]);
        var empty = new Dictionary<string, string>();
        new LibraryDocument().WriteTo(empty);
        await store.SaveClientSnapshotAsync(profile, before.Snapshot, empty, before.RemoteRevisions);
        var deletion = Assert.Single((await store.ReadSyncStateAsync(profile)).PendingChanges);
        Assert.Equal(visible + 1, LibraryValidation.Modified(deletion.Payload));
        Assert.Equal(1, deletion.ExpectedRevision);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UndoOfSongDeletionKeepsInterveningSetlistEdits(bool listDeleted)
    {
        const string profile = "user:alice";
        var store = Store;
        await store.MergeSyncBatchAsync(profile, [Row("a", 1)]);
        await store.MergeSyncRemoteAsync(profile, "setlists", "set", Setlist("Original", 10, "a", "b", "a"), false, 2);
        var before = await store.ReadSyncStateAsync(profile);
        var removed = new Dictionary<string, string>();
        new LibraryDocument { Setlists = [Setlist("Original", 10, "b")] }.WriteTo(removed);
        await store.SaveClientSnapshotAsync(profile, before.Snapshot, removed, before.RemoteRevisions);
        var tombstone = Assert.Single((await store.ReadSyncStateAsync(profile)).PendingChanges, change => change.Collection == "songs");
        var deletedAt = LibraryValidation.Modified(tombstone.Payload);
        await store.AcknowledgeAsync(profile, "songs", "a", tombstone.LocalVersion, 3, modifiedAt: deletedAt);
        await store.MergeSyncRemoteAsync(profile, "setlists", "set", Setlist("New", 30, "c", "b", "c"), listDeleted, 4);
        var restored = LibraryDocument.FromSnapshot(before.Snapshot);
        restored.Songs[0]["updatedAt"] = deletedAt + 1;
        restored.Setlists[0]["updatedAt"] = deletedAt + 1;
        var undo = new Dictionary<string, string>();
        restored.WriteTo(undo);
        await store.SaveClientSnapshotAsync(profile, removed, undo, before.RemoteRevisions);
        var result = await store.ReadDocumentAsync(profile);
        Assert.Single(result.Songs);
        if (listDeleted) Assert.Empty(result.Setlists);
        else
        {
            var list = Assert.Single(result.Setlists);
            Assert.Equal("New", list["name"]!.GetValue<string>());
            Assert.Equal("""["a","c","a","b","c"]""", list["songIds"]!.ToJsonString());
        }
    }
}
