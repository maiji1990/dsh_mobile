#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Util;
using Android.Views;
using AndroidX.RecyclerView.Widget;
using DshMobile.App.Ui;
using DshMobile.Core.Files;

#endregion

namespace DshMobile.App.Files;

/// <summary>Git 变更文件列表 RecyclerView 适配器（UI-S5 无框通栏行 <c>item_git_change.xml</c> 与 <see cref="DiffUtil" />）。</summary>
internal sealed class GitChangesAdapter(Action<GitChangeEntry> onSelect) : RecyclerView.Adapter
{
    private List<GitChangeEntry> _items = [];

    public override int ItemCount => _items.Count;

    public void Submit(IReadOnlyList<GitChangeEntry> next)
    {
        var old = _items;
        var nextList = next.ToList();
        var diff = DiffUtil.CalculateDiff(new ChangeDiffCallback(old, nextList));
        _items = nextList;
        diff.DispatchUpdatesTo(this);
    }

    public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
    {
        var view = LayoutInflater.From(parent.Context)!.Inflate
            (ResourceConstant.Layout.item_git_change, parent, false)!;
        var holder = new ChangeViewHolder(view);
        view.Click += (_, _) =>
        {
            if (holder.Entry is { } entry) onSelect(entry);
        };
        return holder;
    }

    public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
    {
        ((ChangeViewHolder)holder).Bind(_items[position]);
    }

    private sealed class ChangeViewHolder(View itemView) : RecyclerView.ViewHolder(itemView)
    {
        private readonly TextView _badge = itemView.FindViewById<TextView>(ResourceConstant.Id.git_change_badge)!;
        private readonly TextView _meta = itemView.FindViewById<TextView>(ResourceConstant.Id.git_change_meta)!;
        private readonly TextView _path = itemView.FindViewById<TextView>(ResourceConstant.Id.git_change_path)!;

        public GitChangeEntry? Entry { get; private set; }

        public void Bind(GitChangeEntry entry)
        {
            Entry = entry;
            var ctx = ItemView.Context!;
            _path.Text = entry.RelativePath;
            _badge.Text = entry.Kind switch
                          {
                              GitChangeKind.Added     => "A",
                              GitChangeKind.Deleted   => "D",
                              GitChangeKind.Renamed   => "R",
                              GitChangeKind.Copied    => "C",
                              GitChangeKind.Untracked => "?",
                              GitChangeKind.Unmerged  => "U",
                              GitChangeKind.Modified  => "M",
                              _                       => entry.PorcelainCode.Trim()
                          };

            var (bg, fg) = entry.Kind switch
                           {
                               GitChangeKind.Added or GitChangeKind.Untracked => (
                                   new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_add_bg)),
                                   new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_add_fg))),
                               GitChangeKind.Deleted or GitChangeKind.Unmerged => (
                                   new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_del_bg)),
                                   new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_del_fg))),
                               _ => (
                                        ResolveAttrColor(ctx, ResourceConstant.Attribute.colorSecondaryContainer),
                                        ResolveAttrColor(ctx, ResourceConstant.Attribute.colorOnSecondaryContainer))
                           };
            _badge.BackgroundTintList = ColorStateList.ValueOf(bg);
            _badge.SetTextColor(fg);

            var parts = new List<string>(3);
            if (entry.Kind == GitChangeKind.Untracked)
            {
                parts.Add(ctx.GetString(ResourceConstant.String.git_change_untracked));
            }
            else
            {
                if (entry.IsStaged) parts.Add(ctx.GetString(ResourceConstant.String.git_change_staged));
                if (entry.IsUnstaged) parts.Add(ctx.GetString(ResourceConstant.String.git_change_unstaged));
            }

            if (!string.IsNullOrWhiteSpace(entry.PreviousRelativePath))
                parts.Add(Rows.Fmt(ctx, ResourceConstant.String.git_change_renamed_from, entry.PreviousRelativePath!));
            _meta.Text = string.Join(" · ", parts);
        }

        private static Color ResolveAttrColor(Context ctx, int attrId)
        {
            var tv = new TypedValue();
            return ctx.Theme?.ResolveAttribute(attrId, tv, true) == true
                       ? new Color(tv.Data)
                       : new Color(ctx.GetColor(Android.Resource.Color.Black));
        }
    }

    private sealed class ChangeDiffCallback
    (
        IReadOnlyList<GitChangeEntry> oldItems,
        IReadOnlyList<GitChangeEntry> newItems
    ) : DiffUtil.Callback
    {
        public override int OldListSize => oldItems.Count;
        public override int NewListSize => newItems.Count;

        public override bool AreItemsTheSame(int oldItemPosition, int newItemPosition)
        {
            return string.Equals
                (
                 oldItems[oldItemPosition].RelativePath, newItems[newItemPosition].RelativePath,
                 StringComparison.Ordinal
                );
        }

        public override bool AreContentsTheSame(int oldItemPosition, int newItemPosition)
        {
            return oldItems[oldItemPosition] == newItems[newItemPosition];
        }
    }
}
