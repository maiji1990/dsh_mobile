#region

using Android.Content;
using Android.Runtime;
using Android.Util;
using Android.Views;

#endregion

namespace DshMobile.App.Terminal;

/// <summary>
///     S1 spike (ADR-0041 PR-TERM-4 / N-TERM4-01): a <c>[Register]</c> custom View that XML must be able to instantiate in
///     a
///     Release build with <c>TrimMode=full</c>. It draws nothing; the developer-options button inflates it and reports.
/// </summary>
[Register("io.github.maiji1990.dshmobile.TerminalSpikeView")]
#pragma warning disable CS0618 // Android's linker still honours Preserve; DynamicDependency cannot annotate a type.
[Preserve(AllMembers = true)]
#pragma warning restore CS0618
public sealed class TerminalSpikeView : View
{
    public TerminalSpikeView(Context context)
        : base(context)
    {
    }

    public TerminalSpikeView(Context context, IAttributeSet? attrs)
        : base(context, attrs)
    {
    }

    public TerminalSpikeView(Context context, IAttributeSet? attrs, int defStyleAttr)
        : base(context, attrs, defStyleAttr)
    {
    }

    public TerminalSpikeView(IntPtr javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }
}
