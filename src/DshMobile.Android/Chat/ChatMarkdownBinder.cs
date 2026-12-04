#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Text;
using Android.Text.Method;
using Android.Text.Style;
using Android.Util;
using Android.Views;
using AndroidX.AppCompat.Content.Res;
using DshMobile.Agent.Rendering;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.Snackbar;
using ClipboardManager = Android.Content.ClipboardManager;

#endregion

namespace DshMobile.App.Chat;

/// <summary>
///     将纯托管 <see cref="MarkdownRenderResult" /> 绑定到 XML 模板视图（N-04-02）：
///     段落/标题/列表/引用转为 <see cref="SpannableStringBuilder" />，代码块/Diff/表格分别加载对应 XML 视图；
///     外链统一弹出安全确认后交由系统浏览器打开，绝不内嵌 WebView。
/// </summary>
internal static class ChatMarkdownBinder
{
    /// <summary>代码块默认折叠时展示的最大行数。</summary>
    private const int CodeCollapsedLineCount = 12;

    /// <summary>触发“自动换行”入口的长行阈值（字符数）。</summary>
    private const int CodeLongLineThreshold = 48;

    public static void BindSegments
    (
        ViewGroup container,
        IReadOnlyList<MarkdownSegment> segments,
        LayoutInflater inflater
    )
    {
        container.RemoveAllViews();
        var ctx = container.Context!;
        for (var index = 0; index < segments.Count; index++)
        {
            var seg = segments[index];
            var previous = index > 0 ? segments[index - 1] : null;
            var next = index + 1 < segments.Count ? segments[index + 1] : null;
            View? view = null;

            switch (seg)
            {
                case MarkdownTextSegment textSeg:
                {
                    var tv = (TextView)inflater.Inflate(ResourceConstant.Layout.item_chat_md_text, container, false)!;
                    BindTextSegment(ctx, tv, textSeg);
                    view = tv;
                    break;
                }
                case MarkdownCodeSegment codeSeg:
                {
                    var card = inflater.Inflate(ResourceConstant.Layout.view_chat_code_block, container, false)!;
                    BindCodeBlock(ctx, card, codeSeg);
                    view = card;
                    break;
                }
                case MarkdownDiffSegment diffSeg:
                {
                    var card = inflater.Inflate(ResourceConstant.Layout.view_chat_diff_block, container, false)!;
                    BindDiffBlock(ctx, card, diffSeg, inflater);
                    view = card;
                    break;
                }
                case MarkdownTableSegment tableSeg:
                {
                    var card = inflater.Inflate(ResourceConstant.Layout.view_chat_table_block, container, false)!;
                    BindTableBlock(ctx, card, tableSeg, inflater);
                    view = card;
                    break;
                }
                case MarkdownThematicBreakSegment:
                {
                    view = inflater.Inflate(ResourceConstant.Layout.item_chat_md_divider, container, false)!;
                    break;
                }
            }

            if (view is null) continue;

            ApplySegmentSpacing(ctx, view, seg, previous, next);
            container.AddView(view);
        }
    }

    /// <summary>
    ///     按相邻段类型计算单侧段间距：只在上方向保留空隙，避免上下 margin 叠加成双倍行距。
    ///     列表项之间 4dp，普通段之间 8dp，标题前 18/16/14/12dp、标题后 6/5/4/3dp。
    /// </summary>
    internal static (int TopDp, int BottomDp) ResolveSegmentSpacing
    (
        MarkdownSegment current,
        MarkdownSegment? previous,
        MarkdownSegment? next
    )
    {
        _ = next;
        if (previous is null) return (0, 0);
        return (ResolveGapBefore(current, previous), 0);
    }

