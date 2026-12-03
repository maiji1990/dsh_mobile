using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using AndroidX.RecyclerView.Widget;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Presentation;
using DshMobile.App.Bridge;
using DshMobile.App.Ui;
using Google.Android.Material.AppBar;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using Google.Android.Material.TextField;
using OperationCanceledException = System.OperationCanceledException;

namespace DshMobile.App.Plugins;

/// <summary>
/// 插件独立实时配置页（ADR-0034 / P0 配置容器收敛）：
/// 复用 <see cref="PluginDetailViewModel"/> 与既有 <see cref="PluginConfigAdapter"/>，
/// 100% 绑定 <c>activity_plugin_config</c> 静态 XML，负责加载、字段保存与恢复默认；
/// 密钥编辑弹窗遵循 <see cref="SecretInputProtection"/>，绝不在状态或日志中保留明文。
/// </summary>
[Activity(
    Label = "@string/plugin_detail_config_title",
    Exported = false,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
    WindowSoftInputMode = SoftInput.AdjustResize)]
public sealed class PluginConfigActivity : AppCompatActivity
{
    /// <summary>Intent 附加项：插件包名或 entryId。</summary>
    public const string ExtraTarget = "extra_plugin_config_target";

    /// <summary>Intent 附加项：详情页已知的展示标题，可为空。</summary>
    public const string ExtraTitle = "extra_plugin_config_title";

    private BridgeHost _bridge = null!;
    private PluginDetailViewModel _viewModel = null!;
    private PluginConfigAdapter _configAdapter = null!;

    private View _root = null!;
    private View _scrollContent = null!;
    private MaterialToolbar _toolbar = null!;
    private LinearProgressIndicator _progress = null!;
    private TextView _subtitleView = null!;
    private View _liveBadge = null!;
    private View _readOnlyBanner = null!;
    private View _actionsRow = null!;
    private MaterialButton _resetAllButton = null!;
    private MaterialButton _resetPreserveButton = null!;
    private View _feedbackBanner = null!;
    private TextView _feedbackText = null!;
    private TextView _emptyView = null!;
    private RecyclerView _configList = null!;

    private readonly CancellationTokenSource _lifecycleCts = new();
    private string _target = string.Empty;
    private string? _initialTitle;
    private int _renderScheduled;
    private int _destroyed;

    /// <summary>创建独立配置页跳转 Intent；<paramref name="title"/> 仅用于首帧标题占位。</summary>
    public static Intent CreateIntent(Context context, string target, string? title)
    {
        ArgumentNullException.ThrowIfNull(context);
        var intent = new Intent(context, typeof(PluginConfigActivity));
        intent.PutExtra(ExtraTarget, target ?? string.Empty);
        if (!string.IsNullOrWhiteSpace(title))
        {
            intent.PutExtra(ExtraTitle, title);
        }
        return intent;
    }

    /// <inheritdoc />
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        _target = Intent?.GetStringExtra(ExtraTarget)?.Trim() ?? string.Empty;
        _initialTitle = Intent?.GetStringExtra(ExtraTitle);
        if (string.IsNullOrWhiteSpace(_target))
        {
            Finish();
            return;
        }

        Edges.Enable(Window!);
        SetContentView(Resource.Layout.activity_plugin_config);
        BindViews();
        ConfigureToolbar();
        ConfigureConfigList();
        WireResetActions();

        _bridge = DshMobileApplication.Current.Bridge;
        _viewModel = _bridge.Agent.CreatePluginDetailViewModel();
        _viewModel.StateChanged += OnStateChanged;

