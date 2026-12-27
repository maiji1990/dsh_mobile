#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Runtime;
using DshMobile.Application.Runtime;

#endregion

namespace DshMobile.App;

/// <summary>
///     Foreground service that keeps the process (and its PRoot/DSH children) alive while the sandbox runs.
///     It does no work itself: the bridge owns the runtime. Declared in AndroidManifest.xml (specialUse + subtype),
///     hence [Register] with a fixed Java name instead of a generated [Service] entry.
/// </summary>
[Register("dshmobile.app.HarnessForegroundService")]
public sealed class HarnessForegroundService : Service
{
    private const string ChannelId = "harness";
    private const int NotificationId = 1001;
    private static readonly ForegroundServiceLifetime Lifetime = new();

    public static void Start(Context context)
    {
        Lifetime.Acquire(() =>
        {
            using var intent = new Intent(context, typeof(HarnessForegroundService));
            if (context.StartForegroundService(intent) is null)
                throw new Java.Lang.IllegalStateException("Runtime foreground service not found.");
        });
    }

    public static void Stop(Context context)
    {
        Lifetime.Release(() =>
        {
            using var intent = new Intent(context, typeof(HarnessForegroundService));
            context.StopService(intent);
        });
    }

    public override IBinder? OnBind(Intent? intent)
    {
        return null;
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var manager = (NotificationManager)GetSystemService(NotificationService)!;
        manager.CreateNotificationChannel
            (
             new NotificationChannel
                 (ChannelId, GetString(ResourceConstant.String.fgs_channel), NotificationImportance.Low)
            );

        var open = PendingIntent.GetActivity
            (this, 0, new Intent(this, typeof(MainActivity)),
             PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
        var notification = new Notification.Builder(this, ChannelId)
                          .SetContentTitle(GetString(ResourceConstant.String.app_name))
                          .SetContentText(GetString(ResourceConstant.String.fgs_text))
                          .SetSmallIcon(ResourceConstant.Drawable.ic_notification)
                          .SetContentIntent(open)
                          .SetOngoing(true)
                          .Build();

        if (OperatingSystem.IsAndroidVersionAtLeast(34))
            StartForeground(NotificationId, notification, ForegroundService.TypeSpecialUse);
        else
            StartForeground(NotificationId, notification);
        Lifetime.Promoted(() => StopSelfResult(startId));
        // Not sticky: if the system kills us, the runtime state is gone too; the user restarts explicitly.
        return StartCommandResult.NotSticky;
    }
}
