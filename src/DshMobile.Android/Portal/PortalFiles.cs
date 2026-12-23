// ADR-0055：受限 Android 原生 WebView 文件快照与安全导出桥接（按应用包名隔离 ContentProvider authority）。
using Android.Content;
using Android.Database;
using Android.Graphics;
using ParcelFileDescriptor = Android.OS.ParcelFileDescriptor;
using ParcelFileMode = Android.OS.ParcelFileMode;
using Android.Provider;
using Android.Webkit;
using DshMobile.App.Files;
using DshMobile.Runtime.Hosting;
using Google.Android.Material.Dialog;
using AUri = Android.Net.Uri;
using AView = Android.Webkit.WebView;
using Path = System.IO.Path;

namespace DshMobile.App.Chats;

// Do not pass the original provider URI to the renderer. Serve only validated, bounded snapshots.
[ContentProvider(["${applicationId}.portal.snapshot"], Exported = false, GrantUriPermissions = false)]
public sealed class PortalSnapshotProvider : ContentProvider
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Entry> Items = new();
    internal sealed record Entry(string FilePath, string Mime, string Name);
    public override bool OnCreate()
    {
        var cache = Context?.CacheDir?.AbsolutePath;
        if (cache != null) _ = Task.Run(() =>
        {
            try
            {
                foreach (var path in Directory.EnumerateFiles(cache, "portal-image-*.tmp"))
                    if (File.GetLastWriteTimeUtc(path) < Started) File.Delete(path);
            }
            catch (IOException) { }
        });
        return true;
    }

    private static readonly DateTime Started = DateTime.UtcNow;

    internal static AUri Publish(Context context, Entry entry)
    {
        var authority = (context.PackageName ?? "io.github.maiji1990.dshmobile") + ".portal.snapshot";
        var uri = AUri.Parse($"content://{authority}/{Guid.NewGuid():N}")!;
        Items[uri.ToString()!] = entry;
        return uri;
    }

    internal static void Release(AUri uri)
    {
        if (Items.TryRemove(uri.ToString()!, out var entry))
            try { File.Delete(entry.FilePath); } catch (IOException) { }
    }

    private static Entry? Resolve(AUri uri) => Items.GetValueOrDefault(uri.ToString()!);
    public override string? GetType(AUri uri) => Resolve(uri)?.Mime;

    public override ParcelFileDescriptor? OpenFile(AUri uri, string mode) =>
        mode == "r" && Resolve(uri) is { } entry
            ? ParcelFileDescriptor.Open(new Java.IO.File(entry.FilePath), ParcelFileMode.ReadOnly) : null;

    public override ICursor? Query(AUri uri, string[]? projection, string? selection, string[]? args, string? sort)
    {
        if (Resolve(uri) is not { } entry) return null;
        var columns = projection ?? [IOpenableColumns.DisplayName, IOpenableColumns.Size];
        var result = new MatrixCursor(columns);
        var row = result.NewRow()!;
        foreach (var column in columns)
            row.Add(column == IOpenableColumns.DisplayName ? new Java.Lang.String(entry.Name) :
                column == IOpenableColumns.Size ? Java.Lang.Long.ValueOf(new FileInfo(entry.FilePath).Length) : null);
        return result;
    }

    public override AUri? Insert(AUri uri, ContentValues? values) => null;
    public override int Delete(AUri uri, string? selection, string[]? args) => 0;
    public override int Update(AUri uri, ContentValues? values, string? selection, string[]? args) => 0;
}

public sealed partial class ChatsFragment
{
    private static int _nextDocument = 9200;
    private bool HandleDocument(int code, Result result, Intent? data)
    {
        if (_surface == null || code != _surface.DocumentCode || code == 0) return false;
        _ = _surface.FinishDocument(code, result, data);
        return true;
    }

    private sealed partial class Surface
    {
        public int DocumentCode { get; private set; }
        private AndroidX.AppCompat.App.AlertDialog? _documentDialog;
        private readonly PortalChooserCoordinator _chooserCoordinator = new();
        private IValueCallback? _chooser;
        private readonly List<AUri> _images = [];
        private string? _export;
        private string[] _acceptedTypes = [];
        private bool _copying;
        private bool ActivePage => Current && _landed && _owner.IsResumed && !_owner.IsHidden &&
            Allows(Page.Url, PortalRequestKind.Navigate);

        private void CancelFiles()
        {
            DocumentCode = 0;
            _export = null;
            var dialog = _documentDialog;
            _documentDialog = null;
            try { dialog?.Dismiss(); } catch (Exception) { }
            _chooserCoordinator.Cancel();
            Settle(null);
            foreach (var uri in _images) PortalSnapshotProvider.Release(uri);
            _images.Clear();
        }

        private void Settle(AUri? value)
        {
            var callback = _chooser;
            _chooser = null;
            if (callback == null) return;
            if (value == null) callback.OnReceiveValue(null);
            else
            {
                using var array = Java.Lang.Object.FromArray(new[] { value });
                callback.OnReceiveValue(array);
            }
        }

