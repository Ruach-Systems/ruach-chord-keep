using Microsoft.ML.OnnxRuntime;
using System.Text;
using System.Text.RegularExpressions;

namespace ChordLibrary.Scanner;

internal readonly record struct Reading(string Text, float Confidence, bool Review = false);

internal sealed partial class Recognition : IDisposable
{
    private readonly InferenceSession glyphs;
    private InferenceSession? english;
    private readonly string glyphLabels = ReadText("labels.txt");
    private readonly Rune[] alphabet = ("\0" + ReadText("alphabet.txt") + " ").EnumerateRunes().ToArray();

    public Recognition()
    {
        OrtEnv.Instance().DisableTelemetryEvents();
        glyphs = OpenModel("glyphs.onnx");
    }

    private static Stream Resource(string name) => typeof(Recognition).Assembly
        .GetManifestResourceStream("ChordLibrary.Scanner.Model." + name)
        ?? throw new InvalidOperationException("A bundled scanner resource is missing.");

    private static string ReadText(string name)
    {
        using var reader = new StreamReader(Resource(name));
        return reader.ReadToEnd().TrimEnd('\r', '\n');
    }

    private static InferenceSession OpenModel(string name)
    {
        using var stream = Resource(name);
        var data = new byte[stream.Length];
        stream.ReadExactly(data);
        using var options = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            IntraOpNumThreads = 2, InterOpNumThreads = 1, EnableMemoryPattern = false
        };
        return new InferenceSession(data, options);
    }

    private static float[] Run(InferenceSession model, float[] input, long[] shape)
    {
        using var tensor = OrtValue.CreateTensorValueFromMemory(input, shape);
        using var options = new RunOptions();
        using var results = model.Run(options, model.InputNames, [tensor], model.OutputNames);
        return results[0].GetTensorDataAsSpan<float>().ToArray();
    }

    // A bar, dot or dash is classified relative to the line, before scaling each
    // glyph. Otherwise a period zoomed to character size can look like a letter.
    public Reading[] ReadGlyphs(InkPage page, List<Box> boxes, int lineHeight)
    {
        var data = new float[boxes.Count * 1024];
        for (int i = 0; i < boxes.Count; i++)
            page.Sample(boxes[i], data.AsSpan(i*1024,1024),32,32,3,true);
        var scores = Run(glyphs, data, [boxes.Count,1,32,32]);
        if (scores.Length != boxes.Count * glyphLabels.Length) throw new InvalidDataException("Invalid glyph dictionary.");
        var readings = new Reading[boxes.Count];
        for (int i = 0; i < boxes.Count; i++)
        {
            var box = boxes[i];
            var probs = scores.AsSpan(i*glyphLabels.Length, glyphLabels.Length);
            int best = MaxIndex(probs);
            readings[i] = box.Height < lineHeight*.32 && box.Width >= Math.Max(2*box.Height,lineHeight*.21) ? new("-", .9f)
                : box.Height < lineHeight*.31 && box.Width < lineHeight*.3 ? new(".", .81f, true)
                : new(glyphLabels[best].ToString(), probs[best]);
        }
        return readings;
    }

    private static int MaxIndex(ReadOnlySpan<float> values)
    {
        int best = 0;
        for (int i = 1; i < values.Length; i++) if (values[i] > values[best]) best = i;
        return best;
    }

    // Keep personal separators. The pattern selects a recognizer, never filters
    // its output or "repairs" an unfamiliar annotation into a suggested chord.
    [GeneratedRegex(@"^(?:[A-G][#b]?m?[0-9+]*(?:/[A-G][#b]?)?|[\[\]()|.\-])+$", RegexOptions.NonBacktracking)]
    internal static partial Regex ChordRun();

    public Reading ReadToken(InkPage page, Box box, Reading[] parts, int lineHeight)
    {
        var marks = string.Concat(parts.Select(p => p.Text));
        float confidence = parts.Min(p => p.Confidence);
        bool plausible = ChordRun().IsMatch(marks);
        bool wide = box.Width > lineHeight * (parts.Length * 1.14 + .1);
        // Short headings can look like multiple adjacent roots in the smaller
        // alphabet. Give the language model a chance to read connected words.
        bool possibleWord = marks.Length >= 3 && !marks.Any(c => "[]()/|.-#".Contains(c));
        if (plausible && confidence >= .87f && !wide && !possibleWord)
            return new(marks, confidence, parts.Any(p => p.Review));
        if (parts.Length == 1 && marks is "." or "-") return parts[0];

        var general = ReadEnglish(page, box);
        if (general.Text == marks) return new(marks, Math.Max(confidence, general.Confidence));
        if (general.Text.Length >= 3 && general.Confidence >= .70f &&
            general.Text.Count(char.IsAsciiLetterLower) >= 2 && !ChordRun().IsMatch(general.Text))
            return general with { Review = true };
        if (plausible && !wide && (confidence >= .53f || general.Text.Length == 0 ||
             (!ChordRun().IsMatch(general.Text) && confidence > .32f && parts.Length <= 4)))
            return new(marks, confidence, true);
        if (general.Text.Length == 0) return new(confidence < .32f ? "?" : marks, confidence, true);
        return general with { Review = general.Review || plausible || !ChordRun().IsMatch(general.Text) };
    }

    // PaddleOCR English PP-OCRv5 mobile. Grayscale is repeated across BGR
    // channels. Padding is normalized zero. Collapse adjacent CTC repeats only.
    private Reading ReadEnglish(InkPage page, Box box)
    {
        english ??= OpenModel("english.onnx");
        int cropWidth = Math.Clamp((int)Math.Round(38d * box.Width / box.Height) + 10, 24, 1536);
        int width = Math.Max(320, (cropWidth+7)/8*8);
        var crop = new float[cropWidth*48];
        page.Sample(box,crop,cropWidth,48,5,false);
        int plane = width*48;
        var input = new float[3*plane];
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < cropWidth; x++)
                input[y*width+x] = 1 - 2*crop[y*cropWidth+x];
        Array.Copy(input,0,input,plane,plane);
        Array.Copy(input,0,input,2*plane,plane);
        var result = Run(english,input,[1,3,48,width]);
        if (result.Length != width/8*alphabet.Length) throw new InvalidDataException("Invalid text dictionary.");
        var text = new StringBuilder();
        int previous = 0;
        float confidence = 1;
        for (int pos = 0; pos < result.Length; pos += alphabet.Length)
        {
            var probabilities = result.AsSpan(pos, alphabet.Length);
            int index = MaxIndex(probabilities);
            if (index > 0 && index != previous)
            {
                text.Append(alphabet[index].ToString());
                confidence = Math.Min(confidence, probabilities[index]);
            }
            previous = index;
        }
        return new(text.ToString().Trim(), confidence);
    }

    public void Dispose()
    {
        english?.Dispose();
        glyphs.Dispose();
    }
}