    /// <summary>计算当前段相对前一段的段前间距（dp）。</summary>
    private static int ResolveGapBefore(MarkdownSegment current, MarkdownSegment previous)
    {
        if (previous is MarkdownTextSegment { Kind: MarkdownSegmentKind.Heading } previousHeading)
        {
            var level = Math.Clamp(previousHeading.HeadingLevel, 1, 4);
            return level switch { 1 => 6, 2 => 5, 3 => 4, _ => 3 };
        }

        if (current is MarkdownTextSegment { Kind: MarkdownSegmentKind.Heading } heading)
        {
            var level = Math.Clamp(heading.HeadingLevel, 1, 4);
            return level switch { 1 => 18, 2 => 16, 3 => 14, _ => 12 };
        }

        if (current is MarkdownTextSegment { Kind: MarkdownSegmentKind.ListItem })
            return previous is MarkdownTextSegment { Kind: MarkdownSegmentKind.ListItem } ? 4 : 8;

        return 8;
    }

    /// <summary>把段间距写入视图外边距；布局根须使用 MarginLayoutParams（LinearLayout 默认满足）。</summary>
    internal static void ApplySegmentSpacing
    (
        Context ctx,
        View view,
        MarkdownSegment current,
        MarkdownSegment? previous,
        MarkdownSegment? next
    )
    {
        var (topDp, bottomDp) = ResolveSegmentSpacing(current, previous, next);
        if (view.LayoutParameters is not ViewGroup.MarginLayoutParams margins) return;

        margins.TopMargin = Dp(ctx, topDp);
        margins.BottomMargin = Dp(ctx, bottomDp);
        view.LayoutParameters = margins;
    }

