#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Graphics;
using Android.Views;
using AndroidX.RecyclerView.Widget;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Presentation;
using DshMobile.App.Credentials;
using DshMobile.App.Ui;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.Chip;
using Google.Android.Material.Snackbar;
using FragmentManager = AndroidX.Fragment.App.FragmentManager;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     UI-S4 模型与推理档位底部选择器（<see cref="BottomSheetDialogFragment" />）：
///     顶部一条统一的推理档位分段芯片，模型列表按 Provider 分组并以约 48dp 紧凑单行呈现，
///     当前使用模型优先高亮；整个过程不重复为每个模型渲染档位按钮。
///     配置变更后由 Fragment 重建，tag 去重避免重复弹窗。
/// </summary>
internal sealed class ModelPickerDialog : BottomSheetDialogFragment
{
    public const string SheetTag = "dsh.model_picker.bottom_sheet";

    private const int ViewTypeProviderHeader = 0;
    private const int ViewTypeModel = 1;
    private PickerAdapter _adapter = null!;
    private ChipGroup _effortChips = null!;
    private View _effortSection = null!;
    private TextView _empty = null!;
    private bool _isApplying;
    private RecyclerView _list = null!;
    private int _renderPosted;

    private ChatViewModel _vm = null!;

    /// <summary>以 tag 去重打开选择器；已存在实例时直接复用。</summary>
    public static void Show(FragmentManager manager)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (manager.FindFragmentByTag(SheetTag) is null) new ModelPickerDialog().Show(manager, SheetTag);
    }

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetStyle(StyleNoTitle, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.sheet_model_picker, container, false)!;
        Edges.Pad(view, false, true);

        _vm = DshMobileApplication.Current.Bridge.Agent.Chat;
        _list = view.FindViewById<RecyclerView>(ResourceConstant.Id.model_picker_list)!;
        _effortSection = view.FindViewById(ResourceConstant.Id.model_picker_effort_section)!;
        _effortChips = view.FindViewById<ChipGroup>(ResourceConstant.Id.model_picker_effort_chips)!;
        _empty = view.FindViewById<TextView>(ResourceConstant.Id.model_picker_empty)!;

        _adapter = new PickerAdapter(spec => _ = ApplySelectionAsync(spec));
        _list.SetLayoutManager(new LinearLayoutManager(RequireContext()));
        _list.SetAdapter(_adapter);

        view.FindViewById<MaterialButton>(ResourceConstant.Id.model_picker_creds_btn)!.Click += (_, _) =>
        {
            DismissAllowingStateLoss();
            StartActivity(new Intent(RequireContext(), typeof(CredentialsActivity)));
        };

        return view;
    }

    public override void OnStart()
    {
        base.OnStart();
        // 全展开并禁止半收起，让顶部档位条与长列表都可直接操作。
        if (Dialog is BottomSheetDialog sheet)
        {
            sheet.Behavior.SkipCollapsed = true;
            sheet.Behavior.State = BottomSheetBehavior.StateExpanded;
        }

        _vm.StateChanged += OnChatStateChanged;
        Render();
    }

    public override void OnStop()
    {
        _vm.StateChanged -= OnChatStateChanged;
        base.OnStop();
    }

    private void OnChatStateChanged(ChatUiState _)
    {
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        if (Interlocked.Exchange(ref _renderPosted, 1) == 0)
            Activity?.RunOnUiThread
                (() =>
                 {
                     Volatile.Write(ref _renderPosted, 0);
                     if (View is not null && IsAdded) Render();
                 }
                );
    }

    private void Render()
    {
        var state = _vm.State;
        var groups = state.ModelGroups ?? [];
        var rows = BuildRows(groups, state.CurrentModel);
        _adapter.Submit(rows);
        _empty.Visibility = rows.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        _list.Visibility = rows.Count == 0 ? ViewStates.Gone : ViewStates.Visible;
        RenderEffortBar(state, groups);
    }

    private List<PickerRow> BuildRows
    (
        IReadOnlyList<ModelProviderGroupView> groups,
        ModelSelectionSpec? current
    )
    {
        var rows = new List<PickerRow>();
        var currentGroup = current is null
                               ? null
                               : groups.FirstOrDefault
                                   (g => string.Equals(g.Id, current.Provider, StringComparison.Ordinal));
        var currentModel = currentGroup is null || current is null
                               ? null
                               : currentGroup.Models.FirstOrDefault
                                   (m => string.Equals(m.Id, current.Model, StringComparison.Ordinal));

        if (currentGroup is not null && currentModel is not null)
        {
            rows.Add
                (new ProviderHeaderRow(GetString(ResourceConstant.String.chat_model_current_section) ?? string.Empty));
            rows.Add(new ModelRow(currentGroup, currentModel, true, current!.ReasoningEffort));
        }

        foreach (var group in groups)
        {
            var models = group.Models
                              .Where
                                   (m => currentGroup is null
                                      || currentModel is null
                                      || !(string.Equals(group.Id, currentGroup.Id, StringComparison.Ordinal)
                                        && string.Equals(m.Id, currentModel.Id, StringComparison.Ordinal))
                                   )
                              .ToArray();
            if (models.Length == 0) continue;

            var title = string.IsNullOrWhiteSpace(group.Name) ? group.Id : group.Name;
            rows.Add(new ProviderHeaderRow(title));
            foreach (var model in models) rows.Add(new ModelRow(group, model, false, model.DefaultReasoningEffort));
        }

        return rows;
    }

    private void RenderEffortBar(ChatUiState state, IReadOnlyList<ModelProviderGroupView> groups)
    {
        _effortChips.RemoveAllViews();
        var current = state.CurrentModel;
        var group = current is null
                        ? null
                        : groups.FirstOrDefault(g => string.Equals(g.Id, current.Provider, StringComparison.Ordinal));
        var model = group is null || current is null
                        ? null
                        : group.Models.FirstOrDefault
                            (m => string.Equals(m.Id, current.Model, StringComparison.Ordinal));
        if (group is null || model is null || model.ReasoningEfforts.Count == 0)
        {
            _effortSection.Visibility = ViewStates.Gone;
            return;
        }

        _effortSection.Visibility = ViewStates.Visible;
        var activeEffort = current!.ReasoningEffort ?? model.DefaultReasoningEffort;
        var inflater = LayoutInflater.From(RequireContext())!;
        foreach (var effort in model.ReasoningEfforts)
        {
            var chip = (Chip)inflater.Inflate(ResourceConstant.Layout.item_model_effort_chip, _effortChips, false)!;
            chip.Id = View.GenerateViewId();
            chip.Text = effort.Name;
            chip.Checked = string.Equals(activeEffort, effort.Id, StringComparison.OrdinalIgnoreCase);
            var selection = new ModelSelectionSpec(group.Id, model.Id, effort.Id);
            chip.Click += (_, _) => _ = ApplySelectionAsync(selection);
            _effortChips.AddView(chip);
        }
    }

    private async Task ApplySelectionAsync(ModelSelectionSpec selection)
    {
        if (_isApplying) return;

        _isApplying = true;
        var context = Context;
        try
        {
            await _vm.SelectModelAsync(selection).ConfigureAwait(false);
            var state = _vm.State;
            Activity?.RunOnUiThread
                (() =>
                 {
                     _isApplying = false;
                     if (state.FailureCode is { } failureCode)
                     {
                         if (View is { } root)
                             Snackbar.Make
                                 (
                                  root,
                                  Rows.Fmt
                                      (
                                       RequireContext(), ResourceConstant.String.chats_inline_action_failed, failureCode
                                      ),
                                  Snackbar.LengthLong
                                 ).Show();
                         return;
                     }

                     if (context is not null)
                         Toast.MakeText
                             (
                              context,
                              Rows.Fmt
                                  (
                                   context, ResourceConstant.String.chat_model_switched,
                                   state.ModelLabel ?? selection.Model
                                  ),
                              ToastLength.Short
                             )?.Show();
                     DismissAllowingStateLoss();
                 }
                );
        }
        catch (OperationCanceledException)
        {
            Activity?.RunOnUiThread(() => _isApplying = false);
        }
    }

    private abstract record PickerRow;

    private sealed record ProviderHeaderRow(string Title) : PickerRow;

    private sealed record ModelRow
    (
        ModelProviderGroupView Group,
        ModelInfoView Model,
        bool IsCurrent,
        string? ReasoningEffort
    ) : PickerRow;

    private sealed class PickerAdapter(Action<ModelSelectionSpec> onSelected) : RecyclerView.Adapter
    {
        private IReadOnlyList<PickerRow> _rows = [];

        public override int ItemCount => _rows.Count;

        public void Submit(IReadOnlyList<PickerRow> rows)
        {
            _rows = rows;
            NotifyDataSetChanged();
        }

        public override int GetItemViewType(int position)
        {
            return _rows[position] is ProviderHeaderRow ? ViewTypeProviderHeader : ViewTypeModel;
        }

        public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
        {
            var inflater = LayoutInflater.From(parent.Context)!;
            if (viewType == ViewTypeProviderHeader)
                return new HeaderHolder
                    ((TextView)inflater.Inflate(ResourceConstant.Layout.item_model_provider_header, parent, false)!);
            return new ModelHolder
                (inflater.Inflate(ResourceConstant.Layout.item_model_picker_row, parent, false)!, onSelected);
        }

        public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
        {
            switch (_rows[position])
            {
                case ProviderHeaderRow header:
                    ((HeaderHolder)holder).Bind(header.Title);
                    break;
                case ModelRow row:
                    ((ModelHolder)holder).Bind(row);
                    break;
            }
        }

        private sealed class HeaderHolder(TextView title) : RecyclerView.ViewHolder(title)
        {
            public void Bind(string text)
            {
                title.Text = text;
            }
        }

        private sealed class ModelHolder : RecyclerView.ViewHolder
        {
            private readonly View _check;
            private readonly TextView _name;
            private readonly Action<ModelSelectionSpec> _onSelected;
            private readonly MaterialCardView _row;
            private ModelSelectionSpec? _spec;

            public ModelHolder(View itemView, Action<ModelSelectionSpec> onSelected) : base(itemView)
            {
                _onSelected = onSelected;
                _row = (MaterialCardView)itemView;
                _name = itemView.FindViewById<TextView>(ResourceConstant.Id.model_row_name)!;
                _check = itemView.FindViewById(ResourceConstant.Id.model_row_check)!;
                itemView.Click += (_, _) =>
                {
                    if (_spec is { } spec) _onSelected(spec);
                };
            }

            public void Bind(ModelRow row)
            {
                _name.Text = string.IsNullOrWhiteSpace(row.Model.Name) ? row.Model.Id : row.Model.Name;
                _name.SetTextColor
                    (
                     new Color
                         (
                          Rows.Color
                              (
                               _name,
                               row.IsCurrent
                                   ? ResourceConstant.Attribute.colorPrimary
                                   : ResourceConstant.Attribute.colorOnSurface
                              )
                         )
                    );
                _row.SetCardBackgroundColor
                    (
                     new Color
                         (
                          row.IsCurrent
                              ? _row.Context!.GetColor(ResourceConstant.Color.dshm_selected_tint)
                              : Color.Transparent
                         )
                    );
                _check.Visibility = row.IsCurrent ? ViewStates.Visible : ViewStates.Gone;
                _spec = new ModelSelectionSpec(row.Group.Id, row.Model.Id, row.ReasoningEffort);
            }
        }
    }
}
