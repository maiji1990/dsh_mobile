#region

using Android.Content;
using Android.Graphics;
using Android.Runtime;
using Android.Text;
using Android.Util;
using AndroidX.AppCompat.Widget;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     Markdown 正文专用文本视图：在系统文本绘制之前，为命中的
///     <see cref="InlineCodeBgSpan" /> 逐行绘制 4dp 圆角行内代码胶囊背景。
///     不改写文本内容，因此 <c>textIsSelectable</c> 与复制行为保持系统原生。
/// </summary>
[Register("dshmobile.chat.MarkdownTextView")]
public class MarkdownTextView : AppCompatTextView
{
    private readonly Paint _inlineCodePaint = new(PaintFlags.AntiAlias);
    private readonly RectF _inlineCodeRect = new();

    public MarkdownTextView(Context context) : base(context)
    {
        Initialize();
    }

    public MarkdownTextView(Context context, IAttributeSet? attrs) : base(context, attrs)
    {
        Initialize();
    }

    public MarkdownTextView(Context context, IAttributeSet? attrs, int defStyleAttr)
        : base(context, attrs, defStyleAttr)
    {
        Initialize();
    }

    protected MarkdownTextView(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
        Initialize();
    }

    private void Initialize()
    {
        _inlineCodePaint.SetStyle(Android.Graphics.Paint.Style.Fill);
        _inlineCodePaint.Color = new Color(Context!.GetColor(Resource.Color.dshm_inline_code_bg));
    }

    /// <summary>行内代码胶囊标记 Span；本身不改变文本度量，只作为绘制区间锚点。</summary>
    public sealed class InlineCodeBgSpan : Java.Lang.Object
    {
    }

    protected override void OnDraw(Canvas canvas)
    {
        if (TextFormatted is ISpanned spanned
         && Layout is { } layout
         && spanned.Length() > 0)
        {
            var spans = spanned.GetSpans
                (0, spanned.Length(), Java.Lang.Class.FromType(typeof(InlineCodeBgSpan)));
            if (spans is { Length: > 0 })
            {
                var save = canvas.Save();
                canvas.Translate(TotalPaddingLeft - ScrollX, ExtendedPaddingTop - ScrollY);
                foreach (var item in spans)
                    if (item is InlineCodeBgSpan)
                        DrawInlineCodeBackground(canvas, layout, spanned, item);

                canvas.RestoreToCount(save);
            }
        }

        base.OnDraw(canvas);
    }

    private void DrawInlineCodeBackground
    (
        Canvas canvas,
        Android.Text.Layout layout,
        ISpanned spanned,
        Java.Lang.Object span
    )
    {
        var start = spanned.GetSpanStart(span);
        var end = spanned.GetSpanEnd(span);
        if (start < 0 || end <= start) return;

        var radius = Dp(4f);
        var horizontalPadding = Dp(2f);
        var verticalInset = Dp(3f);
        var firstLine = layout.GetLineForOffset(start);
        var lastLine = layout.GetLineForOffset(end - 1);

        for (var line = firstLine; line <= lastLine; line++)
        {
            var lineStart = Math.Max(start, layout.GetLineStart(line));
            var lineVisibleEnd = layout.GetLineVisibleEnd(line);
            var lineEnd = Math.Min(end, lineVisibleEnd);
            if (lineEnd <= lineStart) continue;

            var left = layout.GetPrimaryHorizontal(lineStart) - horizontalPadding;
            // 当 span 延续到折行末尾时，GetPrimaryHorizontal(lineEnd) 会落到下一行起点，
            // 需改用当前行右边界避免圆角底色反向拉伸。
            var right = lineEnd >= lineVisibleEnd && end > lineVisibleEnd
                ? layout.GetLineRight(line) + horizontalPadding
                : layout.GetPrimaryHorizontal(lineEnd) + horizontalPadding;
            if (right < left) (left, right) = (right, left);

            var top = layout.GetLineTop(line) + verticalInset;
            var bottom = layout.GetLineBottom(line) - verticalInset;
            if (bottom <= top) continue;

            _inlineCodeRect.Set(left, top, right, bottom);
            canvas.DrawRoundRect(_inlineCodeRect, radius, radius, _inlineCodePaint);
        }
    }

    private float Dp(float value)
    {
        return value * (Resources?.DisplayMetrics?.Density ?? 1f);
    }
}
