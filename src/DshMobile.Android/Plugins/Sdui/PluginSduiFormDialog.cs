#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Text;
using Android.Views;
using AndroidX.RecyclerView.Widget;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;
using DshMobile.App.Ui;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.MaterialSwitch;
using Google.Android.Material.TextField;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using Object = Java.Lang.Object;

#endregion

namespace DshMobile.App.Plugins.Sdui;

/// <summary>
///     插件 SDUI 表单弹窗（<c>open_form</c> 动作）：全部控件来自 XML 布局并按字段类型静态复用，
///     代码中不实例化任何视图。用户输入只保存在本对象的内存字典中，提交成功或弹窗关闭时立即清空；
///     密钥字段永不预填、永不回显，任何路径都不记录用户输入或异常细节。
/// </summary>
internal sealed class PluginSduiFormDialog : IDisposable
{
    private const int ViewTypeText = 0;
    private const int ViewTypeSelect = 1;
    private const int ViewTypeBool = 2;

    private readonly Context _context;
    private readonly AlertDialog _dialog;
    private readonly TextView _errorView;
    private readonly Dictionary<string, string> _fieldErrors = new(StringComparer.Ordinal);
    private readonly FormFieldsAdapter _fieldsAdapter;
    private readonly Action _onDismissed;
    private readonly Func<IReadOnlyDictionary<string, string>, Task<Outcome<Unit>>> _onSubmitAsync;
    private readonly PendingSduiFormRequest _request;
    private readonly List<EditText> _trackedInputs = [];
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private int _dismissed;
    private int _disposed;

    private int _isSubmitting;

    private PluginSduiFormDialog
    (
        Context context,
        PendingSduiFormRequest request,
        Func<IReadOnlyDictionary<string, string>, Task<Outcome<Unit>>> onSubmitAsync,
        Action onDismissed
    )
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _request = request ?? throw new ArgumentNullException(nameof(request));
        _onSubmitAsync = onSubmitAsync ?? throw new ArgumentNullException(nameof(onSubmitAsync));
        _onDismissed = onDismissed ?? throw new ArgumentNullException(nameof(onDismissed));

        EnsureDefaultValues();

        var content = LayoutInflater.From(context)!.Inflate(ResourceConstant.Layout.dialog_sdui_form, null)!;
        _errorView = content.FindViewById<TextView>(ResourceConstant.Id.sdui_form_error)!;

        var list = content.FindViewById<RecyclerView>(ResourceConstant.Id.sdui_form_list)!;
        list.SetLayoutManager(new LinearLayoutManager(context));
        // 关闭条目动画：字段错误回标只做局部刷新，动画会让输入行在焦点切换时抖动。
        list.SetItemAnimator(null);
        _fieldsAdapter = new FormFieldsAdapter(_request.Fields, _values, _fieldErrors, _trackedInputs);
        list.SetAdapter(_fieldsAdapter);

        var builder = new MaterialAlertDialogBuilder(context);
        builder.SetTitle
            (
             string.IsNullOrWhiteSpace(_request.Title)
                 ? context.GetString(ResourceConstant.String.plugin_sdui_form_title)
                 : _request.Title
            );
        builder.SetView(content);
        builder.SetNegativeButton(ResourceConstant.String.plugin_sdui_form_cancel, (_, _) => { });
        builder.SetPositiveButton(ResourceConstant.String.plugin_sdui_form_submit, (_, _) => { });

