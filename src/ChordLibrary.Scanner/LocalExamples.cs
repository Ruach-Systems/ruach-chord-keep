using System.Security.Cryptography;
using System.Text;

namespace ChordLibrary.Scanner;

// Scanner-only storage. The library, sync queue, history and JSON export never see
// this path. Store bounded word features, not source photos, titles or whole sheets.
public sealed class LocalExamples
{
    private const int Limit = 256;
    private const int FeatureSize = 32*12;
    private readonly string path;
    private static readonly object Gate = new();

    public LocalExamples(string localDirectory, string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(owner)));
        path = Path.Combine(localDirectory,"handwriting-v1",hash+".bin");
    }

    internal List<Token> Read()
    {
        lock (Gate)
        {
            var result = new List<Token>();
            if (!File.Exists(path)) return result;
            using var stream = File.OpenRead(path);
            if (stream.Length > 512_000) throw new InvalidDataException("Clear damaged handwriting examples and retry.");
            using var reader = new BinaryReader(stream,Encoding.UTF8);
            int count = reader.ReadInt32();
            if (count is < 0 or > Limit) throw new InvalidDataException("Invalid handwriting example count.");
            for (int i=0; i<count; i++)
            {
                string raw = reader.ReadString(), corrected = reader.ReadString();
                var ratio = reader.ReadSingle();
                var features = reader.ReadBytes(FeatureSize);
                if (raw.Length > 64 || corrected.Length is 0 or > 64 || !(ratio > 0) || features.Length != FeatureSize)
                    throw new InvalidDataException("Invalid handwriting example.");
                result.Add(new(0,raw,corrected,ratio,features));
            }
            return result;
        }
    }

    internal static string? Match(List<Token> known, Token candidate)
    {
        double best = .91;
        string? match = null;
        foreach (var example in known)
        {
            if (example.Reading != candidate.Reading || Math.Abs(Math.Log(candidate.Aspect/example.Aspect)) > .17) continue;
            double dot = 0, a = 0, b = 0;
            for (int i=0; i<FeatureSize; i++)
            {
                int x = candidate.Features[i], y = example.Features[i];
                dot += x*y;
                a += x*x;
                b += y*y;
            }
            double cosine = dot / Math.Sqrt(Math.Max(1,a*b));
            if (cosine >= best) { best = cosine; match = example.Display; }
        }
        return match;
    }

    // Learn only one-to-one corrections. An inserted word or line must not
    // shift annotations onto every subsequent chord. Never change model weights.
    public int Learn(ScannedSheet page, string edited)
    {
        var lines = edited.ReplaceLineEndings("\n").Split('\n');
        if (lines.Length != page.Lines.Length) return 0;
        lock (Gate)
        {
            var examples = Read();
            int changed = 0;
            foreach (var group in page.Tokens.GroupBy(t => t.Line))
            {
                var before = group.ToArray();
                var after = lines[group.Key].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if (before.Length != after.Length || before.Any(t => t.Display.Any(char.IsWhiteSpace))) continue;
                for (int i = 0; i < before.Length; i++)
                {
                    var current = before[i];
                    if (after[i] == current.Display || after[i].Length > 64 || current.Reading.Length > 64) continue;
                    examples.RemoveAll(t => Match([t],current) is not null);
                    if (after[i] != current.Reading) examples.Add(current with { Display = after[i] });
                    changed++;
                }
            }
            if (changed == 0) return 0;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + ".tmp";
            try
            {
                using (var writer = new BinaryWriter(File.Create(temp),Encoding.UTF8))
                {
                    writer.Write(Math.Min(examples.Count,Limit));
                    foreach (var example in examples.TakeLast(Limit))
                    {
                        writer.Write(example.Reading);
                        writer.Write(example.Display);
                        writer.Write(example.Aspect);
                        writer.Write(example.Features);
                    }
                    writer.Flush();
                }
                File.Move(temp,path,true);
            }
            finally { File.Delete(temp); }
            return changed;
        }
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
