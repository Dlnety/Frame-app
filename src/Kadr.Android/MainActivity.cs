using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using AndroidUri = Android.Net.Uri;

namespace Kadr.Mobile;

[Activity(Label = "Кадр", MainLauncher = true, Exported = true, Icon = "@drawable/kadr_icon",
    Theme = "@style/KadrTheme", ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity
{
    private const int PhotoRequest = 0x4B11;
    private TaskCompletionSource<AndroidUri?>? photoRequest;

    internal static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        Current = this;
        base.OnCreate(savedInstanceState);
    }

    internal async Task<AndroidUri?> PickPhoto()
    {
        photoRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool nativePicker = OperatingSystem.IsAndroidVersionAtLeast(33);
        using var picker = new Intent(nativePicker ? MediaStore.ActionPickImages : Intent.ActionGetContent);
        picker.SetType("image/*");
        try
        {
#pragma warning disable CS0618 // The Avalonia Activity forwards this platform callback.
            try { StartActivityForResult(picker, PhotoRequest); }
            catch (ActivityNotFoundException) when (nativePicker)
            {
                using var fallback = new Intent(Intent.ActionGetContent).SetType("image/*");
                StartActivityForResult(fallback, PhotoRequest);
            }
#pragma warning restore CS0618
            return await photoRequest.Task;
        }
        finally { photoRequest = null; }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == PhotoRequest)
            photoRequest?.TrySetResult(resultCode == Result.Ok ? data?.Data : null);
    }

    protected override void OnDestroy()
    {
        if (Current == this)
            Current = null;
        photoRequest?.TrySetResult(null);
        base.OnDestroy();
    }
}

[Application(AllowBackup = false)]
public sealed class AndroidApp(IntPtr handle, JniHandleOwnership ownership)
    : AvaloniaAndroidApplication<MobileApp>(handle, ownership)
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder) => base.CustomizeAppBuilder(builder).WithInterFont();
}