    private static void BindTextSegment(Context ctx, TextView tv, MarkdownTextSegment seg)
    {
        var rawPrefix = seg.Kind == MarkdownSegmentKind.ListItem
                            ? seg.ListPrefix ?? string.Empty
                            : string.Empty;
        var isOrderedList = rawPrefix.Length > 0 && char.IsDigit(rawPrefix[0]);
        var isUnorderedList = seg.Kind == MarkdownSegmentKind.ListItem
                           && !isOrderedList
                           && rawPrefix.Trim().Length > 0;
        // 有序列表保留序号文本；无序列表与继续段落不把 "• " / 缩进空格写进可复制正文。
        var prefix = isOrderedList ? rawPrefix : string.Empty;
        var fullText = prefix + seg.PlainText;
        var builder = new SpannableStringBuilder(fullText);
        var offset = prefix.Length;
        var depth = Math.Max(1, seg.ListDepth);
        var baseIndent = Dp(ctx, 16) + (depth - 1) * Dp(ctx, 14);

        if (seg.Kind == MarkdownSegmentKind.Heading)
        {
            builder.SetSpan(new StyleSpan(TypefaceStyle.Bold), 0, fullText.Length, SpanTypes.ExclusiveExclusive);
            var scale = seg.HeadingLevel switch
                        {
                            1 => 1.40f,
                            2 => 1.23f,
                            3 => 1.10f,
                            _ => 1.00f
                        };
            builder.SetSpan(new RelativeSizeSpan(scale), 0, fullText.Length, SpanTypes.ExclusiveExclusive);
        }
        else if (seg.Kind == MarkdownSegmentKind.Quote)
        {
            builder.SetSpan
                (
                 new ForegroundColorSpan(ResolveAttrColor(ctx, ResourceConstant.Attribute.colorOnSurfaceVariant)), 0,
                 fullText.Length, SpanTypes.ExclusiveExclusive
                );
            builder.SetSpan
                (
                 new QuoteBlockSpan
                     (
                      Dp(ctx, 12),
                      Dp(ctx, 3),
                      new Color(ctx.GetColor(ResourceConstant.Color.dshm_quote_bar)),
                      new Color(ctx.GetColor(ResourceConstant.Color.dshm_quote_bg))
                     ),
                 0,
                 fullText.Length,
                 SpanTypes.ExclusiveExclusive
                );
        }
        else if (seg.Kind == MarkdownSegmentKind.ListItem)
        {
            if (isUnorderedList)
            {
                builder.SetSpan
                    (
                     new BulletLeadingMarginSpan
                         (
                          baseIndent,
                          Dp(ctx, 2.2f),
                          ResolveAttrColor(ctx, ResourceConstant.Attribute.colorOnSurfaceVariant)
                         ),
                     0,
                     fullText.Length,
                     SpanTypes.ExclusiveExclusive
                    );
            }
            else
            {
                var prefixWidth = isOrderedList
                                      ? (int)Math.Ceiling(tv.Paint?.MeasureText(prefix) ?? 0f)
                                      : 0;
                builder.SetSpan
                    (
                     // 按序号实测宽度精准悬挂：首行从序号起点开始，续行对齐正文起点。
                     new LeadingMarginSpanStandard(baseIndent, baseIndent + prefixWidth),
                     0,
                     fullText.Length,
                     SpanTypes.ExclusiveExclusive
                    );

                if (isOrderedList)
                {
                    builder.SetSpan
                        (
                         new ForegroundColorSpan
                             (ResolveAttrColor(ctx, ResourceConstant.Attribute.colorOnSurfaceVariant)),
                         0,
                         prefix.Length,
                         SpanTypes.ExclusiveExclusive
                        );
                    builder.SetSpan(new TnumSpan(), 0, prefix.Length, SpanTypes.ExclusiveExclusive);
                }
            }
        }

        var linkColor = ResolveAttrColor(ctx, ResourceConstant.Attribute.colorPrimary);
        var inlineCodeColor = new Color(ctx.GetColor(ResourceConstant.Color.dshm_inline_code_fg));

        foreach (var span in seg.Spans)
        {
            var start = offset + span.Start;
            var end = start + span.Length;
            if (start < 0 || end > fullText.Length || start >= end) continue;
            switch (span.Kind)
            {
                case MarkdownSpanKind.Strong:
                    builder.SetSpan(new StyleSpan(TypefaceStyle.Bold), start, end, SpanTypes.ExclusiveExclusive);
                    break;
                case MarkdownSpanKind.Emphasis:
                    builder.SetSpan(new StyleSpan(TypefaceStyle.Italic), start, end, SpanTypes.ExclusiveExclusive);
                    break;
                case MarkdownSpanKind.Strikethrough:
                    builder.SetSpan(new StrikethroughSpan(), start, end, SpanTypes.ExclusiveExclusive);
                    break;
                case MarkdownSpanKind.InlineCode:
                    builder.SetSpan
                        (new MarkdownTextView.InlineCodeBgSpan(), start, end, SpanTypes.ExclusiveExclusive);
                    builder.SetSpan(new RelativeSizeSpan(0.90f), start, end, SpanTypes.ExclusiveExclusive);
                    builder.SetSpan(new TypefaceSpan("monospace"), start, end, SpanTypes.ExclusiveExclusive);
                    builder.SetSpan(new ForegroundColorSpan(inlineCodeColor), start, end, SpanTypes.ExclusiveExclusive);
                    break;
                case MarkdownSpanKind.Link when !string.IsNullOrWhiteSpace(span.Url):
                    builder.SetSpan
                        (new ExternalUrlSpan(ctx, span.Url!, linkColor), start, end, SpanTypes.ExclusiveExclusive);
                    break;
            }
        }

        tv.SetText(builder, TextView.BufferType.Spannable);
        if (seg.Spans.Any(s => s.Kind == MarkdownSpanKind.Link)) tv.MovementMethod = LinkMovementMethod.Instance;
    }

    private static int Dp(Context ctx, int value)
    {
        return (int)Math.Round(value * ctx.Resources!.DisplayMetrics!.Density);
    }

    private static int Dp(Context ctx, float value)
    {
        return (int)Math.Round(value * ctx.Resources!.DisplayMetrics!.Density);
    }

