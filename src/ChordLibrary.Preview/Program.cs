using ChordLibrary.Core;
using ChordLibrary.Core.Supabase;
using ChordLibrary.Preview;
using ChordLibrary.Shared;
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://127.0.0.1:5288");
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options => options.DetailedErrors = builder.Environment.IsDevelopment())
    // JS interop embeds file contents as a JSON string. Allow for escaped quotes and backslashes
    // plus the invocation envelope. Core still enforces the decoded UTF-8 limit.
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 2L * LibraryValidation.MaximumImportBytes + 64 * 1024);
builder.Services.AddScoped<IAppPlatform,PreviewPlatform>();
builder.Services.AddScoped<ISecretStore,PreviewSecretStore>();
builder.Services.AddSingleton(AppDefaults.Load());
builder.Services.AddScoped<AppSession>();
builder.Services.AddScoped<AppBackNavigation>();
builder.Services.AddScoped<AppSyncSignals>();
builder.Services.AddScoped<PerformanceLifecycle>();
builder.Services.AddSingleton(new HttpClient { Timeout = TimeSpan.FromSeconds(45) });
var app = builder.Build();
app.UseAntiforgery();
app.UseStaticFiles();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
