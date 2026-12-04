#region

using DshMobile.Agent.Engines;
using DshMobile.Agent.Presentation;
using DshMobile.Agent.Sdui;
using System.Text;
using System.Text.Json;

#endregion

namespace DshMobile.App.Chat;

/// <summary>工具调用的人类可读类别，用于分组摘要与操作描述。</summary>
internal enum ToolCategory
{
    /// <summary>读取文件类工具。</summary>
    Read,

    /// <summary>搜索 / 列举类工具。</summary>
    Search,

    /// <summary>写入或编辑文件类工具。</summary>
    Edit,

    /// <summary>执行命令类工具。</summary>
    Command,

    /// <summary>其余无法归类的工具。</summary>
    Other
}

/// <summary>流式 Live 指示行的状态种类；本地化文本由 Adapter 从 <c>strings.xml</c> 读取。</summary>
internal enum LiveStatusKind
{
    /// <summary>正在思考（模型推理中）。</summary>
    Thinking,

    /// <summary>正在执行（工具运行中）。</summary>
    Executing
}

/// <summary>
///     同一 Turn 内连续多个工具调用聚合后的时间线项。
///     <c>ItemId</c> 形如 <c>toolgrp:{turnSeq}:{firstCallId}</c>，在工具流式推进时保持稳定。
/// </summary>
internal sealed record ToolGroupTimelineItem
(
    string ItemId,
    long TurnSeq,
    IReadOnlyList<ToolCallRow> Tools,
    IReadOnlyDictionary<ToolCategory, int> CategoryCounts,
    bool HasActive,
    bool HasError,
    IReadOnlyList<string> WorkspaceFiles,
    bool HasEditOperation,
    ChatPluginPanelEntry? PluginPanel = null
) : ChatTimelineItem(ItemId);

/// <summary>助手 Turn 末尾的元信息 / 复制入口；仅在存在真实耗时或可复制正文时生成。</summary>
internal sealed record ReplyFooterTimelineItem
(
    string ItemId,
    long TurnSeq,
    long? DurationMs,
    string CopyText
) : ChatTimelineItem(ItemId);

/// <summary>流式产生中的状态指示行；具体文案由 Adapter 按 <see cref="Kind" /> 本地化。</summary>
internal sealed record LiveStatusTimelineItem
(
    string ItemId,
    LiveStatusKind Kind
) : ChatTimelineItem(ItemId);

/// <summary>
///     第三方插件工具结果富卡片（ADR-0046）；仅在业务层成功渲染出
///     <see cref="ChatPluginToolCardData" /> 时生成，紧跟对应工具分组之后。
///     <c>ItemId</c> 形如 <c>plugincard:{turnSeq}:{callId}</c>，在同一 Turn 内保持稳定。
/// </summary>
internal sealed record PluginToolCardTimelineItem
(
    string ItemId,
    long TurnSeq,
    string CallId,
    ChatPluginToolCardData Card
) : ChatTimelineItem(ItemId);

/// <summary>助手 Markdown 块的语义角色，用于决定段间距、复制文本的块间距与回答排版。</summary>
internal enum MarkdownBlockRole
{
    /// <summary>普通段落。</summary>
    Paragraph,

    /// <summary>标题（层级由 <see cref="ChatTimelineProjector.ResolveHeadingLevel" /> 解析）。</summary>
    Heading,

    /// <summary>引用块。</summary>
    Quote,

    /// <summary>列表项。</summary>
    ListItem,

    /// <summary>代码块。</summary>
    CodeBlock,

    /// <summary>表格。</summary>
    Table,

    /// <summary>分隔线。</summary>
    ThematicBreak
}

/// <summary>
///     单个 Markdown 块的上下文角色。只有真正相邻的块才填充前后角色；
///     中间插入过程卡 / 其它行时视为不连续，前后角色保持 <c>null</c>。
/// </summary>
internal readonly record struct MarkdownBlockContext
(
    MarkdownBlockRole Role,
    MarkdownBlockRole? PrevRole,
    MarkdownBlockRole? NextRole
);

/// <summary>过程聚合卡内的单个步骤；只承载渲染所需的只读数据。</summary>
internal abstract record ProcessStep(string ItemId);

/// <summary>思考步骤：保留首句预览与真实耗时，供聚合卡折叠态展示。</summary>
internal sealed record ReasoningProcessStep
(
    string ItemId,
    ReasoningBlockRow Row,
    string Preview,
    long? DurationMs,
    bool IsActive
) : ProcessStep(ItemId);