        private void SettleFromCoordinator(string? snapshotUri)
            => Settle(string.IsNullOrEmpty(snapshotUri) ? null : AUri.Parse(snapshotUri));

        private static void TryDeleteFile(string? path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path)) File.Delete(path);
            }
            catch (IOException) { }
        }

        private void Pick(IValueCallback callback, WebChromeClient.FileChooserParams? options)
        {
            var types = DocumentPicker.ToMimeTypes(options?.GetAcceptTypes());
            var decision = PortalAttachmentPolicy.EvaluateRequest(ActivePage, _copying,
                _chooser != null || _chooserCoordinator.HasPending, _export != null, _images.Count,
                options != null, options?.IsCaptureEnabled == true,
                options != null ? (int)options.Mode : -1, types);
            if (!decision.Allowed)
            {
                callback.OnReceiveValue(null);
                _owner.Hint(decision.RejectionHint ?? PortalAttachmentPolicy.PromptText);
                return;
            }
            _chooser = callback;
            _acceptedTypes = decision.AllowedMimes.ToArray();
            ConfirmDocument(decision.PromptMessage, DocumentPicker.OpenIntent(_acceptedTypes, false));
        }

        private void ConfirmDocument(string message, Intent intent)
        {
            var existing = _documentDialog;
            _documentDialog = null;
            try { existing?.Dismiss(); } catch (Exception) { }

            var dialog = new MaterialAlertDialogBuilder(_owner.RequireContext()).SetTitle("文件授权")!
                .SetMessage(message)!.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => ResetDocument())
                .SetPositiveButton("选择文件", (_, _) =>
                {
                    if (!ActivePage || _nextDocument >= 30000) { ResetDocument(); return; }
                    try
                    {
                        DocumentCode = ++_nextDocument;
                        if (_export == null &&
                            !_chooserCoordinator.TryBegin(DocumentCode, _key, uri => SettleFromCoordinator(uri)))
                        {
                            ResetDocument();
                            return;
                        }
#pragma warning disable CS0618
                        _owner.StartActivityForResult(intent, DocumentCode);
#pragma warning restore CS0618
                    }
                    catch (Exception) { ResetDocument(); _owner.Hint("系统文件选择器不可用。"); }
                }).Show();
            _documentDialog = dialog;
            if (dialog != null) dialog.CancelEvent += (_, _) => ResetDocument();
            else ResetDocument();
        }

        private void ResetDocument()
        {
            DocumentCode = 0;
            _export = null;
            var dialog = _documentDialog;
            _documentDialog = null;
            try { dialog?.Dismiss(); } catch (Exception) { }
            _chooserCoordinator.Cancel();
            Settle(null);
        }

        public async Task FinishDocument(int requestCode, Result result, Intent? data)
        {
            if (requestCode == 0 || requestCode != DocumentCode) return;
            DocumentCode = 0;
            var export = _export;
            var grant = export == null ? ActivityFlags.GrantReadUriPermission : ActivityFlags.GrantWriteUriPermission;
            var uris = DocumentPicker.ResultUris(data);
            var hostKey = _owner._bridge.Runtime.Host?.Web.Key ?? default;
            var selection = PortalAttachmentPolicy.ValidateSourceSelection(
                Current && hostKey == _key,
                result == Result.Ok,
                data != null,
                data != null && (data.Flags & grant) != 0,
                uris.Select(u => new PortalAttachmentPolicy.PortalSourceCandidate(u.Scheme, u.Authority)).ToArray());
            if (!selection.Allowed)
            {
                ResetDocument();
                if (result == Result.Ok) _owner.Hint("文件来源或授权无效，请重新选择一个文件。");
                return;
            }
            var uri = uris[0];

            var context = _owner.RequireContext();
            var resolver = context.ContentResolver!;
            var cache = context.CacheDir!.AbsolutePath;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var ct = timeout.Token;
            _copying = true;
            try
            {
                if (export != null)
                {
                    await Task.Run(async () =>
                    {
                        await using var output = resolver.OpenOutputStream(uri, "w") ?? throw new IOException();
                        await _proxy.ExportAsync(export, _key, output, ct);
                        await output.FlushAsync(ct);
                    }, ct);
                    if (Current) _owner.Hint("会话导出已保存。");
                    return;
                }
                var entry = await Task.Run(async () =>
                {
                    var mime = resolver.GetType(uri);
                    if (mime is not ("image/png" or "image/jpeg") || !_acceptedTypes.Contains(mime)) throw new InvalidDataException();
                    var path = Path.Combine(cache, $"portal-image-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        var name = PortalTransfer.SanitizeAttachmentName(DocumentPicker.DisplayName(resolver, uri));
                        await using var input = resolver.OpenInputStream(uri) ?? throw new IOException();
                        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                            await PortalTransfer.CopyAsync(input, file, mime, PortalTransfer.ImageLimit, ct);
                        using var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
                        BitmapFactory.DecodeFile(path, bounds);
                        var decoded = PortalAttachmentPolicy.ValidateDecodedDimensions(
                            bounds.OutMimeType, mime, bounds.OutWidth, bounds.OutHeight);
                        if (!decoded.Allowed) throw new InvalidDataException(decoded.ReasonCode);
                        return new PortalSnapshotProvider.Entry(path, mime, name + (mime == "image/png" ? ".png" : ".jpg"));
                    }
                    catch { TryDeleteFile(path); throw; }
                }, ct);
                if (!Current || ct.IsCancellationRequested || _chooser == null)
                {
                    TryDeleteFile(entry.FilePath);
                    return;
                }
                var snapshot = PortalSnapshotProvider.Publish(context, entry);
                _images.Add(snapshot);
                var currentKey = _owner._bridge.Runtime.Host?.Web.Key ?? default;
                if (!_chooserCoordinator.TryComplete(requestCode, currentKey, snapshot.ToString()))
                {
                    _images.Remove(snapshot);
                    PortalSnapshotProvider.Release(snapshot);
                    Settle(null);
                    return;
                }
            }
            catch (Exception) // 含 Java.Lang.SecurityException / IOException / OperationCanceledException 等异常
            {
                if (export != null)
                {
                    if (_owner.Activity is { } activity)
                        Toast.MakeText(activity, "导出未完成。外部存储可能保留空文件或部分内容，请在所选位置检查。", ToastLength.Long)?.Show();
                }
                else if (Current) _owner.Hint("读取失败，请核对访问权限、图片格式和大小。");
            }
            finally { _copying = false; ResetDocument(); }
        }

        private void ConfirmLink(string raw, bool hasUserGesture = true)
        {
            if (!ActivePage) return;
            var currentKey = _owner._bridge.Runtime.Host?.Web.Key ?? default;
            var decision = PortalExportPolicy.ClassifyNavigationOrDownload(
                raw, _port, _key, currentKey, hasUserGesture, isNewWindow: false);
            if (decision.Category == PortalNavigationOrDownloadCategory.TrustedExport)
            {
                OfferExport(raw, hasUserGesture);
                return;
            }
            if (decision.Category != PortalNavigationOrDownloadCategory.ExternalHttpConfirm)
            {
                _owner.Hint(decision.RejectionHint ?? "不支持该链接，请留在当前页面。");
                return;
            }

            var existing = _documentDialog;
            _documentDialog = null;
            try { existing?.Dismiss(); } catch (Exception) { }

            AndroidX.AppCompat.App.AlertDialog? created = null;
            created = new MaterialAlertDialogBuilder(_owner.RequireContext()).SetTitle("在系统浏览器中打开？")!
                .SetMessage(raw)!.SetNegativeButton(Android.Resource.String.Cancel, (_, _) =>
                {
                    if (ReferenceEquals(_documentDialog, created)) _documentDialog = null;
                })
                .SetPositiveButton("打开", (_, _) =>
                {
                    if (ReferenceEquals(_documentDialog, created)) _documentDialog = null;
                    if (!ActivePage) return;
                    try
                    {
                        var intent = new Intent(Intent.ActionView, AUri.Parse(raw)).AddCategory(Intent.CategoryBrowsable);
                        _owner.StartActivity(intent);
                    }
                    catch (Exception) { _owner.Hint("没有可用的浏览器。"); }
                }).Show();
            _documentDialog = created;
            if (created != null)
                created.CancelEvent += (_, _) =>
                {
                    if (ReferenceEquals(_documentDialog, created)) _documentDialog = null;
                };
        }

        private void OfferExport(string raw, bool hasUserGesture = true)
        {
            var decision = PortalExportPolicy.ClassifyNavigationOrDownload(
                raw, _port, _key, _owner._bridge.Runtime.Host?.Web.Key ?? default, hasUserGesture, isNewWindow: false);
            if (decision.Category != PortalNavigationOrDownloadCategory.TrustedExport ||
                decision.ExportMime is not { } mime ||
                !ActivePage || _chooser != null || _copying || _export != null)
            {
                _owner.Hint(decision.RejectionHint ?? "仅支持本机官方会话直接导出，暂不支持临时链接或并发下载。");
                return;
            }
            _export = raw;
            var zip = mime == "application/zip";
            var suggestedName = PortalTransfer.SanitizeExportFilename(zip ? "DSH-session.zip" : "DSH-session.md", mime);
            ConfirmDocument(zip ? "导出会话及子会话 ZIP？可能含敏感信息，上限 64 MiB。" :
                "导出会话 Markdown？可能含敏感信息，上限 64 MiB。",
                DocumentPicker.CreateIntent(suggestedName).SetType(mime));
        }

        private sealed class Downloads(Surface scope) : Java.Lang.Object, IDownloadListener
        {
            public void OnDownloadStart(string? url, string? agent, string? disposition, string? type, long length)
            {
                if (scope.Current) scope.OfferExport(url ?? "", hasUserGesture: true);
            }
        }
    }
}
