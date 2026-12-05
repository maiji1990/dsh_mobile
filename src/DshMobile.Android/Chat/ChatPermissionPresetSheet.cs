#region

using _Microsoft.Android.Resource.Designer;
using Android.OS;
using Android.Views;
using Android.Widget;
using DshMobile.Agent.Engines;
using DshMobile.App.Ui;
using Google.Android.Material.BottomSheet;
using FragmentManager = AndroidX.Fragment.App.FragmentManager;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     DSH 会话操作权限选择弹层（全静态 XML <c>sheet_chat_permission_preset.xml</c>）。
///     仅绑定三项预设的选中态并调用 <see cref="ChatFragment" /> 下发的 <c>/permission &lt;preset&gt;</c>，
///     不在弹层内复制权限判定或拼接任何 shell 字符串。
/// </summary>
internal sealed class ChatPermissionPresetSheet : BottomSheetDialogFragment
{
    /// <summary>FragmentManager 去重与查找使用的固定 tag。</summary>
    public const string SheetTag = "dsh.chat_permission_preset.sheet";

    /// <summary>三项预设的固定展示顺序，与 XML 声明顺序一致。</summary>
    private static readonly string[] PresetOrder =
    [
        PermissionPresets.ReadOnly,
        PermissionPresets.WorkspaceWrite,
        PermissionPresets.DangerFullAccess
    ];

    private readonly ImageView[] _checks = new ImageView[3];
    private readonly View[] _rows = new View[3];
    private int _destroyed;

    /// <summary>以固定 tag 打开弹层；已存在实例时不重复压栈。</summary>
    public static void Show(FragmentManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (manager.FindFragmentByTag(SheetTag) is not null) return;

        var sheet = new ChatPermissionPresetSheet();
        // 显式转 AndroidX 基类调用实例 Show，避免与静态辅助方法同名造成绑定歧义。
        ((AndroidX.Fragment.App.DialogFragment)sheet).Show(manager, SheetTag);
    }

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetStyle(StyleNoTitle, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.sheet_chat_permission_preset, container, false)!;
        Edges.Pad(view, false, true);

        _rows[0] = view.FindViewById(ResourceConstant.Id.sheet_perm_readonly_row)!;
        _rows[1] = view.FindViewById(ResourceConstant.Id.sheet_perm_workspace_row)!;
        _rows[2] = view.FindViewById(ResourceConstant.Id.sheet_perm_danger_row)!;
        _checks[0] = view.FindViewById<ImageView>(ResourceConstant.Id.sheet_perm_readonly_check)!;
        _checks[1] = view.FindViewById<ImageView>(ResourceConstant.Id.sheet_perm_workspace_check)!;
        _checks[2] = view.FindViewById<ImageView>(ResourceConstant.Id.sheet_perm_danger_check)!;

        // 整行点击切换预设；勾选图标只做选中指示，不单独响应点击。
        for (var index = 0; index < _rows.Length; index++)
        {
            var preset = PresetOrder[index];
            _rows[index].Click += (_, _) => _ = SelectPresetAsync(preset);
        }

        return view;
    }

    public override void OnStart()
    {
        base.OnStart();
        if (Dialog is BottomSheetDialog sheet)
        {
            // 三项内容较短：直接展开，避免半收起状态遮住底部选项。
            sheet.Behavior.SkipCollapsed = true;
            sheet.Behavior.State = BottomSheetBehavior.StateExpanded;
        }

        RenderSelection();
    }

    public override void OnDestroyView()
    {
        Interlocked.Exchange(ref _destroyed, 1);
        base.OnDestroyView();
    }

    /// <summary>按父 Fragment 的当前会话预设刷新勾选态；未收到事件时默认高亮完全权限。</summary>
    private void RenderSelection()
    {
        if (Volatile.Read(ref _destroyed) != 0) return;

        var selected = (ParentFragment as ChatFragment)?.CurrentPermissionPreset
                       ?? PermissionPresets.DangerFullAccess;
        for (var index = 0; index < _rows.Length; index++)
        {
            var active = string.Equals(PresetOrder[index], selected, StringComparison.Ordinal);
            _checks[index].Visibility = active ? ViewStates.Visible : ViewStates.Gone;
            _rows[index].Selected = active;
        }
    }

    /// <summary>下发预设切换；成功后才关闭弹层，失败保留弹层并给出稳定错误提示。</summary>
    private async Task SelectPresetAsync(string preset)
    {
        if (Volatile.Read(ref _destroyed) != 0) return;
        if (ParentFragment is not ChatFragment parent) return;

        // 已是当前预设时不重复下发命令，直接收起。
        if (string.Equals(parent.CurrentPermissionPreset, preset, StringComparison.Ordinal))
        {
            DismissAllowingStateLoss();
            return;
        }

        var succeeded = await parent.SetPermissionPresetAsync(preset);
        if (Volatile.Read(ref _destroyed) != 0) return;

        if (succeeded)
        {
            DismissAllowingStateLoss();
            return;
        }

        Toast.MakeText
            (RequireContext(), ResourceConstant.String.chat_permission_switch_failed, ToastLength.Short)?.Show();
    }
}
