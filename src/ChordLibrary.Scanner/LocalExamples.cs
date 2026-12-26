using System.Security.Cryptography;
using System.Text;
using ChordLibrary.Core;

namespace ChordLibrary.Scanner;

// One writer per file, outside the library, exports and sync queue. The original
// example records are followed by an optional, versioned statistics section.
public sealed class LocalExamples
{
    private const int Limit = 256, ReviewLimit = 30, FeatureSize = 32*12;
    private const int StatsVersion = 1;
    private static readonly object Gate = new();
    private readonly string path;

    internal sealed class Sample(Token token, long? learnedAt)
    {
        internal Token Token => token;
        internal LearnedExample Stats { get; set; } = new(token.Reading,token.Display,learnedAt,null,0,0,0);
    }

    private sealed class Bank
    {
        public List<Sample> Samples { get; } = [];
        public List<HandwritingReview> Reviews { get; } = [];
    }

    public LocalExamples(string localDirectory, string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(owner)));
        path = Path.Combine(localDirectory,"handwriting-v1",hash+".bin");
    }

    public HandwritingDashboard Dashboard()
    {
        lock (Gate)
        {
            var bank = Load();
            return new(bank.Samples.Select(s => s.Stats).ToArray(), bank.Reviews.ToArray());
        }
    }

    internal List<Sample> Read()
    {
        lock (Gate) return Load().Samples;
    }

    private Bank Load()
    {
        var bank = new Bank();
        if (!File.Exists(path)) return bank;
        using var stream = File.OpenRead(path);
        if (stream.Length > 512_000) throw new InvalidDataException("Clear damaged handwriting examples and retry.");
        using var reader = new BinaryReader(stream,Encoding.UTF8);
        int count = reader.ReadInt32();
        if (count is < 0 or > Limit) throw new InvalidDataException("Invalid handwriting example count.");
        for (int i = 0; i < count; i++)
        {
            string raw = reader.ReadString(), corrected = reader.ReadString();
            var ratio = reader.ReadSingle();
            var features = reader.ReadBytes(FeatureSize);
            if (raw.Length > 64 || corrected.Length is 0 or > 64 || !(ratio > 0) || features.Length != FeatureSize)
                throw new InvalidDataException("Invalid handwriting example.");
            bank.Samples.Add(new(new(0,raw,corrected,ratio,features),null));
        }
        // v1.0.19 ended here. Don't fabricate historical uses or change a file on read.
        if (stream.Position == stream.Length) return bank;
        if (reader.ReadInt32() != StatsVersion) throw new InvalidDataException("Unknown handwriting statistics version.");
        foreach (var sample in bank.Samples)
        {
            var stats = sample.Stats with {
                LearnedAt = Timestamp(reader.ReadInt64()), LastUsedAt = Timestamp(reader.ReadInt64()),
                Uses = reader.ReadInt32(), Compared = reader.ReadInt32(), Kept = reader.ReadInt32()
            };
            ValidateCounts(stats.Uses,stats.Compared,stats.Kept);
            sample.Stats = stats;
        }
        int reviews = reader.ReadInt32();
        if (reviews is < 0 or > ReviewLimit) throw new InvalidDataException("Invalid review count.");
        for (int i = 0; i < reviews; i++)
        {
            var point = new HandwritingReview(reader.ReadInt64(),reader.ReadInt32(),reader.ReadInt32(),
                reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32());
            ValidateCounts(point.Uses,point.Compared,point.Kept);
            if (Timestamp(point.At) is null || point.Groups is < 0 or > 800 || point.Uses > 800 ||
                point.Compared > point.Groups || point.OriginalMatches < 0 || point.OriginalMatches > point.Groups ||
                point.Matches < 0 || point.Matches > point.Groups)
                throw new InvalidDataException("Invalid review statistics.");
            bank.Reviews.Add(point);
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("Invalid handwriting data.");
        return bank;
    }

    private static long? Timestamp(long time) => time switch
    {
        0 => null,
        > 0 and <= 253402300799999 => time,
        _ => throw new InvalidDataException("Invalid review date.")
    };

    private static void ValidateCounts(int uses, int compared, int kept)
    {
        if (kept < 0 || kept > compared || compared > uses)
            throw new InvalidDataException("Invalid example statistics.");
    }

    private static double Similarity(Token example, Token candidate)
    {
        if (example.Reading != candidate.Reading || Math.Abs(Math.Log(candidate.Aspect/example.Aspect)) > .17) return 0;
        double dot = 0, a = 0, b = 0;
        for (int i = 0; i < FeatureSize; i++)
        {
            int x = candidate.Features[i], y = example.Features[i];
            dot += x*y;
            a += x*x;
            b += y*y;
        }
        return dot / Math.Sqrt(Math.Max(1,a*b));
    }

    internal static Sample? Match(List<Sample> known, Token candidate)
    {
        double best = .91;
        Sample? match = null;
        foreach (var example in known)
        {
            double score = Similarity(example.Token,candidate);
            if (score >= best) { best = score; match = example; }
        }
        return match;
    }

    // Called once when the user transfers a personalized scan to the draft.
    // First score what the user actually saw, then apply any opted-in changes.
    public int RecordReview(ScannedSheet page, string edited, bool remember)
    {
        var lines = edited.ReplaceLineEndings("\n").Split('\n');
        lock (Gate)
        {
            var bank = Load();
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            int groups = 0, original = 0, matches = 0, uses = 0, compared = 0, kept = 0;
            var changes = new List<Token>();
            foreach (var row in page.Tokens.GroupBy(t => t.Line))
            {
                var before = row.ToArray();
                var after = lines.Length == page.Lines.Length
                    ? lines[row.Key].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries) : [];
                // An insertion must never shift learning or scores onto other groups.
                bool aligned = before.Length == after.Length && before.All(t => !t.Display.Any(char.IsWhiteSpace));
                for (int i = 0; i < before.Length; i++)
                {
                    var token = before[i];
                    bool same = aligned && after[i] == token.Display;
                    if (token.Display != token.Reading)
                    {
                        uses++;
                        if (aligned) compared++;
                        if (same) kept++;
                        var sample = Match(bank.Samples,token);
                        if (sample != null && sample.Stats.Correction == token.Display)
                        {
                            var stats = sample.Stats;
                            sample.Stats = stats with {
                                Uses = checked(stats.Uses + 1), LastUsedAt = now,
                                Compared = stats.Compared + (aligned ? 1 : 0), Kept = stats.Kept + (same ? 1 : 0)
                            };
                        }
                    }
                    if (!aligned) continue;
                    groups++;
                    if (after[i] == token.Reading) original++;
                    if (same) matches++;
                    else if (remember && after[i].Length <= 64 && token.Reading.Length <= 64)
                        changes.Add(token with { Display = after[i] });
                }
            }
            foreach (var token in changes)
            {
                bank.Samples.RemoveAll(s => Similarity(s.Token,token) >= .91);
                if (token.Reading != token.Display) bank.Samples.Add(new(token,now));
            }
            bank.Reviews.Add(new(now,groups,original,matches,uses,compared,kept));
            Save(bank);
            return changes.Count;
        }
    }

    private void Save(Bank bank)
    {
        var samples = bank.Samples.TakeLast(Limit).ToArray();
        var reviews = bank.Reviews.TakeLast(ReviewLimit).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        try
        {
            using (var writer = new BinaryWriter(File.Create(temp),Encoding.UTF8))
            {
                writer.Write(samples.Length);
                foreach (var sample in samples)
                {
                    writer.Write(sample.Token.Reading);
                    writer.Write(sample.Token.Display);
                    writer.Write(sample.Token.Aspect);
                    writer.Write(sample.Token.Features);
                }
                writer.Write(StatsVersion);
                foreach (var sample in samples)
                {
                    var stats = sample.Stats;
                    writer.Write(stats.LearnedAt ?? 0);
                    writer.Write(stats.LastUsedAt ?? 0);
                    writer.Write(stats.Uses);
                    writer.Write(stats.Compared);
                    writer.Write(stats.Kept);
                }
                writer.Write(reviews.Length);
                foreach (var row in reviews)
                {
                    writer.Write(row.At);
                    writer.Write(row.Groups);
                    writer.Write(row.OriginalMatches);
                    writer.Write(row.Matches);
                    writer.Write(row.Uses);
                    writer.Write(row.Compared);
                    writer.Write(row.Kept);
                }
            }
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
    }

    public void Clear()
    {
        lock (Gate)
        {
            if (!Directory.Exists(Path.GetDirectoryName(path))) return;
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }
}
