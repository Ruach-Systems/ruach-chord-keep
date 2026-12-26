using ChordLibrary.Core;

namespace ChordLibrary.Shared;

public sealed record HandwritingLine(string Text, bool Review, bool Personalized, int Top, int Height);
public sealed record HandwritingPreview(HandwritingLine[] Lines, string Image);
public sealed record HandwritingDraft(HandwritingPreview Preview, Func<string,bool,int>? RecordReview);

public interface IHandwritingScanner
{
    Task<HandwritingDraft?> ScanAsync(bool camera, string? owner, CancellationToken ct);
    HandwritingDashboard Dashboard(string owner);
    void Forget(string owner);
}

// One review at a time, tied to the current library. Called on the Blazor dispatcher.
public sealed class HandwritingSession(AppSession session, IHandwritingScanner scanner, CancellationToken lifetime = default)
{
    private sealed record ScanRequest(string Id, LocalLibraryStore Store, string Profile, CancellationTokenSource Stop);
    private ScanRequest? scan;
    private HandwritingDraft? draft;

    // No account ID, project or path from JavaScript is trusted. Guests explicitly
    // select a local name each time so arbitrary guests never share a default bank.
    private string ExampleOwner(string? guest)
    {
        if (session.HasAccountLibrary)
            return "account\n" + session.Options!.Validate().AbsoluteUri + "\n" + session.ProfileId;
        guest = guest?.Trim();
        if (string.IsNullOrEmpty(guest) || guest.Length > 64 || guest.Any(char.IsControl))
            throw new ArgumentException("Enter a local writer name or turn off personal examples.");
        return "guest\n" + guest;
    }

    private bool CurrentScan(ScanRequest request) => ReferenceEquals(scan, request)
        && request.Profile == session.ProfileId && ReferenceEquals(session.Store, request.Store)
        && !request.Stop.IsCancellationRequested;

    public async Task<HandwritingPreview?> ScanHandwriting(string id, bool camera, bool personal, string? guest)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 80) throw new ArgumentException("Invalid scan ID.");
        var owner = personal ? ExampleOwner(guest) : null;
        StopScan();
        var request = new ScanRequest(id,session.Store,session.ProfileId,
            CancellationTokenSource.CreateLinkedTokenSource(lifetime));
        scan = request;
        try
        {
            var result = await scanner.ScanAsync(camera,owner,request.Stop.Token);
            if (!CurrentScan(request)) return null;
            draft = result is null || personal ? result : result with { RecordReview = null };
            return result?.Preview;
        }
        catch (OperationCanceledException) { return null; }
        finally { if (ReferenceEquals(scan,request) && draft is null) StopScan(); }
    }

    public int? AcceptHandwriting(string id, string? reviewed, bool remember)
    {
        if (scan is not { } request || request.Id != id || !CurrentScan(request) || draft is null)
            throw new InvalidOperationException("The library changed. Scan the sheet again.");
        int? count = 0;
        if (reviewed is not null && draft.RecordReview is { } record)
        {
            if (reviewed.Length > LibraryValidation.MaximumContentLength)
                throw new InvalidOperationException("Use a shorter sheet.");
            try { count = record(reviewed, remember); }
            catch (Exception e) when (!remember && e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // Keep the reviewed text usable even when local statistics cannot be written.
                count = null;
            }
        }
        StopScan();
        return count;
    }

    public void CancelHandwriting(string id)
    {
        if (scan?.Id == id) StopScan();
    }

    public HandwritingDashboard GetHandwritingDashboard(string? guest)
    {
        if (scan is not null) throw new InvalidOperationException("Finish the current scan before opening the dashboard.");
        return scanner.Dashboard(ExampleOwner(guest));
    }

    public void ForgetHandwriting(string? guest)
    {
        if (scan is not null) throw new InvalidOperationException("Finish the current scan before clearing examples.");
        scanner.Forget(ExampleOwner(guest));
    }

    public void StopScan()
    {
        var request = scan;
        scan = null;
        draft = null;
        request?.Stop.Cancel();
        request?.Stop.Dispose();
    }
}