/// <summary>工具步骤：保留类别、人类可读摘要与运行态。</summary>
internal sealed record ToolProcessStep
(
    string ItemId,
    ToolCallRow Row,
    ToolCategory Category,
    string Summary,
    bool IsActive
) : ProcessStep(ItemId)
{
    /// <summary>工具是否以失败结束。</summary>
    public bool IsError => Row.IsError || Row.Phase == ToolPhase.Error;

    /// <summary>真实耗时；缺失时为 <c>null</c>。</summary>
    public long? DurationMs => Row.DurationMs;
}

/// <summary>命令步骤：保留命令摘要与成功 / 失败 / 运行中状态。</summary>
internal sealed record CommandProcessStep
(
    string ItemId,
    CommandRow Row,
    string Summary,
    bool IsActive
) : ProcessStep(ItemId)
{
    /// <summary>命令是否明确失败。</summary>
    public bool IsError => Row.Succeeded == false;
}

/// <summary>
///     同一 Turn 内被非空 Markdown 块分隔出的连续过程段（思考 / 工具 / 命令）。
///     <c>ItemId</c> 形如 <c>proc:{turnSeq}:{processSegmentIndex}</c>，在同一 Turn 内稳定。
/// </summary>
internal sealed record ProcessTimelineItem
(
    string ItemId,
    long TurnSeq,
    IReadOnlyList<ProcessStep> Steps,
    IReadOnlyList<string> WorkspaceFiles,
    bool HasEditOperation,
    long? TotalDurationMs,
    bool HasActiveStep,
    bool HasError,
    bool IsSingleReasoningOnly,
    ChatPluginPanelEntry? PluginPanel = null
) : ChatTimelineItem(ItemId);

/// <summary>
///     助手 Markdown 块及其前后相邻块角色；复制文本据此在相邻列表项之间使用单换行。
/// </summary>
internal sealed record AssistantMarkdownTimelineItem
(
    string ItemId,
    long TurnSeq,
    MarkdownBlockRow Row,
    MarkdownBlockRole Role,
    MarkdownBlockRole? PrevRole,
    MarkdownBlockRole? NextRole,
    long SnapshotRevision
) : ChatTimelineItem(ItemId);

/// <summary>
///     将 <see cref="ChatSnapshot" /> 投影为 RecyclerView 时间线列表项（UI-S2 / A1）：
///     连续工具调用聚合、已完成 Turn 的 Footer、流式 Live 指示行，以及待处理审批 / 问答卡片。
///     本类只做纯托管投影，不触碰 Android 视图与资源。
/// </summary>
internal static class ChatTimelineProjector
{
    /// <summary>摘要文本的固定展示顺序，保证同一分组在不同帧之间文案稳定。</summary>
    private static readonly ToolCategory[] SummaryOrder =
    [
        ToolCategory.Read,
        ToolCategory.Search,
        ToolCategory.Edit,
        ToolCategory.Command,
        ToolCategory.Other
    ];

    /// <summary>
    ///     执行完整投影。行顺序保持不变，只把同一 Turn 内连续的 <see cref="ToolCallRow" /> 替换为
    ///     <see cref="ToolGroupTimelineItem" />，并在 Turn 末尾追加 Footer、在末尾追加 Live 指示行。
    ///     审批 / 问答卡由固定 RequestSlot 呈现，不进入时间线。
    /// </summary>
    /// <param name="snapshot">待投影的聊天快照。</param>
    /// <param name="tryRenderToolCard">
    ///     可选工具富卡片渲染委托：入参为工具名与输出摘要，返回非空时在对应工具分组后追加
    ///     <see cref="PluginToolCardTimelineItem" />。默认 <c>null</c> 保持既有投影行为不变。
    /// </param>
    /// <param name="tryResolveToolPlugin">
    ///     可选插件面板入口解析委托：入参为工具名，返回组内首个命中的非空
    ///     <see cref="ChatPluginPanelEntry" /> 填入工具组。默认 <c>null</c> 表示不提供入口。
    /// </param>
    public static IReadOnlyList<ChatTimelineItem> Project
    (
        ChatSnapshot snapshot,
        Func<string, string?, ChatPluginToolCardData?>? tryRenderToolCard = null,
        Func<string, ChatPluginPanelEntry?>? tryResolveToolPlugin = null
    )
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var rows = snapshot.Rows;
        var items = new List<ChatTimelineItem>(rows.Count + 2);
        var runningPhase = snapshot.Phase is RunPhase.Starting
                                          or RunPhase.Streaming
                                          or RunPhase.WaitingApproval
                                          or RunPhase.WaitingQuestion;

        // 处于运行中时，最后一个包含助手输出的 Turn 仍可能继续追加内容，因此不能提前结算 Footer。
        long? lastContentTurnSeq = null;
        foreach (var row in rows)
            if (HasAssistantOutput(row))
                lastContentTurnSeq = row.TurnSeq;

