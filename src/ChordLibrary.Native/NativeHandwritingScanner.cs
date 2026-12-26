using ChordLibrary.Core;
using ChordLibrary.Scanner;
using ChordLibrary.Shared;

namespace ChordLibrary.Native;

internal sealed class NativeHandwritingScanner : IHandwritingScanner
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private static LocalExamples Examples(string owner) => new(FileSystem.AppDataDirectory, owner);
    public HandwritingDashboard Dashboard(string owner) => Examples(owner).Dashboard();
    public void Forget(string owner) => Examples(owner).Clear();

    public async Task<HandwritingDraft?> ScanAsync(bool camera, string? owner, CancellationToken ct)
    {
        if (!await gate.WaitAsync(0,ct)) throw new InvalidOperationException("A scan is already in progress.");
        try
        {
            using var photo = await MainThread.InvokeOnMainThreadAsync(() => PickAsync(camera,ct));
            if (photo is null) return null;
            return await Task.Run(() =>
            {
                var examples = owner == null ? null : Examples(owner);
                var sheet = SheetScanner.Read(photo,examples,ct);
                ct.ThrowIfCancellationRequested();
                var lines = sheet.Lines.Select(line => new HandwritingLine(line.Text,line.Review,
                    line.Personalized,line.Top,line.Height)).ToArray();
                return new HandwritingDraft(new(lines,Convert.ToBase64String(sheet.Preview)),
                    examples == null ? null : (text, remember) => examples.RecordReview(sheet,text,remember));
            }, ct);
        }
        catch (InvalidDataException) { throw; }
        catch (OperationCanceledException) { return null; }
        catch (PermissionException)
        {
            throw new InvalidOperationException("Camera permission is needed. Allow camera access or choose an image.");
        }
        catch (Exception)
        {
            // Don't expose image paths, metadata or the platform's error details to JS.
            throw new InvalidOperationException("Could not read this sheet. Try a clear local JPEG or PNG, or turn off personal examples.");
        }
        finally { gate.Release(); }
    }

    private static async Task<MemoryStream?> PickAsync(bool camera, CancellationToken ct)
    {
#if ANDROID
        var activity = Platform.CurrentActivity as MainActivity
            ?? throw new InvalidOperationException("The camera is unavailable.");
        return await activity.PickSheetAsync(camera,ct);
#else
        var file = camera ? await MediaPicker.Default.CapturePhotoAsync()
            : await FilePicker.Default.PickAsync(new PickOptions
                { PickerTitle = "Choose a local chord sheet", FileTypes = FilePickerFileType.Images });
        if (file is null) return null;
        try
        {
            return await Task.Run(async () =>
            {
                await using var input = await file.OpenReadAsync();
                return await CopyPhotoAsync(input,ct);
            },ct);
        }
        finally
        {
            // Windows MAUI camera creates its own temporary file in the app cache.
            // Never remove a file supplied through the picker.
            if (camera && Path.GetDirectoryName(file.FullPath) is { } folder &&
                Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(FileSystem.CacheDirectory),
                    StringComparison.OrdinalIgnoreCase))
                File.Delete(file.FullPath);
        }
#endif
    }

    internal static async Task<MemoryStream> CopyPhotoAsync(Stream stream, CancellationToken ct)
    {
        const int max = 24 * 1024 * 1024;
        var data = new MemoryStream();
        try
        {
            var buffer = new byte[65536];
            int count;
            while ((count = await stream.ReadAsync(buffer,ct)) > 0)
            {
                if (data.Length + count > max) throw new InvalidDataException("Choose a picture of 24 MiB or less.");
                data.Write(buffer,0,count);
            }
            data.Position = 0;
            return data;
        }
        catch { data.Dispose(); throw; }
    }
}
