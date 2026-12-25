using Android.App;
using Android.Runtime;

namespace ChordLibrary.Native;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	public override void OnCreate()
	{
		base.OnCreate();
		if (CacheDir?.AbsolutePath is { } cache) MainActivity.RemoveInterruptedCaptures(cache);
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