        _dialog = builder.Create();
        _dialog.SetOnDismissListener(new DialogDismissListener(this));
    }

    /// <summary>
    /// 弹出表单。调用方持有返回句柄，在页面销毁时释放即可关闭弹窗；
    /// <paramref name="onDismissed"/> 只在弹窗真正关闭时回调一次。
    /// </summary>
    public static PluginSduiFormDialog Show(
        Context context,
        PendingSduiFormRequest request,
        Func<IReadOnlyDictionary<string, string>, Task<Outcome<Unit>>> onSubmitAsync,
        Action onDismissed)
    {
        var dialog = new PluginSduiFormDialog(context, request, onSubmitAsync, onDismissed);
        dialog.ShowCore();
        return dialog;
    }

    /// <summary>
    /// 把服务端字段级错误回标到已打开的表单：文本字段绑定到对应 <see cref="TextInputLayout.Error"/>，
    /// 非文本字段与未声明字段的摘要统一显示在弹窗底部错误区；传 <see langword="null"/> 清空全部回标。
    /// </summary>
    public void ApplyFieldErrors(IReadOnlyDictionary<string, string>? fieldErrors)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        // 当前没有任何字段错误且本次也没有有效错误时直接返回：
        // 避免无意义的 NotifyItemRangeChanged 让正在输入的输入行重建、进而丢失焦点与光标。
        var hasIncomingErrors = fieldErrors is not null &&
                                fieldErrors.Any(pair => !string.IsNullOrWhiteSpace(pair.Key));
        if (_fieldErrors.Count == 0 && !hasIncomingErrors)
        {
            ShowError(null);
            return;
        }

        _fieldErrors.Clear();
        if (fieldErrors is not null)
        {
            foreach (var pair in fieldErrors)
            {
                if (!string.IsNullOrWhiteSpace(pair.Key))
                {
                    _fieldErrors[pair.Key] = pair.Value ?? string.Empty;
                }
            }
        }

        var summary = new List<string>();
        var declaredKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in _request.Fields)
        {
            declaredKeys.Add(field.Key);
            if (GetViewType(field) == ViewTypeText ||
                !_fieldErrors.TryGetValue(field.Key, out var message) ||
                string.IsNullOrWhiteSpace(message))
            {
                continue;
            }

            summary.Add(string.Concat(
                string.IsNullOrWhiteSpace(field.Label) ? field.Key : field.Label,
                "：",
                message.Trim()));
        }

        // 未命中任何声明字段的键视为通用服务端失败摘要（例如表单级错误码）。
        foreach (var pair in _fieldErrors)
        {
            if (declaredKeys.Contains(pair.Key))
            {
                continue;
            }

            summary.Add(string.IsNullOrWhiteSpace(pair.Value) ? pair.Key : pair.Value.Trim());
        }

        // 字段错误只做 payload 局部刷新：TextHolder 仅更新 TextInputLayout.Error，
        // 不重新绑定 _edit.Text，避免把用户刚输入的内容和光标一起清掉。
        _fieldsAdapter.NotifyItemRangeChanged(0, _request.Fields.Count, ErrorChangePayload.Instance);
        ShowError(summary.Count == 0 ? null : string.Join("\n", summary));
    }

    /// <summary>关闭弹窗并释放内存中的输入；重复调用无副作用。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        if (_dialog.IsShowing) _dialog.Dismiss();

        ClearSensitiveValues();
        SecretInputProtection.ClearSecureWindowFlag(_dialog);
        _dialog.Dispose();
        GC.SuppressFinalize(this);
    }

    private void ShowCore()
    {
        // 含密钥字段时先给窗口加安全标志，避免弹窗内容进入截图或最近任务预览。
        if (_request.Fields.Any(IsSecretField)) SecretInputProtection.ApplySecureWindowFlag(_dialog);

        _dialog.Show();

        // 部分厂商 ROM 会给弹窗窗口带上 NotFocusable / AltFocusableIm，导致输入框无法唤起输入法。
        // 弹窗显示后主动清理这些标志并声明软键盘调整模式，保证表单输入可用。
        if (_dialog.Window is { } window)
        {
            window.ClearFlags(WindowManagerFlags.NotFocusable | WindowManagerFlags.AltFocusableIm);
            window.SetSoftInputMode(SoftInput.AdjustResize | SoftInput.StateHidden);
        }

        // 用自定义监听替换默认「点后即关」行为：校验失败或提交失败时必须保持弹窗打开。
        if (_dialog.GetButton((int)DialogButtonType.Positive) is { } submit)
            submit.Click += (_, _) => _ = SubmitAsync();
    }

    private async Task SubmitAsync()
    {
        if (Interlocked.CompareExchange(ref _isSubmitting, 1, 0) != 0) return;

        ApplyFieldErrors(null);

        if (!TryValidate(out var errorMessage))
        {
            ShowError(errorMessage);
            Interlocked.Exchange(ref _isSubmitting, 0);
            return;
        }

        var submit = _dialog.GetButton((int)DialogButtonType.Positive);
        var succeeded = false;
        var snapshot = new Dictionary<string, string>(_values, StringComparer.Ordinal);

        if (submit is not null) submit.Enabled = false;

        try
        {
            var outcome = await _onSubmitAsync(snapshot);
            if (Volatile.Read(ref _disposed) != 0 || !_dialog.IsShowing) return;

            if (outcome.IsOk)
            {
                succeeded = true;
                ClearSensitiveValues();
                _dialog.Dismiss();
                return;
            }

            ShowError(DescribeFailure(outcome.Error));
        }
        catch (Exception)
        {
            // 异常文本可能夹带用户输入；这里只展示稳定错误码，绝不记录或回显异常内容。
            if (Volatile.Read(ref _disposed) == 0 && _dialog.IsShowing) ShowError(DescribeFailure(null));
        }
        finally
        {
            // 提交用的临时快照立即丢弃；主字典在成功关闭或弹窗销毁时统一清空。
            snapshot.Clear();
            if (succeeded) ClearSensitiveValues();

            Interlocked.Exchange(ref _isSubmitting, 0);
            if (submit is not null &&
                Volatile.Read(ref _disposed) == 0 &&
                _dialog.IsShowing)
                submit.Enabled = true;
        }
    }

    /// <summary>
    ///     失败提示必须带稳定错误码（AGENTS 规则 5）：展示语义码 + 诊断键，绝不回显异常文本或用户输入。
    /// </summary>
    private string DescribeFailure(DshFailure? failure)
    {
        var code = failure?.Code.ToString() ?? nameof(DshFailureCode.Unavailable);
        var diagnostic = failure?.DiagnosticKey;
        var detail = string.IsNullOrWhiteSpace(diagnostic) ? code : code + " · " + diagnostic;
        return _context.GetString(ResourceConstant.String.plugin_sdui_action_failed_detail, new Java.Lang.String(detail));
    }

    private bool TryValidate(out string? errorMessage)
    {
        foreach (var field in _request.Fields)
        {
            var value = _values.TryGetValue(field.Key, out var current) ? current : string.Empty;

            if (field.Required && string.IsNullOrWhiteSpace(value))
            {
                errorMessage = _context.GetString(ResourceConstant.String.plugin_sdui_form_required);
                return false;
            }

            if (field.MaxLength is { } maxLength && maxLength >= 0 && value.Length > maxLength)
            {
                errorMessage = _context.GetString(ResourceConstant.String.plugin_sdui_form_invalid);
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    private void ShowError(string? message)
    {
        _errorView.Text = message ?? string.Empty;
        _errorView.Visibility = string.IsNullOrEmpty(message) ? ViewStates.Gone : ViewStates.Visible;
    }

    private void HandleDismissed()
    {
        if (Interlocked.Exchange(ref _dismissed, 1) != 0) return;

        ClearSensitiveValues();
        SecretInputProtection.ClearSecureWindowFlag(_dialog);
        _onDismissed();
    }

    private void ClearSensitiveValues()
    {
        // 先清空输入框：TextChanged 会把空串写回字典，最后再清字典避免残留键。
        foreach (var edit in _trackedInputs) SecretInputProtection.ClearEditText(edit);

        _values.Clear();
        _fieldErrors.Clear();
    }

    private void EnsureDefaultValues()
    {
        foreach (var field in _request.Fields)
            _values[field.Key] = NormalizeType(field) switch
                                 {
                                     "bool"         => ParseBoolean(field.DefaultValue) ? "true" : "false",
                                     "select"       => ResolveSelectValue(field),
                                     "secret_input" => string.Empty,
                                     _              => field.DefaultValue ?? string.Empty
                                 };
    }

    private static int GetViewType(PendingSduiFormFieldView field)
    {
        return NormalizeType(field) switch
               {
                   "select" => ViewTypeSelect,
                   "bool"   => ViewTypeBool,
                   _        => ViewTypeText
               };
    }

    private static string NormalizeType(PendingSduiFormFieldView field)
    {
        var raw = field.Type?.Trim() ?? string.Empty;
        if (raw.Length == 0) return field.IsSecret ? "secret_input" : "text";

        return raw.ToLowerInvariant() switch
               {
                   "select"                                 => "select",
                   "bool" or "boolean" or "switch"          => "bool",
                   "number" or "integer" or "numeric"       => "number",
                   "secret_input" or "password" or "secret" => "secret_input",
                   _                                        => field.IsSecret ? "secret_input" : "text"
               };
    }

    private static bool IsSecretField(PendingSduiFormFieldView field)
    {
        return field.IsSecret || string.Equals(NormalizeType(field), "secret_input", StringComparison.Ordinal);
    }

    private static bool ParseBoolean(string? raw)
    {
        return bool.TryParse(raw, out var parsed) && parsed;
    }

    private static string ResolveSelectValue(PendingSduiFormFieldView field)
    {
        if (string.IsNullOrEmpty(field.DefaultValue)) return string.Empty;

        foreach (var option in field.Options)
            if (string.Equals(option.Value, field.DefaultValue, StringComparison.Ordinal))
                return option.Value;

        return string.Empty;
    }

    private static string ResolveSelectText(PendingSduiFormFieldView field, string value)
    {
        foreach (var option in field.Options)
            if (string.Equals(option.Value, value, StringComparison.Ordinal))
                return string.IsNullOrWhiteSpace(option.Label) ? option.Value : option.Label;

        return string.IsNullOrWhiteSpace(field.Placeholder) ? field.Label : field.Placeholder;
    }

    private sealed class DialogDismissListener : Object, IDialogInterfaceOnDismissListener
    {
        private readonly PluginSduiFormDialog _owner;

        public DialogDismissListener(PluginSduiFormDialog owner)
        {
            _owner = owner;
        }

        public void OnDismiss(IDialogInterface? dialog)
        {
            _owner.HandleDismissed();
        }
    }

    /// <summary>字段错误局部刷新载荷：命中后只更新错误提示，绝不重绑输入内容。</summary>
    private sealed class ErrorChangePayload : Java.Lang.Object
    {
        public static readonly ErrorChangePayload Instance = new();
    }

    /// <summary>按字段类型复用三种行视图；所有值变更直接写回弹窗持有的输入字典。</summary>
    private sealed class FormFieldsAdapter
    (
        IReadOnlyList<PendingSduiFormFieldView> fields,
        Dictionary<string, string> values,
        Dictionary<string, string> fieldErrors,
        List<EditText> trackedInputs
    ) : RecyclerView.Adapter
    {
        public override int ItemCount => fields.Count;

        public override int GetItemViewType(int position)
        {
            return GetViewType(fields[position]);
        }

        public override RecyclerView.ViewHolder OnCreateViewHolder(ViewGroup parent, int viewType)
        {
            var inflater = LayoutInflater.From(parent.Context)!;
            return viewType switch
                   {
                       ViewTypeSelect => new SelectHolder
                           (
                            inflater.Inflate(ResourceConstant.Layout.item_sdui_form_select, parent, false)!,
                            values
                           ),
                       ViewTypeBool => new BoolHolder
                           (
                            inflater.Inflate(ResourceConstant.Layout.item_sdui_form_bool, parent, false)!,
                            values
                           ),
                       _ => new TextHolder
                           (
                            inflater.Inflate(ResourceConstant.Layout.item_sdui_form_text, parent, false)!,
                            values,
                            fieldErrors,
                            trackedInputs
                           )
                   };
        }

        public override void OnBindViewHolder(RecyclerView.ViewHolder holder, int position)
        {
            var field = fields[position];
            switch (holder)
            {
                case TextHolder text:
                    text.Bind(field);
                    break;
                case SelectHolder select:
                    select.Bind(field);
                    break;
                case BoolHolder boolean:
                    boolean.Bind(field);
                    break;
            }
        }

        public override void OnBindViewHolder(
            RecyclerView.ViewHolder holder,
            int position,
            IList<Java.Lang.Object> payloads)
        {
            // 只有错误回标的 payload 命中时才走轻量刷新；其余仍走完整绑定。
            if (payloads is { Count: > 0 } && holder is TextHolder text)
            {
                text.ApplyFieldError();
                return;
            }

            OnBindViewHolder(holder, position);
        }
    }

    private sealed class TextHolder : RecyclerView.ViewHolder
    {
        private readonly TextInputEditText _edit;
        private readonly TextInputLayout _layout;
        private readonly Dictionary<string, string> _values;
        private readonly Dictionary<string, string> _fieldErrors;
        private PendingSduiFormFieldView? _field;
        private bool _binding;

        public TextHolder
            (
             View itemView,
             Dictionary<string, string> values,
             Dictionary<string, string> fieldErrors,
             List<EditText> trackedInputs
            ) : base(itemView)
        {
            _layout = itemView.FindViewById<TextInputLayout>(ResourceConstant.Id.sdui_form_input_layout)!;
            _edit = itemView.FindViewById<TextInputEditText>(ResourceConstant.Id.sdui_form_input_edit)!;
            _values = values;
            _fieldErrors = fieldErrors;
            trackedInputs.Add(_edit);
            _edit.TextChanged += (_, _) =>
            {
                if (_field is not { } field)
                {
                    return;
                }

                _values[field.Key] = _edit.Text ?? string.Empty;
                if (_binding)
                {
                    return;
                }

                // 用户重新编辑即清除该字段的旧服务端错误，避免旧提示一直挂着。
                _fieldErrors.Remove(field.Key);
                _layout.Error = null;
            };
        }

        public void Bind(PendingSduiFormFieldView field)
        {
            _field = field;
            _layout.Hint = field.Label;

            _binding = true;
            try
            {
                var type = NormalizeType(field);
                if (IsSecretField(field))
                {
                    // 密钥只接受即时输入：切换密码键盘类型，挂载无障碍掩码代理，且不预填回显。
                    _edit.InputType = InputTypes.ClassText | InputTypes.TextVariationPassword;
                    SecretInputProtection.AttachSecretInput(_edit);
                    _edit.Text = string.Empty;
                }
                else
                {
                    // 复用行视图时必须解除密钥保护，恢复普通文本的自动填充与无障碍代理。
                    SecretInputProtection.DetachSecretInput(_edit);

                    // 行视图滚动复用时优先恢复用户已输入的值；只有从未编辑过才回退到默认值，
                    // 否则列表重绑会把用户输入覆盖成默认值。
                    var current = _values.TryGetValue(field.Key, out var saved)
                        ? saved
                        : field.DefaultValue ?? string.Empty;

                    if (string.Equals(type, "number", StringComparison.Ordinal))
                    {
                        _edit.InputType = InputTypes.ClassNumber | InputTypes.NumberFlagDecimal | InputTypes.NumberFlagSigned;
                        _edit.Text = current;
                    }
                    else
                    {
                        _edit.InputType = InputTypes.ClassText;
                        _edit.Text = current;
                    }
                }
            }
            finally
            {
                _binding = false;
            }

            _values[field.Key] = _edit.Text ?? string.Empty;
            ApplyFieldError();
        }

        public void ApplyFieldError()
        {
            if (_field is { } field &&
                _fieldErrors.TryGetValue(field.Key, out var error) &&
                !string.IsNullOrWhiteSpace(error))
            {
                _layout.Error = error;
            }
            else
            {
                _layout.Error = null;
            }
        }
    }

    private sealed class SelectHolder : RecyclerView.ViewHolder
    {
        private readonly MaterialButton _button;
        private readonly TextView _label;
        private readonly Dictionary<string, string> _values;
        private PendingSduiFormFieldView? _field;

        public SelectHolder(View itemView, Dictionary<string, string> values) : base(itemView)
        {
            _label = itemView.FindViewById<TextView>(ResourceConstant.Id.sdui_form_select_label)!;
            _button = itemView.FindViewById<MaterialButton>(ResourceConstant.Id.sdui_form_select_btn)!;
            _values = values;
            _button.Click += (_, _) => ShowOptions();
        }

        public void Bind(PendingSduiFormFieldView field)
        {
            _field = field;
            _label.Text = field.Label;
            var value = _values.TryGetValue(field.Key, out var current) ? current : string.Empty;
            _button.Text = ResolveSelectText(field, value);
        }

        private void ShowOptions()
        {
            if (_field is not { } field || field.Options.Count == 0) return;

            var labels = new string[field.Options.Count];
            var checkedIndex = -1;
            var currentValue = _values.TryGetValue(field.Key, out var current) ? current : string.Empty;

            for (var i = 0; i < field.Options.Count; i++)
            {
                var option = field.Options[i];
                labels[i] = string.IsNullOrWhiteSpace(option.Label) ? option.Value : option.Label;
                if (checkedIndex < 0 &&
                    string.Equals(option.Value, currentValue, StringComparison.Ordinal))
                    checkedIndex = i;
            }

            var context = ItemView.Context;
            if (context is null) return;

            var builder = new MaterialAlertDialogBuilder(context);
            builder.SetTitle
                (
                 string.IsNullOrWhiteSpace(field.Label)
                     ? context.GetString(ResourceConstant.String.plugin_sdui_form_title)
                     : field.Label
                );
            builder.SetSingleChoiceItems
                (
                 labels, checkedIndex, (sender, args) =>
                 {
                     var index = args.Which;
                     if (index >= 0 && index < field.Options.Count)
                     {
                         var option = field.Options[index];
                         _values[field.Key] = option.Value;
                         _button.Text = ResolveSelectText(field, option.Value);
                     }

                     (sender as IDialogInterface)?.Dismiss();
                 }
                );
            builder.SetNegativeButton(ResourceConstant.String.plugin_sdui_form_cancel, (_, _) => { });
            builder.Show();
        }
    }

    private sealed class BoolHolder : RecyclerView.ViewHolder
    {
        private readonly TextView _label;
        private readonly MaterialSwitch _toggle;
        private readonly Dictionary<string, string> _values;
        private bool _binding;
        private PendingSduiFormFieldView? _field;

        public BoolHolder(View itemView, Dictionary<string, string> values) : base(itemView)
        {
            _label = itemView.FindViewById<TextView>(ResourceConstant.Id.sdui_form_bool_label)!;
            _toggle = itemView.FindViewById<MaterialSwitch>(ResourceConstant.Id.sdui_form_bool_switch)!;
            _values = values;
            _toggle.CheckedChange += (_, args) =>
            {
                if (_binding || _field is not { } field) return;

                _values[field.Key] = args.IsChecked ? "true" : "false";
            };
        }

        public void Bind(PendingSduiFormFieldView field)
        {
            _field = field;
            _label.Text = field.Label;

            var value = _values.TryGetValue(field.Key, out var current) ? current : string.Empty;
            _binding = true;
            _toggle.Checked = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
            _binding = false;

            _values[field.Key] = _toggle.Checked ? "true" : "false";
        }
    }
}