        // 按行顺序切分连续的 Turn 块（快照行本身按 TurnSeq 单调排列）。
        var index = 0;
        while (index < rows.Count)
        {
            var turnSeq = rows[index].TurnSeq;
            var turnEnd = index;
            while (turnEnd < rows.Count && rows[turnEnd].TurnSeq == turnSeq) turnEnd++;

            // 预先扫描本 Turn 的 Markdown 块：只有真正相邻的块才互相填充前后角色，
            // 中间夹着工具 / 命令 / 其它行时视为不连续，避免复制拼接过早合并。
            var markdownContexts = BuildMarkdownContexts(rows, index, turnEnd);

            var hasAssistantOutput = false;
            var copyBlocks = new List<(string Text, MarkdownBlockRole Role, MarkdownBlockRole? PrevRole)>();
            var processSegmentIndex = 0;
            var cursor = index;
            while (cursor < turnEnd)
            {
                var row = rows[cursor];

                if (row is ReasoningBlockRow or ToolCallRow or CommandRow)
                {
                    var steps = new List<ProcessStep>();
                    while (cursor < turnEnd)
                    {
                        // 空 Markdown 块不构成分隔，直接跳过；非空块把过程段截断。
                        if (rows[cursor] is MarkdownBlockRow empty
                         && string.IsNullOrWhiteSpace(empty.Markdown))
                        {
                            cursor++;
                            continue;
                        }

                        if (rows[cursor] is not (ReasoningBlockRow or ToolCallRow or CommandRow)) break;

                        steps.Add(BuildProcessStep(rows[cursor]));
                        cursor++;
                    }

                    if (steps.Count == 0) continue;

                    hasAssistantOutput = true;
                    items.Add(BuildProcess(turnSeq, processSegmentIndex++, steps, tryResolveToolPlugin));

                    // 成功完成的插件工具仍在过程卡之后立即追加富卡片；失败 / 未完成没有稳定结果。
                    if (tryRenderToolCard is not null)
                        foreach (var toolStep in steps.OfType<ToolProcessStep>())
                        {
                            var tool = toolStep.Row;
                            if (tool.Phase != ToolPhase.Completed || tool.IsError) continue;

                            var card = tryRenderToolCard(tool.ToolName, tool.OutputSummary);
                            if (card is not null)
                                items.Add
                                    (
                                     new PluginToolCardTimelineItem
                                         (
                                          $"plugincard:{turnSeq}:{tool.CallId}",
                                          turnSeq,
                                          tool.CallId,
                                          card
                                         )
                                    );
                        }

                    continue;
                }

                if (row is MarkdownBlockRow markdown)
                {
                    if (string.IsNullOrWhiteSpace(markdown.Markdown))
                    {
                        cursor++;
                        continue;
                    }

                    hasAssistantOutput = true;
                    var context = markdownContexts.TryGetValue(markdown.ItemId, out var known)
                                      ? known
                                      : new MarkdownBlockContext(ResolveMarkdownRole(markdown), null, null);
                    copyBlocks.Add((markdown.Markdown.Trim(), context.Role, context.PrevRole));
                    items.Add
                        (
                         new AssistantMarkdownTimelineItem
                             (
                              markdown.ItemId,
                              turnSeq,
                              markdown,
                              context.Role,
                              context.PrevRole,
                              context.NextRole,
                              snapshot.Revision
                             )
                        );
                    cursor++;
                    continue;
                }

                items.Add(new ChatRowTimelineItem(row, snapshot.Revision));
                cursor++;
            }

            var isUnfinishedCurrentTurn = runningPhase && lastContentTurnSeq == turnSeq;
            if (hasAssistantOutput && !isUnfinishedCurrentTurn)
            {
                var durationMs = ResolveTurnDuration(snapshot, turnSeq);
                var copyText = BuildCopyText(copyBlocks);
                if (durationMs is not null || copyText.Length > 0)
                    items.Add
                        (
                         new ReplyFooterTimelineItem
                             (
                              $"footer:{turnSeq}",
                              turnSeq,
                              durationMs,
                              copyText
                             )
                        );
            }

            index = turnEnd;
        }

        // 流式 Live 指示行紧随已渲染内容；末尾过程卡仍在运行时不再重复提示。
        // 插件富卡片可能排在某条已完成工具之后，因此跳过它们再判断“末尾过程卡”。
        if (snapshot.Phase is RunPhase.Starting or RunPhase.Streaming)
        {
            var hasActiveProcessTail = false;
            for (var i = items.Count - 1; i >= 0; i--)
            {
                if (items[i] is PluginToolCardTimelineItem) continue;
                hasActiveProcessTail = items[i] is ProcessTimelineItem { HasActiveStep: true };
                break;
            }

            if (!hasActiveProcessTail)
                items.Add(new LiveStatusTimelineItem("live:status", ResolveLiveStatus(snapshot)));
        }

