#region

using Android.Content;
using DshMobile.Application;

#endregion

namespace DshMobile.App.Bridge;

/// <summary><see cref="IForegroundServiceController" /> backed by <see cref="HarnessForegroundService" />.</summary>
internal sealed class AndroidForegroundService(Context context) : IForegroundServiceController
{
    public void Acquire()
    {
        try
        {
            HarnessForegroundService.Start(context);
        }
        catch (Exception ex) when (ex is Java.Lang.IllegalStateException or Java.Lang.SecurityException)
        {
            throw new ForegroundServiceUnavailableException(ex);
        }
    }

    public void Release()
    {
        HarnessForegroundService.Stop(context);
    }
}