    private static void BindCodeBlock(Context ctx, View card, MarkdownCodeSegment seg)
    {
        var copyBtn = card.FindViewById<MaterialButton>(ResourceConstant.Id.code_block_copy)!;
        var wrapBtn = card.FindViewById<MaterialButton>(ResourceConstant.Id.code_block_wrap)!;
        var languageView = card.FindViewById<TextView>(ResourceConstant.Id.code_block_language)!;
        var scrollView = card.FindViewById<HorizontalScrollView>(ResourceConstant.Id.code_block_scroll)!;
        var bodyView = card.FindViewById<TextView>(ResourceConstant.Id.code_block_body)!;
        var wrappedBodyView = card.FindViewById<TextView>(ResourceConstant.Id.code_block_body_wrapped)!;
        var foldDivider = card.FindViewById<View>(ResourceConstant.Id.code_block_fold_divider)!;
        var foldToggle = card.FindViewById<MaterialButton>(ResourceConstant.Id.code_block_fold_toggle)!;

        var language = string.IsNullOrWhiteSpace(seg.Language)
                           ? ctx.GetString(ResourceConstant.String.chat_code_language_fallback)
                           : seg.Language.Trim();
        languageView.Text = language;

        // 统一换行符后去掉首尾空行（含只由空格 / Tab 组成的空白行），再按行折叠，
        // 避免 Header 与首行代码之间、或代码末尾与 14dp 底距之间多出空行。
        var normalizedCode = seg.Code
                                .Replace("\r\n", "\n", StringComparison.Ordinal)
                                .Replace('\r', '\n');
        var normalizedLines = normalizedCode.Split('\n');
        var firstCodeLine = 0;
        var lastCodeLine = normalizedLines.Length - 1;
        while (firstCodeLine <= lastCodeLine && string.IsNullOrWhiteSpace(normalizedLines[firstCodeLine]))
            firstCodeLine++;
        while (lastCodeLine >= firstCodeLine && string.IsNullOrWhiteSpace(normalizedLines[lastCodeLine]))
            lastCodeLine--;
        var fullText = firstCodeLine > lastCodeLine
                           ? string.Empty
                           : string.Join("\n", normalizedLines, firstCodeLine, lastCodeLine - firstCodeLine + 1);
        var lines = fullText.Split('\n');
        // Markdown 围栏代码常以单个换行结尾；末尾空行不计入“总行数”，避免 12 行代码误显示为 13 行。
        var totalLines = lines.Length > 1 && lines[^1].Length == 0
                             ? lines.Length - 1
                             : lines.Length;
        var canFold = totalLines > CodeCollapsedLineCount;
        var foldedText = canFold
                             ? string.Join("\n", lines, 0, CodeCollapsedLineCount)
                             : fullText;
        var hasLongLine = HasLongCodeLine(lines);

        var isExpanded = false;
        var isWrapped = false;
        RotateDrawable? rotatingFoldIcon = null;

        // 两种正文视图共用同一份文本与语法着色：切换换行只改可见性，避免 RecyclerView 内闪烁。
        void ApplyBodyText()
        {
            var text = isExpanded ? fullText : foldedText;
            ApplyCodeSyntax(ctx, bodyView, text, seg.Language);
            ApplyCodeSyntax(ctx, wrappedBodyView, text, seg.Language);
        }

        void ApplyFoldState()
        {
            foldDivider.Visibility = canFold ? ViewStates.Visible : ViewStates.Gone;
            foldToggle.Visibility = canFold ? ViewStates.Visible : ViewStates.Gone;
            if (!canFold) return;

            foldToggle.Text = isExpanded
                                  ? ctx.GetString(ResourceConstant.String.chat_code_collapse)
                                  : ctx.GetString(ResourceConstant.String.chat_code_expand_all_fmt, totalLines);
            if (rotatingFoldIcon is not null)
                // 0..10000 对应 0°..180°：展开时箭头朝上，折叠时朝下。
                rotatingFoldIcon.SetLevel(isExpanded ? 10000 : 0);
        }

        void ApplyWrapState()
        {
            scrollView.Visibility = isWrapped ? ViewStates.Gone : ViewStates.Visible;
            wrappedBodyView.Visibility = isWrapped ? ViewStates.Visible : ViewStates.Gone;
            wrapBtn.Selected = isWrapped;
            wrapBtn.ContentDescription = ctx.GetString
                (
                 isWrapped ? ResourceConstant.String.chat_code_wrap_off : ResourceConstant.String.chat_code_wrap
                );
        }

        wrapBtn.Visibility = hasLongLine ? ViewStates.Visible : ViewStates.Gone;

        var expandIcon = AppCompatResources.GetDrawable(ctx, ResourceConstant.Drawable.ic_expand_more);
        if (expandIcon is not null)
        {
            rotatingFoldIcon = new RotateDrawable();
            rotatingFoldIcon.Drawable = expandIcon;
            rotatingFoldIcon.FromDegrees = 0f;
            rotatingFoldIcon.ToDegrees = 180f;
            rotatingFoldIcon.SetLevel(0);
            foldToggle.Icon = rotatingFoldIcon;
        }

        ApplyBodyText();
        ApplyFoldState();
        ApplyWrapState();

        copyBtn.Click += (_, _) =>
        {
            var clipboard = (ClipboardManager?)ctx.GetSystemService(Context.ClipboardService);
            clipboard?.PrimaryClip = ClipData.NewPlainText("code", seg.Code);
            Snackbar.Make(card, ResourceConstant.String.chat_code_copied, Snackbar.LengthShort).Show();
        };

        foldToggle.Click += (_, _) =>
        {
            if (!canFold) return;
            isExpanded = !isExpanded;
            ApplyBodyText();
            ApplyFoldState();
        };

        wrapBtn.Click += (_, _) =>
        {
            if (!hasLongLine) return;
            isWrapped = !isWrapped;
            ApplyWrapState();
        };
    }

