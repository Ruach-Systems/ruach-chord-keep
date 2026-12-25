namespace ChordLibrary.Shared;

// Only the visible, transposed plain text crosses the secondary display boundary.
public sealed record ReaderOutput(string Title, string Text, int FontSize, double Progress);

public interface IAppPlatform
{
    string DataDirectory { get; }
    bool IsNative { get; }
    string AppVersion => string.Empty;
    bool SupportsQrImport => false;
    IHandwritingScanner? Handwriting => null;
    Task SetPerformanceActiveAsync(bool active) => Task.CompletedTask;
    Task<bool> SetReaderFullscreenAsync(bool enabled) => Task.FromResult(!enabled);
    Task<bool> ShowReaderOutputAsync(ReaderOutput? output, bool opening) => Task.FromResult(output is null);
    Task<bool> ScrollReaderOutputAsync(double progress) => Task.FromResult(false);
    string OAuthRedirectUri { get; }
    Task<string?> PickJsonAsync();
    Task ExportAsync(string filename, string json);
    Task<string?> ReadQrAsync(bool camera);
    Task<Uri> AuthenticateAsync(Uri authorizationUri, CancellationToken cancellationToken = default);
}
