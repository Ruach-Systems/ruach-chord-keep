using System.Text.Json.Nodes;
using ChordLibrary.Core;
using ChordLibrary.Core.Supabase;

namespace ChordLibrary.Supabase.Tests;

public sealed partial class SupabaseClientTests
{
    [Theory]
    [InlineData("download")]
    [InlineData("conflict")]
    [InlineData("interrupted")]
    [InlineData("stale-list")]
    [InlineData("missing-list")]
    [InlineData("bad-song-revision")]
    [InlineData("later-page")]
    [InlineData("busy")]
    public async Task UndoBetweenCollectionReadsNeverUploadsAnObsoleteMembershipRepair(string scenario)
    {
        using var directory = new TemporaryDirectory();
        var profile = "user:" + UserId;
        var store = new LocalLibraryStore(directory.Path);
        var original = SyncRow("setlists", "set", 2, 10);
        original["payload"]!["songIds"] = new JsonArray("a", "b");
        var deleted = SyncRow("songs", "a", 3, 20, true);
        var songRevision = scenario switch { "later-page" => 7, "busy" => 11, _ => 4 };
        var restored = SyncRow("songs", "a", songRevision, 30);
        var updated = SyncRow("setlists", "set", 5, 31);
        updated["payload"]!["name"] = "Restored elsewhere";
        updated["payload"]!["songIds"] = new JsonArray("c", "a", "b", "a");
        await store.MergeSyncRemoteAsync(profile, "songs", "a", new JsonObject
            { ["title"] = "A", ["content"] = "test", ["updatedAt"] = 10 }, false, 1, true);
        await store.MergeSyncRemoteAsync(profile, "setlists", "set", original["payload"]!.AsObject(), false, 2, true);
        var firstPass = true;
        var posts = 0;
        var songCursors = new List<long>();
        var retry = false;
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/auth/")) return Task.FromResult(Json(SessionResponse("first", 3600)));
            if (request.Method == HttpMethod.Post)
            {
                // Only a CAS against the original list is legitimate. Its rejection returns
                // the newer list written by the other device after Undo.
                Assert.Equal("conflict", scenario);
                Assert.Equal(1, ++posts);
                return Task.FromResult(Json(new JsonObject { ["applied"] = false, ["document"] = updated.DeepClone() }));
            }
            var query = Query(request.RequestUri);
            if (query["collection"] == "eq.songs")
            {
                var cursor = long.Parse(query["revision"][3..]);
                songCursors.Add(cursor);
                if (cursor < 3) return Task.FromResult(Json(new JsonArray(deleted.DeepClone())));
                if (firstPass || cursor >= songRevision) return Task.FromResult(Json(new JsonArray()));
                // The restored song was edited again. Its latest revision is now on a
                // later page, after both the list and an unrelated song.
                if (cursor < songRevision - 1)
                {
                    var revision = Math.Max(6, cursor + 1);
                    return Task.FromResult(Json(new JsonArray(SyncRow("songs", "other-" + revision, revision, revision))));
                }
                var row = !retry && scenario == "bad-song-revision" ? deleted : restored;
                return Task.FromResult(Json(new JsonArray(row.DeepClone())));
            }
            firstPass = false; // The other device uploads Undo after the initial song pass.
            if (query.ContainsKey("id"))
            {
                if (!retry && scenario == "interrupted") throw new InvalidOperationException("Interrupted list lookup");
                if (!retry && scenario == "missing-list") return Task.FromResult(Json(new JsonArray()));
                var row = !retry && scenario is ("stale-list" or "conflict") ? original : updated;
                return Task.FromResult(Json(new JsonArray(row.DeepClone())));
            }
            return Task.FromResult(Json(scenario != "conflict" && query["revision"] == "gt.2"
                ? new JsonArray(updated.DeepClone()) : new JsonArray()));
        }));
        var auth = new SupabaseAuthClient(Options, http, new TestSecrets());
        await auth.SignInAsync("test@example.invalid", "test-password");
        LibrarySyncCoordinator OpenSync() => new(new(directory.Path), new(Options, http, auth), auth);
        if (scenario == "busy")
        {
            var attempt = await OpenSync().SyncAsync(profile);
            Assert.Equal(1, attempt.Remaining);
            Assert.Equal(0, attempt.Uploaded);
            Assert.Equal(10, (await store.ReadSyncStateAsync(profile)).DownloadCursors["songs"]);
        }
        else if (scenario is not ("download" or "conflict" or "later-page"))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => OpenSync().SyncAsync(profile));
            var interrupted = await store.ReadSyncStateAsync(profile);
            Assert.Equal(3, interrupted.DownloadCursors["songs"]);
            Assert.Equal(5, Assert.Single(interrupted.PendingChanges).ExpectedRevision);
            retry = true;
        }
        var result = await OpenSync().SyncAsync(profile);
        Assert.Equal(0, result.Uploaded);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(scenario == "conflict" ? 1 : 0, posts);
        var final = await store.ReadSyncStateAsync(profile);
        Assert.Equal(songRevision, final.DownloadCursors["songs"]);
        Assert.Equal(scenario == "conflict" ? 2 : 5, final.DownloadCursors["setlists"]);
        var library = LibraryDocument.FromSnapshot(final.Snapshot);
        Assert.Equal(30, LibraryValidation.Modified(Assert.Single(library.Songs, row => LibraryValidation.Id(row) == "a")));
        var list = Assert.Single(library.Setlists);
        Assert.Equal("Restored elsewhere", list["name"]!.GetValue<string>());
        Assert.Equal("""["c","a","b","a"]""", list["songIds"]!.ToJsonString());
        long[] expected = scenario switch
        {
            "bad-song-revision" => [1, 3, 3, 3, 4],
            "later-page" => [1, 3, 3, 6, 7],
            "busy" => [1, 3, 3, 6, 7, 8, 9, 10, 11],
            _ => [1, 3, 3, 4]
        };
        Assert.Equal(expected, songCursors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SongDeletionDoesNotOverwriteIncomingSetlist(bool listDeleted, bool interrupt)
    {
        using var directory = new TemporaryDirectory();
        var profile = "user:" + UserId;
        var store = new LocalLibraryStore(directory.Path);
        await store.MergeSyncRemoteAsync(profile, "songs", "a", new JsonObject
            { ["title"] = "A", ["content"] = "test", ["updatedAt"] = 10 }, false, 1, true);
        await store.MergeSyncRemoteAsync(profile, "setlists", "set", new JsonObject
            { ["name"] = "Original", ["songIds"] = new JsonArray("a", "b", "a"), ["updatedAt"] = 10 }, false, 2, true);
        var deletedSong = SyncRow("songs", "a", 3, 20, true);
        var updatedList = SyncRow("setlists", "set", 4, 30, listDeleted);
        updatedList["payload"]!["name"] = "Edited elsewhere";
        if (!listDeleted) updatedList["payload"]!["songIds"] = new JsonArray("c", "b", "c");
        var fail = interrupt;
        using var http = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/auth/")) return Task.FromResult(Json(SessionResponse("first", 3600)));
            Assert.Equal(HttpMethod.Get, request.Method);
            var query = Query(request.RequestUri);
            var songs = query["collection"] == "eq.songs";
            if (!songs && fail) throw new InvalidOperationException("Interrupted before setlist download");
            var row = songs ? deletedSong : updatedList;
            var cursor = long.Parse(query["revision"][3..]);
            return Task.FromResult(Json(cursor < row["revision"]!.GetValue<long>() ? new JsonArray(row.DeepClone()) : new JsonArray()));
        }));
        var auth = new SupabaseAuthClient(Options, http, new TestSecrets());
        await auth.SignInAsync("test@example.invalid", "test-password");
        LibrarySyncCoordinator OpenSync() => new(new(directory.Path), new(Options, http, auth), auth);
        if (interrupt)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => OpenSync().SyncAsync(profile));
            var interrupted = await store.ReadSyncStateAsync(profile);
            Assert.Equal(3, interrupted.DownloadCursors["songs"]);
            Assert.Equal(2, interrupted.DownloadCursors["setlists"]);
            Assert.Single(interrupted.PendingChanges);
            fail = false;
        }
        var result = await OpenSync().SyncAsync(profile);
        Assert.Equal(0, result.Uploaded);
        Assert.Equal(0, result.Remaining);
        var lists = (await store.ReadDocumentAsync(profile)).Setlists;
        if (listDeleted) Assert.Empty(lists);
        else
        {
            var list = Assert.Single(lists);
            Assert.Equal("Edited elsewhere", list["name"]!.GetValue<string>());
            Assert.Equal("""["c","b","c"]""", list["songIds"]!.ToJsonString());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepairUploadsOnlyRemainingDeletedReferencesAgainstCurrentRevision(bool race)
    {
        using var directory = new TemporaryDirectory();
        var profile = "user:" + UserId;
        var store = new LocalLibraryStore(directory.Path);
        await store.MergeSyncRemoteAsync(profile, "songs", "a", new JsonObject { ["updatedAt"] = 20 }, true, 3, true);
        var cloud = SyncRow("setlists", "set", 4, 30);
        cloud["payload"]!["songIds"] = new JsonArray("c", "a", "b", "a", "c");
        cloud["payload"]!["extra"] = "preserved";
        await store.MergeSyncRemoteAsync(profile, "setlists", "set", cloud["payload"]!.AsObject(), false, 4, true);
        var posts = 0;
        using var http = new HttpClient(new Handler(async request =>
        {
            if (request.RequestUri!.AbsolutePath.Contains("/auth/")) return Json(SessionResponse("first", 3600));
            if (request.Method == HttpMethod.Get) return Json(Query(request.RequestUri).ContainsKey("id")
                ? new JsonArray(cloud.DeepClone()) : new JsonArray());
            posts++;
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync())!;
            Assert.Equal(4, body["p_expected_revision"]!.GetValue<long>());
            var payload = body["p_payload"]!.AsObject();
            Assert.Equal(30, LibraryValidation.Modified(payload));
            Assert.Equal("""["c","b","c"]""", payload["songIds"]!.ToJsonString());
            Assert.Equal("preserved", payload["extra"]!.GetValue<string>());
            var next = SyncRow("setlists", "set", 5, race ? 40 : 30, deleted: race);
            if (!race) next["payload"] = payload.DeepClone();
            return Json(new JsonObject { ["applied"] = !race, ["document"] = next });
        }));
        var auth = new SupabaseAuthClient(Options, http, new TestSecrets());
        await auth.SignInAsync("test@example.invalid", "test-password");
        var result = await new LibrarySyncCoordinator(store, new(Options, http, auth), auth).SyncAsync(profile);
        Assert.Equal(1, posts);
        Assert.Equal(race ? 0 : 1, result.Uploaded);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(race, (await store.ReadDocumentAsync(profile)).Setlists.Count == 0);
    }
}
