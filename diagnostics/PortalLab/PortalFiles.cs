#if !DEBUG || !DSH_PORTAL_LAB
#error File transfers require the isolated diagnostic application.
#endif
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
[ContentProvider(["io.github.maiji1990.dshmobile.webcheck.snapshot"], Exported = false, GrantUriPermissions = false)]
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

    internal static AUri Publish(Entry entry)
    {
        var uri = AUri.Parse($"content://io.github.maiji1990.dshmobile.webcheck.snapshot/{Guid.NewGuid():N}")!;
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
        _ = _surface.FinishDocument(result, data);
        return true;
    }

    private sealed partial class Surface
    {
        public int DocumentCode { get; private set; }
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

        private void Pick(IValueCallback callback, WebChromeClient.FileChooserParams? options)
        {
            var types = DocumentPicker.ToMimeTypes(options?.GetAcceptTypes());
            if (!ActivePage || _copying || _chooser != null || _export != null || _images.Count >= 8 ||
                options == null || options.IsCaptureEnabled || (int)options.Mode > 1 ||
                types.Length > 0 && !types.Any(t => t is "image/*" or "image/jpeg" or "image/png" or "*/*"))
            {
                callback.OnReceiveValue(null);
                _owner.Hint("仅支持单张 PNG 或 JPEG 图片，每页最多选取 8 次。");
                return;
            }
            _chooser = callback;
            var allowed = new[] { "image/png", "image/jpeg" }.Where(m => types.Length == 0 ||
                types.Any(t => t == m || t is "image/*" or "*/*")).ToArray();
            _acceptedTypes = allowed;
            ConfirmDocument("选择一张图片交给当前本机 DSH 页面？仅支持 8 MiB 以内的 PNG 或 JPEG。",
                DocumentPicker.OpenIntent(allowed, false));
        }

        private void ConfirmDocument(string message, Intent intent)
        {
            var dialog = new MaterialAlertDialogBuilder(_owner.RequireContext()).SetTitle("文件授权")!
                .SetMessage(message)!.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => ResetDocument())
                .SetPositiveButton("选择文件", (_, _) =>
                {
                    if (!ActivePage || _nextDocument >= 30000) { ResetDocument(); return; }
                    try
                    {
                        DocumentCode = ++_nextDocument;
#pragma warning disable CS0618
                        _owner.StartActivityForResult(intent, DocumentCode);
#pragma warning restore CS0618
                    }
                    catch (Exception) { ResetDocument(); _owner.Hint("系统文件选择器不可用。"); }
                }).Show();
            if (dialog != null) dialog.CancelEvent += (_, _) => ResetDocument();
            else ResetDocument();
        }

        private void ResetDocument()
        {
            DocumentCode = 0;
            _export = null;
            Settle(null);
        }

        public async Task FinishDocument(Result result, Intent? data)
        {
            DocumentCode = 0;
            var export = _export;
            var grant = export == null ? ActivityFlags.GrantReadUriPermission : ActivityFlags.GrantWriteUriPermission;
            if (!Current || result != Result.Ok || data == null || (data.Flags & grant) == 0 ||
                DocumentPicker.ResultUris(data) is not [{ Scheme: "content" } uri] ||
                string.IsNullOrEmpty(uri.Authority) || uri.Authority.StartsWith("io.github.maiji1990.dshmobile", StringComparison.Ordinal))
            {
                ResetDocument();
                if (result == Result.Ok) _owner.Hint("文件来源或授权无效，请重新选择一个文件。");
                return;
            }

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
                        var name = new string(Path.GetFileNameWithoutExtension(DocumentPicker.DisplayName(resolver, uri))
                            .Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(56).ToArray());
                        await using var input = resolver.OpenInputStream(uri) ?? throw new IOException();
                        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write))
                            await PortalTransfer.CopyAsync(input, file, mime, PortalTransfer.ImageLimit, ct);
                        using var bounds = new BitmapFactory.Options { InJustDecodeBounds = true };
                        BitmapFactory.DecodeFile(path, bounds);
                        if (bounds.OutMimeType != mime || bounds.OutWidth <= 0 || bounds.OutHeight <= 0 ||
                            (long)bounds.OutWidth * bounds.OutHeight > 24000000) throw new InvalidDataException();
                        return new PortalSnapshotProvider.Entry(path, mime, name + (mime == "image/png" ? ".png" : ".jpg"));
                    }
                    catch { File.Delete(path); throw; }
                }, ct);
                if (!Current || ct.IsCancellationRequested || _chooser == null) { File.Delete(entry.FilePath); return; }
                var snapshot = PortalSnapshotProvider.Publish(entry);
                _images.Add(snapshot);
                Settle(snapshot);
            }
            catch (Exception)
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

        private void ConfirmLink(string raw)
        {
            if (!ActivePage) return;
            if (PortalTransfer.Export(raw, _port) != null) { OfferExport(raw); return; }
            if (PortalNavigation.Decide(raw, PortalRequestKind.ExternalLink, _port, _key, _key, null, true)
                != PortalDecision.ConfirmExternally)
            {
                _owner.Hint("不支持该链接，请留在当前页面。");
                return;
            }
            new MaterialAlertDialogBuilder(_owner.RequireContext()).SetTitle("在系统浏览器中打开？")!
                .SetMessage(raw)!.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
                .SetPositiveButton("打开", (_, _) =>
                {
                    if (!ActivePage) return;
                    try
                    {
                        var intent = new Intent(Intent.ActionView, AUri.Parse(raw)).AddCategory(Intent.CategoryBrowsable);
                        _owner.StartActivity(intent);
                    }
                    catch (Exception) { _owner.Hint("没有可用的浏览器。"); }
                }).Show();
        }

        private void OfferExport(string raw)
        {
            var mime = PortalTransfer.Export(raw, _port);
            if (!ActivePage || mime == null || _chooser != null || _copying || _export != null)
            {
                _owner.Hint("仅支持本机官方会话直接导出，暂不支持临时链接或并发下载。");
                return;
            }
            _export = raw;
            var zip = mime == "application/zip";
            ConfirmDocument(zip ? "导出会话及子会话 ZIP？可能含敏感信息，上限 64 MiB。" :
                "导出会话 Markdown？可能含敏感信息，上限 64 MiB。",
                DocumentPicker.CreateIntent(zip ? "DSH-session.zip" : "DSH-session.md").SetType(mime));
        }

        private sealed class Downloads(Surface scope) : Java.Lang.Object, IDownloadListener
        {
            public void OnDownloadStart(string? url, string? agent, string? disposition, string? type, long length)
            {
                if (scope.Current) scope.OfferExport(url ?? "");
            }
        }
    }
}