        _progress.Visibility = ViewStates.Visible;
        _ = LoadAsync();
    }

    /// <inheritdoc />
    protected override void OnDestroy()
    {
        if (Interlocked.Exchange(ref _destroyed, 1) == 0)
        {
            if (_viewModel is not null)
            {
                _viewModel.StateChanged -= OnStateChanged;
                _ = _viewModel.DisposeAsync().AsTask();
            }

            try
            {
                _lifecycleCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // 页面已释放：取消属于幂等收尾，无需再抛给宿主。
            }

            _lifecycleCts.Dispose();
        }

        base.OnDestroy();
    }

    private void BindViews()
    {
        _root = FindViewById<View>(Resource.Id.plugin_config_root)!;
        _scrollContent = FindViewById<View>(Resource.Id.plugin_config_content)!;
        _toolbar = FindViewById<MaterialToolbar>(Resource.Id.plugin_config_toolbar)!;
        _progress = FindViewById<LinearProgressIndicator>(Resource.Id.plugin_config_progress)!;
        _subtitleView = FindViewById<TextView>(Resource.Id.plugin_config_subtitle)!;
        _liveBadge = FindViewById<View>(Resource.Id.plugin_config_live_badge)!;
        _readOnlyBanner = FindViewById<View>(Resource.Id.plugin_config_readonly_banner)!;
        _actionsRow = FindViewById<View>(Resource.Id.plugin_config_actions_row)!;
        _resetAllButton = FindViewById<MaterialButton>(Resource.Id.plugin_config_reset_all_btn)!;
        _resetPreserveButton = FindViewById<MaterialButton>(Resource.Id.plugin_config_reset_preserve_btn)!;
        _feedbackBanner = FindViewById<View>(Resource.Id.plugin_config_feedback_banner)!;
        _feedbackText = FindViewById<TextView>(Resource.Id.plugin_config_feedback_text)!;
        _emptyView = FindViewById<TextView>(Resource.Id.plugin_config_empty)!;
        _configList = FindViewById<RecyclerView>(Resource.Id.plugin_config_list)!;

        // 根视图统一让位系统栏、刘海与软键盘，避免内容被遮挡。
        ViewCompat.SetOnApplyWindowInsetsListener(_root, new Edges.Listener((view, insets) =>
        {
            var bars = insets.GetInsets(WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout())!;
            var ime = insets.GetInsets(WindowInsetsCompat.Type.Ime())!;
            view.SetPadding(bars.Left, bars.Top, bars.Right, Math.Max(bars.Bottom, ime.Bottom));
            return insets;
        }));
        Edges.ClampMaxWidth(_scrollContent);
    }

    private void ConfigureToolbar() => _toolbar.NavigationClick += (_, _) => Finish();

    private void ConfigureConfigList()
    {
        _configList.NestedScrollingEnabled = false;
        _configList.SetLayoutManager(new LinearLayoutManager(this));
        _configAdapter = new PluginConfigAdapter(
            OnConfigBooleanToggled,
            OnConfigEditFieldRequested,
            OnConfigSelectOptionRequested,
            OnConfigResetFieldRequested);
        _configList.SetAdapter(_configAdapter);
    }

    private void WireResetActions()
    {
        _resetAllButton.Click += (_, _) => ConfirmResetSettings(preserveSecrets: false);
        _resetPreserveButton.Click += (_, _) => ConfirmResetSettings(preserveSecrets: true);
    }

    private async Task LoadAsync()
    {
        var ct = _lifecycleCts.Token;
        try
        {
            await _viewModel
                .LoadInstalledAsync(_target, ResolvePreferredLanguage(), ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 页面销毁导致取消：保持静默。
        }
        catch (ObjectDisposedException)
        {
            // ViewModel 已随页面释放：不再继续渲染。
        }
    }

    private static string ResolvePreferredLanguage()
    {
        var tag = Java.Util.Locale.Default?.ToLanguageTag();
        return string.IsNullOrWhiteSpace(tag) ? "zh-CN" : tag;
    }

    private void OnStateChanged(PluginDetailUiState _) => ScheduleRender();

    /// <summary>状态可能来自后台线程：合并到主线程渲染一次，页面销毁后停止。</summary>
    private void ScheduleRender()
    {
        if (Volatile.Read(ref _destroyed) != 0)
        {
            return;
        }

        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
        {
            RunOnUiThread(() =>
            {
                Volatile.Write(ref _renderScheduled, 0);
                if (Volatile.Read(ref _destroyed) == 0)
                {
                    Render(_viewModel.State);
                }
            });
        }
    }

    private void Render(PluginDetailUiState state)
    {
        var busy = state.IsLoading || state.IsSavingConfig || _bridge.IsBusy;
        _progress.Visibility = busy ? ViewStates.Visible : ViewStates.Gone;

        var resolvedTitle = !string.IsNullOrWhiteSpace(state.Title)
            ? state.Title.Trim()
            : (!string.IsNullOrWhiteSpace(_initialTitle)
                ? _initialTitle!.Trim()
                : (!string.IsNullOrWhiteSpace(state.PackageName) ? state.PackageName.Trim() : _target));
        _toolbar.Title = string.IsNullOrWhiteSpace(resolvedTitle)
            ? GetString(Resource.String.plugin_detail_config_title)
            : resolvedTitle;
        RenderSubtitle(state);

        var hasFields = state.IsInstalled && state.HasSettings && state.ConfigFields.Count > 0;
        if (!hasFields)
        {
            _liveBadge.Visibility = ViewStates.Gone;
            _readOnlyBanner.Visibility = ViewStates.Gone;
            _actionsRow.Visibility = ViewStates.Gone;
            _configList.Visibility = ViewStates.Gone;
            _emptyView.Visibility = state.IsLoading ? ViewStates.Gone : ViewStates.Visible;
            _emptyView.SetText(Resource.String.plugin_detail_config_none);
            RenderFeedback(state);
            return;
        }

        _emptyView.Visibility = ViewStates.Gone;
        _liveBadge.Visibility = state.SettingsWritable ? ViewStates.Visible : ViewStates.Gone;
        _readOnlyBanner.Visibility = state.SettingsWritable ? ViewStates.Gone : ViewStates.Visible;

        var hasSecrets = state.SecretSlots.Count > 0 ||
                         state.ConfigFields.Any(static field => field.Kind == PluginConfigFieldKind.Secret);
        _actionsRow.Visibility = state.SettingsWritable ? ViewStates.Visible : ViewStates.Gone;
        // 存在密钥槽位时只提供「保留密钥」的恢复，避免误删用户已配置的密钥；无密钥时提供完整恢复。
        _resetAllButton.Visibility = hasSecrets ? ViewStates.Gone : ViewStates.Visible;
        _resetPreserveButton.Visibility = hasSecrets ? ViewStates.Visible : ViewStates.Gone;
        _resetAllButton.Enabled = state.SettingsWritable && !busy;
        _resetPreserveButton.Enabled = state.SettingsWritable && !busy;

        _configList.Visibility = ViewStates.Visible;
        _configAdapter.Submit(state.ConfigFields, state.SettingsWritable, busy);
        RenderFeedback(state);
    }

    private void RenderSubtitle(PluginDetailUiState state)
    {
        var segments = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(state.PackageName))
        {
            segments.Add(state.PackageName.Trim());
        }
        if (!string.IsNullOrWhiteSpace(state.Version))
        {
            segments.Add($"v{state.Version.Trim()}");
        }
        segments.Add(GetString(Resource.String.plugin_config_subtitle)!);
        _subtitleView.Text = string.Join(" · ", segments);
    }

    private void RenderFeedback(PluginDetailUiState state)
    {
        if (!string.IsNullOrWhiteSpace(state.FailureCode))
        {
            _feedbackBanner.Visibility = ViewStates.Visible;
            _feedbackText.SetTextColor(new Color(Rows.Color(_feedbackText, Android.Resource.Attribute.ColorError)));
            var detail = MapDiagnosticMessage(state.FeedbackDiagnostic) ?? state.FailureCode!;
            _feedbackText.Text = string.Equals(detail, state.FailureCode, StringComparison.Ordinal)
                ? detail
                : $"{state.FailureCode}: {detail}";
            return;
        }

        if (state.StatusKey is { } statusKey && TryMapStatusMessageRes(statusKey, out var messageRes))
        {
            _feedbackBanner.Visibility = ViewStates.Visible;
            _feedbackText.SetTextColor(new Color(Rows.Color(_feedbackText, Resource.Attribute.colorPrimary)));
            _feedbackText.SetText(messageRes);
            return;
        }

        _feedbackBanner.Visibility = ViewStates.Gone;
    }

    private void OnConfigBooleanToggled(PluginConfigFieldView field, bool newValue)
    {
        var encoded = PluginSettingsSchemaParser.EncodeBoolean(newValue);
        _ = _viewModel.SaveFieldAsync(field.Path, encoded);
    }

    private void OnConfigEditFieldRequested(PluginConfigFieldView field)
    {
        var content = LayoutInflater.From(this)!.Inflate(Resource.Layout.dialog_text_input, null)!;
        var inputLayout = content.FindViewById<TextInputLayout>(Resource.Id.dialog_text_input_layout)!;
        var input = content.FindViewById<TextInputEditText>(Resource.Id.dialog_text_input)!;
        var isSecretField = field.Kind == PluginConfigFieldKind.Secret;
        inputLayout.ErrorEnabled = true;

        switch (field.Kind)
        {
            case PluginConfigFieldKind.Secret:
                input.InputType = InputTypes.ClassText | InputTypes.TextVariationPassword;
                input.SetSingleLine(true);
                inputLayout.Hint = GetString(Resource.String.plugin_detail_config_secret_input_hint);
                SecretInputProtection.AttachSecretInput(input);
                input.Text = string.Empty;
                break;

            case PluginConfigFieldKind.Number:
                input.InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal | InputTypes.NumberFlagSigned;
                input.SetSingleLine(true);
                inputLayout.Hint = field.KeyDisplay;
                input.Text = (field.CurrentValueJson ?? field.BaseValueJson)?.Trim() ?? string.Empty;
                break;

            case PluginConfigFieldKind.JsonFallback:
                input.InputType = InputTypes.ClassText | InputTypes.TextFlagMultiLine;
                input.SetSingleLine(false);
                input.SetMinLines(4);
                input.SetMaxLines(10);
                input.Typeface = Typeface.Monospace;
                inputLayout.Hint = field.KeyDisplay;
                input.Text = field.CurrentValueJson ?? field.BaseValueJson ?? "{}";
                break;

            default:
                input.InputType = InputTypes.ClassText;
                input.SetSingleLine(true);
                inputLayout.Hint = field.KeyDisplay;
                input.Text = PluginConfigAdapter.UnquoteJsonDisplay(field.CurrentValueJson ?? field.BaseValueJson);
                break;
        }

        if (!string.IsNullOrEmpty(input.Text))
        {
            input.SetSelection(input.Text.Length);
        }

        var dialog = new MaterialAlertDialogBuilder(this)
            .SetTitle(field.Label)!
            .SetView(content)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })!
            .SetPositiveButton(Resource.String.plugin_detail_config_save, (_, _) => { })!
            .Create()!;

        if (isSecretField)
        {
            // 密钥弹窗显示期间禁止截图/最近任务预览，关闭时统一清理输入与窗口标志。
            SecretInputProtection.ApplySecureWindowFlag(dialog);
            dialog.SetOnDismissListener(new DialogDismissListener(() =>
            {
                SecretInputProtection.ClearEditText(input);
                SecretInputProtection.ClearSecureWindowFlag(dialog);
            }));
        }

        dialog.Show();

        // 防御性补齐：部分 ROM 会给弹窗窗口带上阻止输入法聚焦的窗口标志，
        // 显示后显式清理并声明软键盘调整模式，确保配置输入框能正常唤起 IME。
        if (dialog.Window is { } configWindow)
        {
            configWindow.ClearFlags(WindowManagerFlags.NotFocusable | WindowManagerFlags.AltFocusableIm);
            configWindow.SetSoftInputMode(SoftInput.AdjustResize);
        }

        var saveButton = dialog.GetButton((int)DialogButtonType.Positive);
        if (saveButton is null)
        {
            return;
        }

        // 接管正按钮：本地校验失败时保留弹窗就地提示，绝不把无效值交给 ViewModel。
        saveButton.SetOnClickListener(new ButtonClickListener(view =>
        {
            var rawInput = input.Text ?? string.Empty;
            if (!PluginSettingsSchemaParser.TryEncodeFieldValue(field, rawInput, out var encoded, out var errorKey))
            {
                inputLayout.Error = MapDiagnosticMessage(errorKey)
                    ?? GetString(Resource.String.plugin_detail_config_err_invalid_value);
                return;
            }

            inputLayout.Error = null;
            if (isSecretField)
            {
                SecretInputProtection.ClearEditText(input);
            }

            dialog.Dismiss();
            if (isSecretField)
            {
                SecretInputProtection.ClearSecureWindowFlag(dialog);
            }

            _ = _viewModel.SaveFieldAsync(field.Path, encoded);
        }));
    }

    private void OnConfigSelectOptionRequested(PluginConfigFieldView field)
    {
        if (field.Options.Count == 0)
        {
            return;
        }

        var effectiveJson = (field.CurrentValueJson ?? field.BaseValueJson)?.Trim();
        var labels = new string[field.Options.Count];
        var checkedIndex = -1;

        for (var index = 0; index < field.Options.Count; index++)
        {
            var option = field.Options[index];
            labels[index] = string.IsNullOrWhiteSpace(option.Description)
                ? option.DisplayLabel
                : $"{option.DisplayLabel} ({option.Description})";
            if (checkedIndex < 0 &&
                !string.IsNullOrEmpty(effectiveJson) &&
                string.Equals(option.RawValueJson.Trim(), effectiveJson, StringComparison.Ordinal))
            {
                checkedIndex = index;
            }
        }

        new MaterialAlertDialogBuilder(this)
            .SetTitle(field.Label)!
            .SetSingleChoiceItems(labels, checkedIndex, (sender, args) =>
            {
                var selectedIndex = args.Which;
                (sender as IDialogInterface)?.Dismiss();
                if (selectedIndex >= 0 && selectedIndex < field.Options.Count)
                {
                    _ = _viewModel.SaveFieldInputAsync(field, field.Options[selectedIndex].RawValueJson);
                }
            })!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })!
            .Show();
    }

    private void OnConfigResetFieldRequested(PluginConfigFieldView field)
    {
        if (field.Kind == PluginConfigFieldKind.Secret)
        {
            new MaterialAlertDialogBuilder(this)
                .SetTitle(Resource.String.plugin_detail_config_secret_clear_title)!
                .SetMessage(Rows.Fmt(this, Resource.String.plugin_detail_config_secret_clear_msg, field.Label))!
                .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })!
                .SetPositiveButton(Resource.String.plugin_detail_config_secret_clear_confirm, (_, _) =>
                {
                    _ = _viewModel.ResetFieldAsync(field.Path);
                })!
                .Show();
            return;
        }

        _ = _viewModel.ResetFieldAsync(field.Path);
    }

    /// <summary>
    /// 恢复默认：无密钥槽位时走全量重置（<c>settings/replace</c>）；
    /// 存在密钥槽位时 ViewModel 自动只重置非密钥覆盖项并保留用户密钥。
    /// </summary>
    private void ConfirmResetSettings(bool preserveSecrets)
    {
        var messageRes = preserveSecrets
            ? Resource.String.plugin_detail_config_reset_all_secret_msg
            : Resource.String.plugin_detail_config_reset_all_msg;

        new MaterialAlertDialogBuilder(this)
            .SetTitle(Resource.String.plugin_detail_config_reset_all_title)!
            .SetMessage(messageRes)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })!
            .SetPositiveButton(Resource.String.plugin_detail_config_reset_all_confirm, (_, _) =>
            {
                _ = _viewModel.ResetAllFieldsAsync();
            })!
            .Show();
    }

    private static bool TryMapStatusMessageRes(string statusKey, out int messageRes)
    {
        messageRes = statusKey switch
        {
            "plugin_detail.status.config_saved_live" => Resource.String.plugin_detail_config_saved_live,
            "plugin_detail.status.config_field_reset" => Resource.String.plugin_detail_config_field_reset,
            "plugin_detail.status.config_reset_all" => Resource.String.plugin_detail_config_reset_all_done,
            "plugin_detail.status.config_reset_preserving_secrets" => Resource.String.plugin_detail_config_reset_preserving_secrets,
            "plugin_detail.status.config_no_non_secret_overrides" => Resource.String.plugin_detail_config_no_non_secret_overrides,
            "plugin_detail.status.config_conflict_refreshed" => Resource.String.plugin_detail_config_conflict_refreshed,
            _ => 0,
        };
        return messageRes != 0;
    }

    private string? MapDiagnosticMessage(string? diagnosticKey) => diagnosticKey switch
    {
        null or "" => null,
        "settings.invalid_number" => GetString(Resource.String.plugin_detail_config_err_invalid_number),
        "settings.number_below_min" => GetString(Resource.String.plugin_detail_config_err_number_below_min),
        "settings.number_above_max" => GetString(Resource.String.plugin_detail_config_err_number_above_max),
        "settings.invalid_json" => GetString(Resource.String.plugin_detail_config_err_invalid_json),
        "settings.secret_empty" => GetString(Resource.String.plugin_detail_config_err_secret_empty),
        "settings.invalid_value" or "settings.invalid_boolean" or "settings.invalid_option"
            => GetString(Resource.String.plugin_detail_config_err_invalid_value),
        "settings.not_writable" or "settings.field_readonly"
            => GetString(Resource.String.plugin_detail_config_readonly_banner),
        _ => diagnosticKey,
    };

    /// <summary>弹窗关闭时执行清理回调，确保密钥输入与窗口安全标志不会残留。</summary>
    private sealed class DialogDismissListener(Action onDismiss) : Java.Lang.Object, IDialogInterfaceOnDismissListener
    {
        public void OnDismiss(IDialogInterface? dialog) => onDismiss();
    }

    /// <summary>接管对话框正按钮点击，避免本地校验失败时弹窗被系统默认行为关闭。</summary>
    private sealed class ButtonClickListener(Action<View?> onClick) : Java.Lang.Object, View.IOnClickListener
    {
        public void OnClick(View? view) => onClick(view);
    }
}
