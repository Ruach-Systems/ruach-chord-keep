using Android.App;
using Android.Content;
using Android.Provider;
using AndroidUri = Android.Net.Uri;

namespace ChordLibrary.Native;

public partial class MainActivity
{
    private const int SheetRequest = 38041;
    private TaskCompletionSource<(Result Code, AndroidUri? Uri)>? sheetRequest;

    // If Android killed the app with a camera open, the normal finally block
    // could not run. Only remove our own GUID-named captures at process startup.
    internal static void RemoveInterruptedCaptures(string cache)
    {
        string directory = Path.Combine(cache,"sheet-captures");
        if (!Directory.Exists(directory)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.jpg"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out _)) File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // Direct local content streams avoid copying imported photos into a gallery.
    // Capture uses a private, short-lived cache file and no storage permission.
    internal async Task<MemoryStream?> PickSheetAsync(bool camera, CancellationToken ct)
    {
        if (sheetRequest != null) return null;
        if (camera && await Permissions.RequestAsync<Permissions.Camera>() != PermissionStatus.Granted)
            throw new PermissionException("Camera permission denied.");
        ct.ThrowIfCancellationRequested();
        using var intent = new Intent(camera ? MediaStore.ActionImageCapture : Intent.ActionOpenDocument);
        string? path = null;
        AndroidUri? output = null;
        try
        {
            if (camera)
            {
                var dir = Path.Combine(FileSystem.CacheDirectory,"sheet-captures");
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir,Guid.NewGuid().ToString("N") + ".jpg");
                using var file = new Java.IO.File(path);
                output = AndroidX.Core.Content.FileProvider.GetUriForFile(this,PackageName + ".sheets",file);
                intent.PutExtra(MediaStore.ExtraOutput, output);
                intent.ClipData = ClipData.NewRawUri("Sheet",output);
                intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            }
            else
            {
                intent.SetType("image/*");
                intent.AddCategory(Intent.CategoryOpenable);
                intent.PutExtra(Intent.ExtraLocalOnly,true);
            }
            sheetRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
            StartActivityForResult(intent,SheetRequest);
            var result = await sheetRequest.Task;
            if (result.Code != Result.Ok) return null;
            return await Task.Run(async () =>
            {
                await using var stream = path != null ? File.OpenRead(path) :
                    result.Uri?.Scheme == "content" ? ContentResolver?.OpenInputStream(result.Uri) : null;
                if (stream == null) throw new InvalidDataException("Choose a local image file.");
                return await NativeHandwritingScanner.CopyPhotoAsync(stream,ct);
            },ct);
        }
        finally
        {
            sheetRequest = null;
            try
            {
                if (output != null) RevokeUriPermission(output,ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission);
            }
            finally { if (path != null) File.Delete(path); }
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode,resultCode,data);
        if (requestCode == SheetRequest) sheetRequest?.TrySetResult((resultCode,data?.Data));
    }

    protected override void OnDestroy()
    {
        sheetRequest?.TrySetCanceled();
        base.OnDestroy();
    }
}