        return items;
    }

    /// <summary>根据工具名判断其人类可读类别；规则固定且忽略大小写。</summary>
    public static ToolCategory ClassifyTool(string? toolName)
    {
        var name = toolName?.Trim() ?? string.Empty;
        if (name.Contains("read", StringComparison.OrdinalIgnoreCase)
         || name.Contains("view", StringComparison.OrdinalIgnoreCase)
         || name.Contains("cat", StringComparison.OrdinalIgnoreCase))
            return ToolCategory.Read;

        if (name.Contains("glob", StringComparison.OrdinalIgnoreCase)
         || name.Contains("grep", StringComparison.OrdinalIgnoreCase)
         || name.Contains("find", StringComparison.OrdinalIgnoreCase)
         || name.Contains("list", StringComparison.OrdinalIgnoreCase)
         || name.Contains("search", StringComparison.OrdinalIgnoreCase))
            return ToolCategory.Search;

        if (name.Contains("edit", StringComparison.OrdinalIgnoreCase)
         || name.Contains("write", StringComparison.OrdinalIgnoreCase)
         || name.Contains("patch", StringComparison.OrdinalIgnoreCase))
            return ToolCategory.Edit;

        if (string.Equals(name, "sh", StringComparison.OrdinalIgnoreCase)
         || name.Contains("bash", StringComparison.OrdinalIgnoreCase)
         || name.Contains("shell", StringComparison.OrdinalIgnoreCase)
         || name.Contains("exec", StringComparison.OrdinalIgnoreCase))
            return ToolCategory.Command;

        return ToolCategory.Other;
    }

    /// <summary>生成工具分组摘要，例如 <c>读取 3 个文件 · 编辑 1 个文件 · 运行 2 条命令</c>；零计数不展示。</summary>
    public static string BuildGroupSummaryText(IReadOnlyDictionary<ToolCategory, int> counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        var parts = new List<string>(SummaryOrder.Length);
        foreach (var category in SummaryOrder)
        {
            if (!counts.TryGetValue(category, out var count) || count <= 0) continue;

            parts.Add
                (
                 category switch
                 {
                     ToolCategory.Read    => $"读取 {count} 个文件",
                     ToolCategory.Search  => $"搜索 {count} 次",
                     ToolCategory.Edit    => $"编辑 {count} 个文件",
                     ToolCategory.Command => $"运行 {count} 条命令",
                     _                    => $"执行 {count} 个工具"
                 }
                );
        }

        return string.Join(" · ", parts);
    }

    /// <summary>
    ///     汇总工具组内所有真实耗时的毫秒数；没有任何有效耗时时返回 <c>null</c>，
    ///     由界面决定隐藏耗时文本，绝不合成估算值。
    /// </summary>
    public static long? SumToolDurationsMs(IReadOnlyList<ToolCallRow> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        var total = 0L;
        var hasDuration = false;
        foreach (var tool in tools)
            if (tool.DurationMs is { } duration && duration > 0)
            {
                total += duration;
                hasDuration = true;
            }

        return hasDuration ? total : null;
    }

    /// <summary>
    ///     生成工具调用的单行人类可读摘要。参数无法解析或本身是裸 JSON 时，
    ///     退化为“运行命令 / 读取文件 / 搜索内容 / 编辑文件 / 工具名”，绝不把 <c>{...}</c> 直接展示给用户。
    /// </summary>
    public static string FormatHumanReadableToolStep(ToolCallRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var summary = ChatDisplayFormatter.FormatToolCallSummary(row.ToolName, row.ArgumentsJson);
        var candidate = summary.SummaryLine?.Trim();
        var category = ClassifyTool(row.ToolName);
        if (!string.IsNullOrWhiteSpace(candidate)
         && !IsRawJsonLike(candidate)
         && !string.Equals(candidate, row.ArgumentsJson?.Trim(), StringComparison.Ordinal))
        {
            var verb = category switch
                       {
                           ToolCategory.Read    => "读取",
                           ToolCategory.Search  => "搜索",
                           ToolCategory.Edit    => "编辑",
                           ToolCategory.Command => "运行",
                           _                    => "执行"
                       };
            // 命令摘要本身已带 "$ " 提示符，中文动词后不再保留，避免出现“运行 $ ls”这类重复符号。
            if (category == ToolCategory.Command && candidate.StartsWith("$ ", StringComparison.Ordinal))
                candidate = candidate[2..].TrimStart();
            if (candidate.StartsWith(verb, StringComparison.Ordinal)) return candidate;
            return $"{verb} {candidate}";
        }

        return category switch
               {
                   ToolCategory.Read    => "读取文件",
                   ToolCategory.Search  => "搜索内容",
                   ToolCategory.Edit    => "编辑文件",
                   ToolCategory.Command => "运行命令",
                   _                    => string.IsNullOrWhiteSpace(row.ToolName) ? "执行工具" : row.ToolName.Trim()
               };
    }

    /// <summary>
    ///     生成展开详情使用的轻量键值参数文本（每行 <c>key: value</c>）。
    ///     若只有一个字段且该值已出现在标题 / 摘要中（例如单一路径、命令或 pattern），
    ///     则返回空字符串以省略参数框，避免重复展示裸 JSON。
    /// </summary>
    public static string FormatBeautifiedToolArguments(ToolCallRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (string.IsNullOrWhiteSpace(row.ArgumentsJson)) return string.Empty;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(row.ArgumentsJson);
        }
        catch (JsonException)
        {
            // 非 JSON（历史截断或宽松文本）没有可读的键值结构，交给输出区展示，不再伪装成 JSON。
            return string.Empty;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return string.Empty;

            var properties = root.EnumerateObject().ToList();
            if (properties.Count == 0) return string.Empty;

            var summary = ChatDisplayFormatter.FormatToolCallSummary(row.ToolName, row.ArgumentsJson);
            if (properties.Count == 1
             && IsArgumentAlreadyInSummary(properties[0], summary.HeaderLabel, summary.SummaryLine))
                return string.Empty;

            var builder = new StringBuilder(properties.Count * 24);
            foreach (var property in properties)
            {
                if (builder.Length > 0) builder.Append('\n');
                builder.Append(property.Name);
                builder.Append(": ");
                builder.Append(FormatArgumentValue(property.Value));
            }

            return builder.ToString();
        }
    }

    /// <summary>按行截断文本（默认 12 行），超出部分以单独一行省略号标记。</summary>
    public static string TruncateLines(string text, int maxLines = 12)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLines);

        if (string.IsNullOrEmpty(text)) return string.Empty;

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                             .Replace('\r', '\n');
        var lines = normalized.Split('\n');
        if (lines.Length <= maxLines) return normalized;

        var builder = new StringBuilder();
        for (var i = 0; i < maxLines; i++)
        {
            if (i > 0) builder.Append('\n');
            builder.Append(lines[i]);
        }

        builder.Append("\n…");
        return builder.ToString();
    }

    private static ProcessStep BuildProcessStep(ChatRow row)
    {
        return row switch
               {
                   ReasoningBlockRow reasoning => new ReasoningProcessStep
                       (
                        reasoning.ItemId,
                        reasoning,
                        ChatDisplayFormatter.ExtractReasoningPreview(reasoning.Text),
                        reasoning.DurationMs,
                        !reasoning.IsSettled
                       ),
                   ToolCallRow tool => new ToolProcessStep
                       (
                        string.IsNullOrWhiteSpace(tool.CallId) ? tool.ItemId : tool.CallId,
                        tool,
                        ClassifyTool(tool.ToolName),
                        FormatHumanReadableToolStep(tool),
                        tool.Phase is ToolPhase.Pending or ToolPhase.Running
                       ),
                   CommandRow command => new CommandProcessStep
                       (
                        command.ItemId,
                        command,
                        FormatCommandStepSummary(command),
                        command.Succeeded is null
                       ),
                   _ => throw new ArgumentOutOfRangeException(nameof(row), row, "非过程行")
               };
    }

    private static ProcessTimelineItem BuildProcess
    (
        long turnSeq,
        int segmentIndex,
        List<ProcessStep> steps,
        Func<string, ChatPluginPanelEntry?>? tryResolveToolPlugin
    )
    {
        var workspaceFiles = new List<string>();
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        var hasEditOperation = false;
        var hasActiveStep = false;
        var hasError = false;
        var totalDurationMs = 0L;
        var hasDuration = false;
        ChatPluginPanelEntry? pluginPanel = null;

        foreach (var step in steps)
            switch (step)
            {
                case ReasoningProcessStep reasoning:
                    hasActiveStep |= reasoning.IsActive;
                    if (reasoning.DurationMs is { } reasoningDuration && reasoningDuration >= 0)
                    {
                        totalDurationMs += reasoningDuration;
                        hasDuration = true;
                    }

                    break;
                case ToolProcessStep tool:
                    hasActiveStep |= tool.IsActive;
                    hasError |= tool.IsError;
                    hasEditOperation |= tool.Category == ToolCategory.Edit;
                    if (tool.DurationMs is { } toolDuration && toolDuration >= 0)
                    {
                        totalDurationMs += toolDuration;
                        hasDuration = true;
                    }

                    if (WorkspacePathExtractor.TryExtractWorkspaceFilePath(tool.Row.ArgumentsJson) is { } path
                     && seenFiles.Add(path))
                        workspaceFiles.Add(path);

                    if (pluginPanel is null && tryResolveToolPlugin is not null)
                        pluginPanel = tryResolveToolPlugin(tool.Row.ToolName);
                    break;
                case CommandProcessStep command:
                    hasActiveStep |= command.IsActive;
                    hasError |= command.IsError;
                    break;
            }

        return new ProcessTimelineItem
            (
             $"proc:{turnSeq}:{segmentIndex}",
             turnSeq,
             steps,
             workspaceFiles,
             hasEditOperation,
             hasDuration ? totalDurationMs : null,
             hasActiveStep,
             hasError,
             steps.Count == 1 && steps[0] is ReasoningProcessStep,
             pluginPanel
            );
    }

    /// <summary>
    ///     解析单个 Turn 内所有可见 Markdown 块的角色与前后邻接关系。
    ///     空 Markdown 块不参与、也不打断邻接；过程行 / 其它行会切断上下文。
    /// </summary>
    private static Dictionary<string, MarkdownBlockContext> BuildMarkdownContexts
    (
        IReadOnlyList<ChatRow> rows,
        int start,
        int end
    )
    {
        var contexts = new Dictionary<string, MarkdownBlockContext>(StringComparer.Ordinal);
        MarkdownBlockRow? previous = null;
        for (var index = start; index < end; index++)
        {
            if (rows[index] is not MarkdownBlockRow markdown)
            {
                // 过程卡或其它行把 Markdown 上下文切断。
                previous = null;
                continue;
            }

            if (string.IsNullOrWhiteSpace(markdown.Markdown)) continue;

            var role = ResolveMarkdownRole(markdown);
            if (previous is not null)
            {
                var previousContext = contexts[previous.ItemId];
                contexts[previous.ItemId] = previousContext with { NextRole = role };
            }

            contexts[markdown.ItemId] = new MarkdownBlockContext
                (
                 role,
                 previous is null ? null : contexts[previous.ItemId].Role,
                 null
                );
            previous = markdown;
        }

        return contexts;
    }

    /// <summary>按 <see cref="ProcessStep" /> 统计工具分类计数，供统一的过程汇总文案使用。</summary>
    public static ProcessToolCounts BuildToolCounts(IReadOnlyList<ProcessStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        int read = 0, search = 0, edit = 0, command = 0, other = 0;
        foreach (var step in steps)
        {
            if (step is not ToolProcessStep tool) continue;

            switch (tool.Category)
            {
                case ToolCategory.Read:
                    read++;
                    break;
                case ToolCategory.Search:
                    search++;
                    break;
                case ToolCategory.Edit:
                    edit++;
                    break;
                case ToolCategory.Command:
                    command++;
                    break;
                default:
                    other++;
                    break;
            }
        }

        return new ProcessToolCounts(read, search, edit, command, other);
    }

    /// <summary>统计过程段内仍在运行 / 未完成的步骤数。</summary>
    public static int CountActiveSteps(IReadOnlyList<ProcessStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var count = 0;
        foreach (var step in steps)
            if (IsStepActive(step))
                count++;
        return count;
    }

    /// <summary>统计过程段内失败的步骤数。</summary>
    public static int CountErrorSteps(IReadOnlyList<ProcessStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        var count = 0;
        foreach (var step in steps)
            if (IsStepError(step))
                count++;
        return count;
    }

    /// <summary>
    ///     生成运行中过程卡的活跃步骤摘要，例如 <c>运行 bash · 检查唤醒锁</c>。
    ///     优先取最后一个活跃步骤；没有活跃步骤时取最后一个步骤，供完成态回退展示。
    /// </summary>
    public static string BuildActiveStepSummary(IReadOnlyList<ProcessStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        if (steps.Count == 0) return string.Empty;

        ProcessStep? target = null;
        foreach (var step in steps)
            if (IsStepActive(step))
                target = step;
        target ??= steps[^1];

        return target switch
               {
                   ReasoningProcessStep reasoning => string.IsNullOrWhiteSpace(reasoning.Preview)
                                                         ? "思考"
                                                         : "思考 · " + reasoning.Preview,
                   ToolProcessStep tool => BuildToolActiveSummary(tool),
                   CommandProcessStep command => "执行 " + command.Summary.TrimStart('$', ' '),
                   _ => string.Empty
               };
    }

    /// <summary>
    ///     生成过程卡折叠态预览：关键思考首句 + 代表性命令 / 工具动作，
    ///     例如 <c>💭 分析唤醒锁与后台耗电 · &gt;_ dumpsys batterystats</c>。
    /// </summary>
    public static string BuildProcessPreview(IReadOnlyList<ProcessStep> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);

        string? reasoningPreview = null;
        string? actionPreview = null;
        foreach (var step in steps)
        {
            if (step is ReasoningProcessStep reasoning && reasoningPreview is null)
                reasoningPreview = reasoning.Preview;

            if (step is not ToolProcessStep tool) continue;

            var summaryLine = ChatDisplayFormatter.FormatToolCallSummary
                (tool.Row.ToolName, tool.Row.ArgumentsJson).SummaryLine;
            if (tool.Category == ToolCategory.Command)
            {
                // 命令类工具最能代表“正在做什么”，一旦出现就优先采用。
                actionPreview = summaryLine;
                break;
            }

            actionPreview ??= summaryLine;
        }

        if (actionPreview is null)
            foreach (var step in steps)
                if (step is CommandProcessStep command)
                {
                    actionPreview = command.Summary;
                    break;
                }

        return ChatDisplayFormatter.FormatProcessPreview(reasoningPreview, actionPreview);
    }

    private static string BuildToolActiveSummary(ToolProcessStep tool)
    {
        var summary = ChatDisplayFormatter.FormatToolCallSummary(tool.Row.ToolName, tool.Row.ArgumentsJson);
        var verb = tool.Category switch
                   {
                       ToolCategory.Read    => "读取",
                       ToolCategory.Search  => "搜索",
                       ToolCategory.Edit    => "编辑",
                       ToolCategory.Command => "运行",
                       _                    => "执行"
                   };
        return $"{verb} {summary.HeaderLabel}";
    }

    private static bool IsStepActive(ProcessStep step)
    {
        return step switch
               {
                   ReasoningProcessStep reasoning => reasoning.IsActive,
                   ToolProcessStep tool           => tool.IsActive,
                   CommandProcessStep command     => command.IsActive,
                   _                              => false
               };
    }

    private static bool IsStepError(ProcessStep step)
    {
        return step switch
               {
                   ToolProcessStep tool       => tool.IsError,
                   CommandProcessStep command => command.IsError,
                   _                          => false
               };
    }

    internal static MarkdownBlockRole ResolveMarkdownRole(MarkdownBlockRow row)
    {
        var text = row.Markdown.TrimStart();
        if (text.StartsWith("```", StringComparison.Ordinal)
         || text.StartsWith("~~~", StringComparison.Ordinal))
            return MarkdownBlockRole.CodeBlock;
        if (text.StartsWith('|')) return MarkdownBlockRole.Table;

        // 围栏代码 / 表格优先于列表深度判断，避免列表内代码块被误判为列表项。
        if (row.ListDepth > 0) return MarkdownBlockRole.ListItem;
        if (text.StartsWith('#')) return MarkdownBlockRole.Heading;
        if (text.StartsWith('>')) return MarkdownBlockRole.Quote;
        if (text is "---" or "***" or "___") return MarkdownBlockRole.ThematicBreak;

        return MarkdownBlockRole.Paragraph;
    }

    /// <summary>解析 ATX 标题层级；非标题返回 0。供 UI 按 H1–H4 应用不同的段前 / 段后间距。</summary>
    public static int ResolveHeadingLevel(MarkdownBlockRow row)
    {
        ArgumentNullException.ThrowIfNull(row);

        var text = row.Markdown.TrimStart();
        var level = 0;
        while (level < text.Length && level < 6 && text[level] == '#') level++;
        return level;
    }

    private static string BuildCopyText
        (List<(string Text, MarkdownBlockRole Role, MarkdownBlockRole? PrevRole)> blocks)
    {
        if (blocks.Count == 0) return string.Empty;

        var builder = new StringBuilder();
        for (var i = 0; i < blocks.Count; i++)
        {
            if (i > 0)
            {
                // 只有真正相邻的两个列表项才用单换行；被过程卡隔断的列表仍用空行分段。
                var separator = blocks[i].Role == MarkdownBlockRole.ListItem
                             && blocks[i].PrevRole == MarkdownBlockRole.ListItem
                                    ? "\n"
                                    : "\n\n";
                builder.Append(separator);
            }

            builder.Append(blocks[i].Text);
        }

        return builder.ToString();
    }

    private static string FormatCommandStepSummary(CommandRow command)
    {
        var text = string.IsNullOrWhiteSpace(command.Args)
                       ? command.Name
                       : $"{command.Name} {command.Args}";
        return text.StartsWith("$ ", StringComparison.Ordinal) ? text : "$ " + text;
    }

    private static ToolGroupTimelineItem BuildToolGroup
    (
        long turnSeq,
        List<ToolCallRow> tools,
        Func<string, ChatPluginPanelEntry?>? tryResolveToolPlugin
    )
    {
        var counts = new Dictionary<ToolCategory, int>
        {
            [ToolCategory.Read] = 0,
            [ToolCategory.Search] = 0,
            [ToolCategory.Edit] = 0,
            [ToolCategory.Command] = 0,
            [ToolCategory.Other] = 0
        };
        var workspaceFiles = new List<string>();
        var seenFiles = new HashSet<string>(StringComparer.Ordinal);
        var hasActive = false;
        var hasError = false;

        foreach (var tool in tools)
        {
            var category = ClassifyTool(tool.ToolName);
            counts[category]++;

            hasActive |= tool.Phase is ToolPhase.Pending or ToolPhase.Running;
            hasError |= tool.Phase is ToolPhase.Error || tool.IsError;

            if (WorkspacePathExtractor.TryExtractWorkspaceFilePath(tool.ArgumentsJson) is { } path
             && seenFiles.Add(path))
                workspaceFiles.Add(path);
        }

        // 组内按工具顺序查找首个可解析的插件面板入口；未提供解析委托时保持 null。
        ChatPluginPanelEntry? pluginPanel = null;
        if (tryResolveToolPlugin is not null)
            foreach (var tool in tools)
            {
                pluginPanel = tryResolveToolPlugin(tool.ToolName);
                if (pluginPanel is not null) break;
            }

        var firstTool = tools[0];
        var firstId = string.IsNullOrWhiteSpace(firstTool.CallId) ? firstTool.ItemId : firstTool.CallId;
        return new ToolGroupTimelineItem
            (
             $"toolgrp:{turnSeq}:{firstId}",
             turnSeq,
             tools,
             counts,
             hasActive,
             hasError,
             workspaceFiles,
             counts[ToolCategory.Edit] > 0,
             pluginPanel
            );
    }

    private static LiveStatusKind ResolveLiveStatus(ChatSnapshot snapshot)
    {
        var hasActiveTool = false;
        var hasUnsettledReasoning = false;
        foreach (var row in snapshot.Rows)
            if (row is ToolCallRow { Phase: ToolPhase.Pending or ToolPhase.Running })
                hasActiveTool = true;
            else if (row is ReasoningBlockRow { IsSettled: false }) hasUnsettledReasoning = true;

        if (hasActiveTool) return LiveStatusKind.Executing;

        return hasUnsettledReasoning || snapshot.Phase == RunPhase.Starting
                   ? LiveStatusKind.Thinking
                   : LiveStatusKind.Executing;
    }

    private static long? ResolveTurnDuration(ChatSnapshot snapshot, long turnSeq)
    {
        if (snapshot.TurnDurationsMs is { } durations
         && durations.TryGetValue(turnSeq, out var durationMs)
         && durationMs >= 0)
            return durationMs;

        return null;
    }

    private static bool HasAssistantOutput(ChatRow row)
    {
        return row is MarkdownBlockRow or ReasoningBlockRow or ToolCallRow or CommandRow;
    }

    private static bool IsRawJsonLike(string value)
    {
        var trimmed = value.TrimStart();
        return trimmed.StartsWith('{') || trimmed.StartsWith('[');
    }

    /// <summary>判断单字段参数是否已经由标题 / 摘要表达，避免展开后重复打印裸 JSON。</summary>
    private static bool IsArgumentAlreadyInSummary(JsonProperty property, string? header, string? summaryLine)
    {
        var value = FormatArgumentValue(property.Value);
        if (string.IsNullOrWhiteSpace(value)) return true;
        if (value.Contains('\n')) return false;
        if (ContainsToken(header, value) || ContainsToken(summaryLine, value)) return true;

        var tail = ExtractValueTail(value);
        return tail.Length >= 2
            && (ContainsToken(header, tail) || ContainsToken(summaryLine, tail));
    }

    private static bool ContainsToken(string? haystack, string needle)
    {
        return !string.IsNullOrWhiteSpace(haystack)
            && haystack.Contains(needle, StringComparison.Ordinal);
    }

    private static string ExtractValueTail(string value)
    {
        var normalized = value.Replace('\\', '/').Trim().TrimEnd('/');
        var index = normalized.LastIndexOf('/');
        return index >= 0 && index + 1 < normalized.Length ? normalized[(index + 1)..] : normalized;
    }

    private static string FormatArgumentValue(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                return text.Replace("\r", string.Empty, StringComparison.Ordinal)
                           .Replace("\n", "\\n", StringComparison.Ordinal)
                           .Trim();
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                return value.GetRawText();
            default:
                return CollapseWhitespace(value.GetRawText());
        }
    }

    private static string CollapseWhitespace(string raw)
    {
        var builder = new StringBuilder(raw.Length);
        var pendingSpace = false;
        foreach (var ch in raw)
        {
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }
}
