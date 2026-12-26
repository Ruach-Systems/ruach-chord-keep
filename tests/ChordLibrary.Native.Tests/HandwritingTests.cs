using Xunit.Abstractions;
using ChordLibrary.Scanner;
using SkiaSharp;
using System.Diagnostics.Tracing;
using System.Collections.Concurrent;

namespace ChordLibrary.Native.Tests;

[CollectionDefinition("Local recognition", DisableParallelization = true)]
public sealed class LocalRecognitionCollection;

[Collection("Local recognition")]
public sealed class HandwritingTests(ITestOutputHelper output) : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "chordkeep-" + Guid.NewGuid().ToString("N"));
    private static readonly string Samples = Path.Combine(AppContext.BaseDirectory, "Handwriting");
    private static readonly string[] Expected = ["A   B   C   D   E   F   G","Bb   F#   D/F#   Am","[C]   (G)   |   -   ."];

    private static ScannedSheet Read(string file = "tst_UJI_W15.png", LocalExamples? examples = null)
    {
        using var source = File.OpenRead(Path.Combine(Samples,file));
        return SheetScanner.Read(source, examples);
    }

    [Theory]
    [InlineData("english.onnx","B5F833DFC5D0EB71DA397B4EFA06EBEEE9B431B690A47D6AF40D77D8EABC557F")]
    [InlineData("alphabet.txt","36FA1205A60AF3601C85152695DC5F6F9BE10A102724ACEC2AC81A0DDB03AC86")]
    [InlineData("glyphs.onnx","9533285FDD8D2DF8CA65E07F459E13EE039A17B281A885A2F6CF66E78FD9CF00")]
    [InlineData("labels.txt","F9EC20665736234C9489E596EA60CB27F46C8376DAD9E20A0970BF0A1C5B1568")]
    public void ModelsAndDictionariesAreEmbeddedAsReviewed(string file, string hash)
    {
        using var model = typeof(SheetScanner).Assembly.GetManifestResourceStream("ChordLibrary.Scanner.Model." + file);
        Assert.NotNull(model);
        Assert.Equal(hash,Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(model)));
    }

    [Fact]
    public void ReadsTwentyHeldOutWritersWithoutCalibrationOrNetworkCalls()
    {
        var paths = Directory.GetFiles(Samples,"tst_*.png");
        Assert.Equal(20,paths.Length);
        using var events = new NetworkEvents();
        var exact = new int[Expected.Length];
        int correct = 0, total = 0;
        foreach (var path in paths.Order())
        {
            var page = Read(path);
            Assert.Equal(Expected.Length,page.Lines.Length);
            for (int i = 0; i < Expected.Length; i++)
            {
                var line = page.Lines[i];
                Assert.InRange(line.Top,0,9999);
                Assert.InRange(line.Height,1,10000-line.Top);
                Assert.False(line.Personalized);
                if (line.Text == Expected[i]) exact[i]++;
                var expected = Expected[i].Split("   ");
                var groups = line.Text.Split("   ");
                total += Math.Max(groups.Length,expected.Length);
                correct += groups.Zip(expected).Count(pair => pair.First == pair.Second);
            }
        }
        output.WriteLine($"Exact rows by type: {string.Join(", ",exact)}. Exact groups: {correct}/{total}.");
        Assert.True(exact[0] >= 15 && exact[1] >= 13 && exact[2] >= 17);
        Assert.True(correct >= total * .92);
        Assert.Empty(events.Requests);
    }

    [Fact]
    public void CorrectionsRequireAnExplicitWriteAndFollowOnlyTheirOwnWriter()
    {
        var alice = new LocalExamples(directory,"account\nsite1\nalice");
        var bob = new LocalExamples(directory,"account\nsite1\nbob");
        var first = Read(examples:alice);
        Assert.False(Directory.Exists(directory));
        var original = string.Join('\n',first.Lines.Select(l => l.Text));
        Assert.Empty(alice.Dashboard().Reviews);
        Assert.False(Directory.Exists(directory));
        Assert.Equal(1,alice.RecordReview(first,original.Replace("Bb","B♭"),true));
        var second = Read(examples:new LocalExamples(directory,"account\nsite1\nalice"));
        Assert.Contains("B♭",second.Lines[1].Text);
        Assert.True(second.Lines[1].Personalized && second.Lines[1].Review);
        Assert.Equal(first.Lines, Read(examples:bob).Lines);
        Assert.Equal(first.Lines, Read(examples:new LocalExamples(directory,"account\nsite2\nalice")).Lines);
        Assert.Equal(first.Lines, Read(examples:new LocalExamples(directory,"guest\nalice")).Lines);
        Assert.Equal(first.Lines, Read().Lines);
        var file = Assert.Single(Directory.GetFiles(directory,"*",SearchOption.AllDirectories));
        Assert.True(new FileInfo(file).Length < 512);
        Assert.DoesNotContain("alice",file);
        bob.Clear();
        Assert.True(File.Exists(file));
        alice.Clear();
        Assert.False(File.Exists(file));
        Assert.Empty(alice.Dashboard().Reviews);
        Assert.Empty(alice.Dashboard().Examples);
        Assert.Equal(first.Lines, Read(examples:alice).Lines);
    }

    private static string Text(ScannedSheet page) => string.Join('\n',page.Lines.Select(l => l.Text));

    [Fact]
    public void DashboardScoresBeforeLearningAndTracksKeptAndOverriddenSuggestions()
    {
        var writer = new LocalExamples(directory,"guest\nAlex");
        var first = Read(examples:writer);
        var original = Text(first);
        var corrected = original.Replace("Bb","B♭");
        Assert.Equal(1,writer.RecordReview(first,corrected,true));
        var taught = writer.Dashboard();
        var example = Assert.Single(taught.Examples);
        Assert.Equal(("Bb","B♭",0), (example.Reading,example.Correction,example.Uses));
        Assert.NotNull(example.LearnedAt);
        Assert.Null(example.LastUsedAt);
        var score = Assert.Single(taught.Reviews);
        Assert.Equal((16,15,15,0), (score.Groups,score.OriginalMatches,score.Matches,score.Uses));

        var personalized = Read(examples:writer);
        Assert.Equal(corrected,Text(personalized));
        Assert.Equal(0,writer.Dashboard().Examples.Single().Uses); // Preview alone never counts.
        Assert.Equal(0,writer.RecordReview(personalized,corrected,false));
        Assert.Equal(0,writer.RecordReview(personalized,original,false));
        var reopened = new LocalExamples(directory,"guest\nAlex").Dashboard();
        var used = Assert.Single(reopened.Examples);
        Assert.Equal((2,2,1),(used.Uses,used.Compared,used.Kept));
        Assert.NotNull(used.LastUsedAt);
        Assert.Equal((15,16,1),(reopened.Reviews[1].OriginalMatches,reopened.Reviews[1].Matches,reopened.Reviews[1].Kept));
        Assert.Equal((16,15,0),(reopened.Reviews[2].OriginalMatches,reopened.Reviews[2].Matches,reopened.Reviews[2].Kept));
        Assert.Empty(new LocalExamples(directory,"guest\nOther").Dashboard().Reviews);
        Assert.Equal(1,writer.RecordReview(personalized,original,true));
        Assert.Empty(writer.Dashboard().Examples);
        Assert.Equal(1,writer.Dashboard().Reviews[^1].Uses);
        Assert.Equal(original,Text(Read(examples:writer)));
    }

    [Fact]
    public void AmbiguousEditsDoNotBecomeExamplesOrFalseMatchesAndHistoryIsBounded()
    {
        var writer = new LocalExamples(directory,"guest\nAlex");
        var first = Read(examples:writer);
        var corrected = Text(first).Replace("Bb","B♭");
        writer.RecordReview(first,corrected,true);
        var personal = Read(examples:writer);
        Assert.Equal(0,writer.RecordReview(personal,"new line\n"+corrected,true));
        Assert.Equal(0,writer.RecordReview(personal,corrected.Replace("F#","F #"),true));
        var dashboard = writer.Dashboard();
        Assert.Equal(0,dashboard.Reviews[1].Groups);
        Assert.Equal(12,dashboard.Reviews[2].Groups);
        Assert.Equal((2,0,0),(dashboard.Examples[0].Uses,dashboard.Examples[0].Compared,dashboard.Examples[0].Kept));
        for (int i=0;i<30;i++)
            writer.RecordReview(personal,corrected.Replace("Am","private-annotation"),false);
        var history = writer.Dashboard();
        Assert.Equal(30,history.Reviews.Length);
        Assert.All(history.Reviews,r=>Assert.Equal((16,15),(r.Groups,r.Matches)));
        Assert.Equal(32,Assert.Single(history.Examples).Uses);
        var file = Assert.Single(Directory.GetFiles(directory,"*",SearchOption.AllDirectories));
        Assert.DoesNotContain("private-annotation",System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(file)));
    }

    [Fact]
    public void ExistingWriterFilesOpenWithoutInventingHistoryAndUpgradeOnFirstReview()
    {
        var writer = new LocalExamples(directory,"guest\nPrior");
        var first = Read(examples:writer);
        var edited = Text(first).Replace("Bb","B♭");
        writer.RecordReview(first,edited,true);
        var file = Assert.Single(Directory.GetFiles(directory,"*",SearchOption.AllDirectories));
        // Keep only the original v1.0.19 count and single example.
        using (var stream = File.Open(file,FileMode.Open,FileAccess.ReadWrite))
        using (var reader = new BinaryReader(stream))
        {
            Assert.Equal(1,reader.ReadInt32());
            reader.ReadString();
            reader.ReadString();
            reader.ReadSingle();
            reader.ReadBytes(32*12);
            stream.SetLength(stream.Position);
        }
        var bytes = File.ReadAllBytes(file);
        var prior = writer.Dashboard();
        Assert.Empty(prior.Reviews);
        Assert.Null(Assert.Single(prior.Examples).LearnedAt);
        Assert.Equal(bytes,File.ReadAllBytes(file));
        var page = Read(examples:writer);
        Assert.Equal(edited,Text(page));
        writer.RecordReview(page,edited,false);
        var updated = writer.Dashboard();
        Assert.Equal(1,updated.Examples[0].Uses);
        Assert.Equal(1,Assert.Single(updated.Reviews).Kept);
        Assert.Null(updated.Examples[0].LearnedAt);
    }

    [Fact]
    public void ReadsSlantedPhotoWithUnevenLightIndentationAndBlankRow()
    {
        using var sample = SKBitmap.Decode(Path.Combine(Samples,"tst_UJI_W15.png"));
        using var image = new SKBitmap(1570,950);
        using (var canvas = new SKCanvas(image))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(40,40);
            canvas.RotateDegrees(5);
            canvas.DrawBitmap(sample,new SKRect(0,0,1300,270),new SKRect(0,0,1300,270), SKSamplingOptions.Default);
            canvas.DrawBitmap(sample,new SKRect(0,270,1300,420),new SKRect(100,406,1400,556), SKSamplingOptions.Default);
            using var shade = new SKPaint { Shader = SKShader.CreateLinearGradient(
                new(0,0),new(1300,0),[new SKColor(0,0,0,95),SKColors.Transparent],null,SKShaderTileMode.Clamp) };
            canvas.DrawPaint(shade);
        }
        using var data = image.Encode(SKEncodedImageFormat.Jpeg,82);
        using var stream = data.AsStream();
        var result = SheetScanner.Read(stream);
        output.WriteLine(string.Join("\n",result.Lines.Select(l => l.Text)));
        Assert.Equal(4,result.Lines.Length);
        Assert.Empty(result.Lines[2].Text);
        Assert.StartsWith("  ",result.Lines[3].Text);
        Assert.Contains("D/F#",result.Lines[1].Text);
        Assert.Contains("|",result.Lines[3].Text);
        using var preview = SKBitmap.Decode(result.Preview);
        Assert.NotNull(preview);
        // The unthresholded page preview must still show the lighting gradient.
        Assert.True(preview.GetPixel(120,600).Red + 30 < preview.GetPixel(1400,600).Red);
    }

    [Fact]
    public void GeneralRecognizerKeepsHeadingsOutsideTheChordAlphabet()
    {
        using var events = new NetworkEvents();
        using var image = new SKBitmap(720,270);
        using var fontFace = SKTypeface.FromFile(Path.Combine(Samples,"Inter.ttf"));
        using var font = new SKFont(fontFace,68);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using (var canvas = new SKCanvas(image))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawText("[Verse]",40,95,SKTextAlign.Left,font,paint);
            canvas.DrawText("Practice",40,215,SKTextAlign.Left,font,paint);
            canvas.DrawText("Notes",410,215,SKTextAlign.Left,font,paint);
        }
        using var data = image.Encode(SKEncodedImageFormat.Jpeg,90);
        using var stream = data.AsStream();
        var page = SheetScanner.Read(stream);
        Assert.Equal("[Verse]",page.Lines[0].Text);
        Assert.Equal(["Practice","Notes"],page.Lines[1].Text.Split(' ',StringSplitOptions.RemoveEmptyEntries));
        Assert.Empty(events.Requests);
    }

    [Fact]
    public void RejectsEmptyDamagedAndCancelledScans()
    {
        using var invalid = new MemoryStream("not a photo"u8.ToArray());
        Assert.Throws<InvalidDataException>(()=>SheetScanner.Read(invalid));
        using var image = new SKBitmap(320,320);
        image.Erase(SKColors.White);
        using var data = image.Encode(SKEncodedImageFormat.Png,100);
        using var white = data.AsStream();
        Assert.Throws<InvalidDataException>(()=>SheetScanner.Read(white));
        Assert.Throws<OperationCanceledException>(()=>SheetScanner.Read(white,ct:new CancellationToken(true)));
    }

    // Record activity only, never payloads or destination names.
    private sealed class NetworkEvents : EventListener
    {
        public readonly ConcurrentQueue<string> Requests = new();
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.Http" or "System.Net.Sockets" or "System.Net.NameResolution")
                EnableEvents(source,EventLevel.Informational);
        }
        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName is "RequestStart" or "ConnectStart" or "ResolutionStart") Requests.Enqueue(e.EventName);
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(directory)) Directory.Delete(directory,true);
    }
}
