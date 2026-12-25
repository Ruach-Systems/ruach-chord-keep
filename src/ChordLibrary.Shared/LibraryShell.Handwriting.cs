using Microsoft.JSInterop;

namespace ChordLibrary.Shared;

public partial class LibraryShell
{
    private HandwritingSession? handwriting;
    private HandwritingSession Handwriting => handwriting ??= new(Session, Platform.Handwriting ??
        throw new InvalidOperationException("Handwriting is available in the native app."), lifetime.Token);

    [JSInvokable]
    public Task<HandwritingPreview?> ScanHandwriting(string id, bool camera, bool personal, string? guest) =>
        Handwriting.ScanHandwriting(id, camera, personal, guest);

    [JSInvokable]
    public int AcceptHandwriting(string id, string? corrections) => Handwriting.AcceptHandwriting(id, corrections);

    [JSInvokable]
    public void CancelHandwriting(string id) => handwriting?.CancelHandwriting(id);

    [JSInvokable]
    public void ForgetHandwriting(string? guest) => Handwriting.ForgetHandwriting(guest);

    private void StopScan() => handwriting?.StopScan();
}
