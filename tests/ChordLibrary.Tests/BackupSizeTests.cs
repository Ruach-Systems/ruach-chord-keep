using System.Text;
using System.Text.Json.Nodes;
using ChordLibrary.Core;

namespace ChordLibrary.Tests;

public sealed class BackupSizeTests
{
    [Fact]
    public void IndividuallyValidCollectionsMustAlsoFitTheMergedRecordCount()
    {
        var destination = new LibraryDocument();
        for (var i = 0; i < LibraryValidation.MaximumRecordsPerCollection; i++)
            destination.Songs.Add(new JsonObject { ["id"] = i.ToString(), ["title"] = "Test", ["content"] = "x" });
        var error = Assert.Throws<LibraryValidationException>(() => new LibraryImportService().Preview(
            """{"songs":[{"id":"new","title":"Test","content":"y"}]}""", destination));
        Assert.Contains("10,000 songs", error.Message);
    }

    [Fact]
    public async Task InvalidTextIsRejectedBeforeReplacingCharacters()
    {
        using var stream = new MemoryStream([0xc3, 0x28]);
        await Assert.ThrowsAsync<LibraryValidationException>(() => LibraryBackup.ReadAsync(stream));
        Assert.Throws<LibraryValidationException>(() => LibraryBackup.EnsureSize("\ud800"));
    }

    [Fact]
    public void SmallUnicodeBackupThatWouldExceedTheNormalizedLibraryLimitIsRejectedDuringPreview()
    {
        var body = new string('é', LibraryValidation.MaximumContentLength);
        var json = "{\"songs\":[" + string.Join(',', Enumerable.Range(0, 5).Select(i =>
            $$"""{"id":"{{i}}","title":"Test","content":"{{body}}"}""")) + "]}";
        Assert.True(Encoding.UTF8.GetByteCount(json) < LibraryValidation.MaximumImportBytes);
        var error = Assert.Throws<LibraryValidationException>(() => new LibraryImportService().Preview(json, new()));
        Assert.Contains("library limit", error.Message);
    }

    [Fact]
    public async Task FullSnapshotWithBackupEnvelopeRoundTripsThroughTheNativeReader()
    {
        // Size the final record so that the normalized songs and setlists fill the existing
        // storage allowance exactly. The v2 metadata needs space outside that payload.
        var song = LibraryValidation.ValidateRecord(new JsonObject
        {
            ["id"] = "0", ["title"] = "Test", ["content"] = "x", ["extra"] = "España 🎵"
        }, "songs");
        var content = new string('x', LibraryValidation.MaximumContentLength);
        var document = new LibraryDocument();
        var remaining = LibraryValidation.MaximumSnapshotBytes - 4; // [] and []
        for (var i = 0; remaining > 0; i++)
        {
            var record = (JsonObject)song.DeepClone();
            record["id"] = i.ToString();
            remaining -= Encoding.UTF8.GetByteCount(record.ToJsonString()) - 1 + (i == 0 ? 0 : 1);
            record["content"] = remaining >= content.Length ? content : content[..remaining];
            remaining -= record["content"]!.GetValue<string>().Length;
            document.Songs.Add(record);
        }

        var service = new LibraryImportService();
        var backup = service.Export(document);
        var bytes = Encoding.UTF8.GetBytes(backup);
        Assert.InRange(bytes.Length, LibraryValidation.MaximumSnapshotBytes + 1, LibraryValidation.MaximumImportBytes);
        using var stream = new MemoryStream(bytes);
        var restored = service.Preview(await LibraryBackup.ReadAsync(stream), new());
        Assert.Equal(document.Songs.Count, restored.SongsAdded);
        Assert.True(document.Songs.Zip(restored.Document.Songs).All(p => JsonNode.DeepEquals(p.First, p.Second)));
        document.Songs.Add(new JsonObject { ["id"] = "extra", ["title"] = "Test", ["content"] = "Too much" });
        Assert.Throws<LibraryValidationException>(() => service.Export(document));
    }

    [Fact]
    public async Task Utf8LimitIsInclusiveAndCountsBytesOnBothSidesOfTheBridge()
    {
        var value = new string('é', LibraryValidation.MaximumImportBytes / 2);
        LibraryBackup.EnsureSize(value);
        Assert.Throws<LibraryValidationException>(() => LibraryBackup.EnsureSize(value + "x"));
        Assert.Throws<LibraryValidationException>(() => new LibraryImportService().Preview(value + "x", new()));
        using var source = new MemoryStream(Encoding.UTF8.GetBytes(value + "x"));
        await Assert.ThrowsAsync<LibraryValidationException>(() => LibraryBackup.ReadAsync(source));
        Assert.Equal(0, source.Position);
    }

    [Fact]
    public async Task NonSeekablePickerStreamsStopAfterOneExtraByte()
    {
        using var stream = new NonSeekableStream(new byte[LibraryValidation.MaximumImportBytes + 8192]);
        await Assert.ThrowsAsync<LibraryValidationException>(() => LibraryBackup.ReadAsync(stream));
        Assert.Equal(LibraryValidation.MaximumImportBytes + 1, stream.BytesRead);
    }

    [Fact]
    public async Task NativeReaderPreservesUnicodeAndHandlesEarlierBomExports()
    {
        const string json = """{"songs":[{"id":"1","title":"Música 🎵","content":"你好"}]}""";
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode,
            Encoding.UTF32, new UTF32Encoding(true, true) })
        {
            using var stream = new NonSeekableStream([.. encoding.GetPreamble(), .. encoding.GetBytes(json)]);
            Assert.Equal(json, await LibraryBackup.ReadAsync(stream));
        }
    }

    [Fact]
    public async Task InvalidBomMarkedTextIsRejectedInsteadOfSilentlyReplacingCharacters()
    {
        foreach (var encoding in new[] { Encoding.UTF8, Encoding.Unicode, Encoding.BigEndianUnicode,
            Encoding.UTF32, new UTF32Encoding(true, true) })
        {
            using var stream = new NonSeekableStream([.. encoding.GetPreamble(), 0xc3]);
            await Assert.ThrowsAsync<LibraryValidationException>(() => LibraryBackup.ReadAsync(stream));
        }
    }

    private sealed class NonSeekableStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public long BytesRead => base.Position;
    }
}
