namespace DshMobile.Runtime.Automation.Relay;

public static class LaunchMediators
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "com.vivo.doubleinstance",
        "com.android.intentresolver"
    };

    public static bool IsMediator(string? packageName)
    {
        return packageName is not null && Known.Contains(packageName);
    }
}