    /// <summary>判断代码中是否存在需要自动换行入口的超长行。</summary>
    private static bool HasLongCodeLine(string[] lines)
    {
        foreach (var line in lines)
            if (line.Length > CodeLongLineThreshold)
                return true;

        return false;
    }

    private static void BindDiffBlock(Context ctx, View card, MarkdownDiffSegment seg, LayoutInflater inflater)
    {
        var linesContainer = card.FindViewById<LinearLayout>(ResourceConstant.Id.diff_block_lines)!;
        linesContainer.RemoveAllViews();
        foreach (var line in seg.Lines)
        {
            var tv = (TextView)inflater.Inflate(ResourceConstant.Layout.item_chat_diff_line, linesContainer, false)!;
            tv.Text = line.Text;
            switch (line.LineKind)
            {
                case DiffLineKind.Added:
                    tv.SetBackgroundColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_add_bg)));
                    tv.SetTextColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_add_fg)));
                    break;
                case DiffLineKind.Removed:
                    tv.SetBackgroundColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_del_bg)));
                    tv.SetTextColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_del_fg)));
                    break;
                case DiffLineKind.HunkHeader:
                    tv.SetBackgroundColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_hunk_bg)));
                    tv.SetTextColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_diff_hunk_fg)));
                    break;
                default:
                    tv.SetTextColor(ResolveAttrColor(ctx, ResourceConstant.Attribute.colorOnSurface));
                    break;
            }

            linesContainer.AddView(tv);
        }
    }

    private static void BindTableBlock(Context ctx, View card, MarkdownTableSegment seg, LayoutInflater inflater)
    {
        var grid = card.FindViewById<TableLayout>(ResourceConstant.Id.table_block_grid)!;
        grid.RemoveAllViews();
        // 让短表格（尤其 2 列）在 fillViewport 下均分铺满卡片宽度，避免右侧留白。
        grid.StretchAllColumns = true;

        if (seg.Headers.Count > 0)
        {
            var headerRow = (TableRow)inflater.Inflate(ResourceConstant.Layout.item_chat_table_row, grid, false)!;
            foreach (var h in seg.Headers)
            {
                var cell = (TextView)inflater.Inflate(ResourceConstant.Layout.item_chat_table_cell, headerRow, false)!;
                cell.Text = h;
                AllowCellWrap(cell);
                cell.SetTypeface(cell.Typeface, TypefaceStyle.Bold);
                // 表头使用 4–5% 中性微底（与行内代码同一层雾），保持极淡且不抢正文。
                cell.SetBackgroundColor(new Color(ctx.GetColor(ResourceConstant.Color.dshm_inline_code_bg)));
                headerRow.AddView(cell);
            }

            grid.AddView(headerRow);
        }

        foreach (var row in seg.Rows)
        {
            var tr = (TableRow)inflater.Inflate(ResourceConstant.Layout.item_chat_table_row, grid, false)!;
            foreach (var cellText in row)
            {
                var cell = (TextView)inflater.Inflate(ResourceConstant.Layout.item_chat_table_cell, tr, false)!;
                cell.Text = cellText;
                AllowCellWrap(cell);
                tr.AddView(cell);
            }

            grid.AddView(tr);
        }
    }

    /// <summary>单元格内允许换行并取消省略号；超出屏幕宽度时由外层 HorizontalScrollView 横向滚动查看。</summary>
    private static void AllowCellWrap(TextView cell)
    {
        cell.SetSingleLine(false);
        cell.Ellipsize = null;
    }

    /// <summary>
    ///     把纯托管语法扫描结果映射为 Android 文本 Span；着色只覆盖 token 本身，不改变字号与行高。
    /// </summary>
    internal static void ApplyCodeSyntax(Context ctx, TextView view, string text, string? language)
    {
        ApplyTokens(ctx, view, text, CodeSyntaxHighlighter.Highlight(text, language));
    }

    /// <summary>
    ///     终端卡片专用着色：仅对 <c>$ </c> 命令行着色，stdout / stderr 保持中性正文色，
    ///     防止普通英文错误消息被误识别成关键字。
    /// </summary>
    internal static void ApplyTerminalSyntax(Context ctx, TextView view, string text)
    {
        ApplyTokens(ctx, view, text, CodeSyntaxHighlighter.HighlightTerminal(text));
    }

    private static void ApplyTokens
    (
        Context ctx,
        TextView view,
        string text,
        IReadOnlyList<CodeSyntaxToken> tokens
    )
    {
        var builder = new SpannableStringBuilder(text);
        foreach (var token in tokens)
        {
            var color = new Color(ctx.GetColor(ResolveSyntaxColor(token.Kind)));
            builder.SetSpan
                (
                 new ForegroundColorSpan(color),
                 token.Start,
                 token.Start + token.Length,
                 SpanTypes.ExclusiveExclusive
                );
        }

        view.SetText(builder, TextView.BufferType.Spannable);
    }

    private static int ResolveSyntaxColor(CodeSyntaxTokenKind kind)
    {
        return kind switch
               {
                   CodeSyntaxTokenKind.Comment => ResourceConstant.Color.dshm_syntax_comment,
                   CodeSyntaxTokenKind.String  => ResourceConstant.Color.dshm_syntax_string,
                   CodeSyntaxTokenKind.Keyword => ResourceConstant.Color.dshm_syntax_keyword,
                   CodeSyntaxTokenKind.Number  => ResourceConstant.Color.dshm_syntax_number,
                   CodeSyntaxTokenKind.Prompt  => ResourceConstant.Color.dshm_syntax_prompt,
                   _                           => ResourceConstant.Color.dshm_syntax_path
               };
    }

    private static Color ResolveAttrColor(Context ctx, int attrId)
    {
        var tv = new TypedValue();
        return ctx.Theme?.ResolveAttribute(attrId, tv, true) == true
                   ? new Color(tv.Data)
                   : new Color(ctx.GetColor(Android.Resource.Color.Black));
    }

    /// <summary>只对有序列表序号启用等宽数字，避免影响正文其他数字。</summary>
    private sealed class TnumSpan : MetricAffectingSpan
    {
        public override void UpdateDrawState(TextPaint? ds)
        {
            if (ds is not null) ds.FontFeatureSettings = "tnum";
        }

        public override void UpdateMeasureState(TextPaint? p)
        {
            if (p is not null) p.FontFeatureSettings = "tnum";
        }
    }

    /// <summary>有序列表悬挂缩进：首行留出序号宽度，续行对齐到正文起点。</summary>
    private sealed class HangingLeadingMarginSpan(int firstIndent, int restIndent)
        : Java.Lang.Object, ILeadingMarginSpan
    {
        public int GetLeadingMargin(bool first)
        {
            return first ? firstIndent : restIndent;
        }

        public void DrawLeadingMargin
        (
            Canvas? c,
            Paint? p,
            int x,
            int dir,
            int top,
            int baseline,
            int bottom,
            Java.Lang.ICharSequence? text,
            int start,
            int end,
            bool first,
            Android.Text.Layout? layout
        )
        {
            // 仅提供悬挂缩进，不额外绘制。
        }
    }

    /// <summary>无序列表圆点：由 Canvas 自绘，不进入可复制正文。</summary>
    private sealed class BulletLeadingMarginSpan
    (
        int indent,
        int radius,
        Color color
    ) : Java.Lang.Object, ILeadingMarginSpan
    {
        public int GetLeadingMargin(bool first)
        {
            return indent;
        }

        public void DrawLeadingMargin
        (
            Canvas? c,
            Paint? p,
            int x,
            int dir,
            int top,
            int baseline,
            int bottom,
            Java.Lang.ICharSequence? text,
            int start,
            int end,
            bool first,
            Android.Text.Layout? layout
        )
        {
            if (!first || c is null || p is null) return;

            var oldColor = p.Color;
            var oldAntiAlias = p.AntiAlias;
            p.AntiAlias = true;
            p.Color = color;
            var centerX = x + indent - radius * 2f;
            var centerY = (top + bottom) / 2f;
            c.DrawCircle(centerX, centerY, radius, p);
            p.Color = oldColor;
            p.AntiAlias = oldAntiAlias;
        }
    }

    /// <summary>引用块：左 3dp 圆角竖条 + 柔和底色 + 12dp 左内距，全部由 Canvas 自绘。</summary>
    private sealed class QuoteBlockSpan
    (
        int indent,
        int barWidth,
        Color barColor,
        Color backgroundColor
    ) : Java.Lang.Object, ILeadingMarginSpan, ILineBackgroundSpan
    {
        public int GetLeadingMargin(bool first)
        {
            return indent;
        }

        public void DrawLeadingMargin
        (
            Canvas? c,
            Paint? p,
            int x,
            int dir,
            int top,
            int baseline,
            int bottom,
            Java.Lang.ICharSequence? text,
            int start,
            int end,
            bool first,
            Android.Text.Layout? layout
        )
        {
            // 竖条与底色统一在 DrawBackground 中按行绘制。
        }

        public void DrawBackground
        (
            Canvas canvas,
            Paint paint,
            int left,
            int right,
            int top,
            int baseline,
            int bottom,
            Java.Lang.ICharSequence? text,
            int start,
            int end,
            int lineNumber
        )
        {
            var oldColor = paint.Color;
            var oldAntiAlias = paint.AntiAlias;

            paint.AntiAlias = true;
            paint.Color = backgroundColor;
            canvas.DrawRect(left, top, right, bottom, paint);

            paint.Color = barColor;
            var barLeft = left + 2f;
            canvas.DrawRoundRect
                (barLeft, top + 2f, barLeft + barWidth, bottom - 2f, 1.5f, 1.5f, paint);

            paint.Color = oldColor;
            paint.AntiAlias = oldAntiAlias;
        }
    }

    private sealed class ExternalUrlSpan(Context context, string url, Color color) : ClickableSpan
    {
        public override void UpdateDrawState(TextPaint ds)
        {
            base.UpdateDrawState(ds);
            ds.Color = color;
            ds.UnderlineText = true;
        }

        public override void OnClick(View widget)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
             || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return;
            new MaterialAlertDialogBuilder(context)
               .SetTitle(ResourceConstant.String.chat_external_link_title)!
               .SetMessage(uri.ToString())!
               .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
               .SetPositiveButton
                    (
                     ResourceConstant.String.chat_external_link_open, (_, _) =>
                     {
                         var intent = new Intent(Intent.ActionView, Android.Net.Uri.Parse(uri.ToString()));
                         intent.AddCategory(Intent.CategoryBrowsable);
                         context.StartActivity(intent);
                     }
                    )
               .Show();
        }
    }
}
