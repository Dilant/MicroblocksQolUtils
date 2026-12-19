using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private void RenderProfilerContent(OverlayLayout layout, MaterialPalette palette) {
        float alpha = ease * contentEase;
        RenderContentHeading("Profiler", "speed", layout, palette, alpha);
        ManagedSamplingStage stage = ManagedCpuSampler.Stage;
        ManagedProfileReport? report = ManagedCpuSampler.LatestReport;
        string status = stage switch {
            ManagedSamplingStage.WarmingUp => "准备返回游戏…",
            ManagedSamplingStage.Sampling => $"采样中 · 剩余 {ManagedCpuSampler.RemainingSeconds:0.0} 秒",
            ManagedSamplingStage.Analyzing => "正在解析托管调用栈…",
            ManagedSamplingStage.Complete => "报告已生成",
            ManagedSamplingStage.Failed => "采样失败",
            _ => report is null ? "尚未采样" : "上次报告"
        };
        MaterialUiKit.Text(status, new Vector2(layout.Rows.Right, layout.ContentHeader.Y + 8f),
            new Vector2(1f, 0f), MaterialTextRole.Caption,
            stage == ManagedSamplingStage.Failed ? Color.OrangeRed : palette.Primary,
            alpha, scaleOverride: 0.29f);

        MaterialRect summary = ProfilerSummaryRect(layout);
        MaterialUi.RoundedRect(summary.X, summary.Y, summary.Width, summary.Height, 25f,
            palette.SurfaceHigh * (0.82f * alpha));
        MaterialUi.RoundedOutline(summary.X, summary.Y, summary.Width, summary.Height, 25f, 1f,
            palette.Outline * (0.42f * alpha));

        string headline;
        string? detail = null;
        if (stage == ManagedSamplingStage.Failed) {
            headline = "无法启动 .NET 采样器";
            detail = Trim(ManagedCpuSampler.Failure, 96);
        } else if (stage is ManagedSamplingStage.WarmingUp or ManagedSamplingStage.Sampling) {
            headline = "正在记录主线程 Update / Render 调用栈";
        } else if (stage == ManagedSamplingStage.Analyzing) {
            headline = "采样完成，正在生成报告";
        } else if (report is not null) {
            headline = $"{report.DurationSeconds:0} 秒 · {report.StackSamples} 个主循环样本 · 最慢帧 {report.MaximumFrameMilliseconds:0.0} ms";
            detail = $"平均帧 {report.AverageFrameMilliseconds:0.0} ms · Update 峰值 {report.MaximumUpdateMilliseconds:0.0} ms · Render 峰值 {report.MaximumRenderMilliseconds:0.0} ms";
        } else {
            headline = "尚未生成报告";
        }
        MaterialRect startButtonBounds = ProfilerStartRect(layout);
        float summaryTextWidth = Math.Max(0f, startButtonBounds.X - summary.X - 48f);
        string visibleHeadline = MaterialTextUtil.Ellipsize(
            headline, summaryTextWidth, 0.34f, UiFontWeight.Bold);
        MaterialUiKit.Text(visibleHeadline, new Vector2(summary.X + 24f, summary.Y + 24f), Vector2.Zero,
            MaterialTextRole.Label, palette.OnSurface, alpha, scaleOverride: 0.34f);
        if (detail is not null) {
            string visibleDetail = MaterialTextUtil.Ellipsize(detail, summaryTextWidth, 0.27f);
            MaterialUiKit.Text(visibleDetail, new Vector2(summary.X + 24f, summary.Y + 62f), Vector2.Zero,
                MaterialTextRole.Caption, palette.OnSurfaceVariant, alpha, scaleOverride: 0.27f);
        }

        MaterialRect button = ProfilerStartRect(layout);
        bool busy = ManagedCpuSampler.IsBusy;
        float buttonEmphasis = motion.Emphasis("settings.profiler.start");
        MaterialUi.RoundedRect(button.X, button.Y, button.Width, button.Height, 18f,
            (busy ? palette.Outline : palette.Primary)
                * (alpha * (busy ? 0.26f : MathHelper.Lerp(0.88f, 1f, buttonEmphasis))));
        motion.RenderStateLayer("settings.profiler.start", button, 18f, palette.OnPrimary, alpha);
        MaterialUiKit.Text(busy ? "正在采样" : "开始 10 秒采样", button.Center,
            new Vector2(0.5f), MaterialTextRole.Label,
            busy ? palette.OnSurfaceVariant : palette.OnPrimary, alpha, scaleOverride: 0.29f);

        if (busy) {
            float progress = ManagedCpuSampler.Progress;
            MaterialUi.RoundedRect(summary.X + 24f, summary.Bottom - 16f, summary.Width - 48f, 5f, 2.5f,
                palette.Outline * (0.32f * alpha));
            MaterialUi.RoundedRect(summary.X + 24f, summary.Bottom - 16f,
                (summary.Width - 48f) * progress, 5f, 2.5f, palette.Primary * alpha);
        }

        bool simpleMode = MicroblocksQolUtilsModule.Settings.ProfilerSimpleMode;
        MaterialRect mode = ProfilerModeRect(layout);
        MaterialUi.RoundedRect(mode.X, mode.Y, mode.Width, mode.Height, 16f,
            palette.SurfaceHigh * (0.72f * alpha));
        MaterialRect simpleRect = ProfilerSimpleModeRect(layout);
        MaterialRect professionalRect = ProfilerProfessionalModeRect(layout);
        MaterialRect selectedMode = simpleMode ? simpleRect : professionalRect;
        MaterialUi.RoundedRect(selectedMode.X, selectedMode.Y, selectedMode.Width, selectedMode.Height, 14f,
            palette.Primary * (0.88f * alpha));
        motion.RenderStateLayer("settings.profiler.simple", simpleRect, 14f,
            simpleMode ? palette.OnPrimary : palette.Primary, alpha);
        motion.RenderStateLayer("settings.profiler.professional", professionalRect, 14f,
            simpleMode ? palette.Primary : palette.OnPrimary, alpha);
        MaterialUiKit.Text("简单 · 仅 Mod", simpleRect.Center,
            new Vector2(0.5f), MaterialTextRole.Label,
            simpleMode ? palette.OnPrimary : palette.OnSurfaceVariant, alpha, scaleOverride: 0.25f);
        MaterialUiKit.Text("专业 · 全部", professionalRect.Center,
            new Vector2(0.5f), MaterialTextRole.Label,
            simpleMode ? palette.OnSurfaceVariant : palette.OnPrimary, alpha, scaleOverride: 0.25f);

        if (report is null) return;

        float traceWidth = Math.Max(0f, layout.Rows.Right - mode.Right - 32f);
        string trace = MaterialTextUtil.Ellipsize(
            $"原始 trace · {Path.GetFileName(report.TracePath)}", traceWidth, 0.22f);
        MaterialUiKit.Text(trace, new Vector2(layout.Rows.Right, mode.Y + 11f),
            new Vector2(1f, 0f), MaterialTextRole.Caption,
            palette.OnSurfaceVariant * 0.72f, alpha, scaleOverride: 0.22f);

        float gap = 16f;
        MaterialRect reportViewport = ProfilerReportViewport(layout);
        float columnWidth = (layout.Rows.Width - gap) / 2f;
        MaterialRect updateColumn = new(layout.Rows.X, reportViewport.Y, columnWidth, reportViewport.Height);
        MaterialRect renderColumn = new(updateColumn.Right + gap, reportViewport.Y, columnWidth,
            reportViewport.Height);
        RenderProfileColumnHeader(updateColumn, "UPDATE", report.UpdateCpuMilliseconds, palette, alpha);
        RenderProfileColumnHeader(renderColumn, "RENDER", report.RenderCpuMilliseconds, palette, alpha);

        MaterialRect listViewport = ProfilerListViewport(layout);
        rowViewport.Render(listViewport, () => {
            RenderProfileRows(updateColumn, listViewport, report.Update, simpleMode, palette, alpha, rowScroll.Offset);
            RenderProfileRows(renderColumn, listViewport, report.Render, simpleMode, palette, alpha, rowScroll.Offset);
        });

        float maximum = ProfilerMaxScroll(layout);
        if (maximum > 0f) RenderProfilerScrollbar(listViewport, maximum, palette, alpha);
    }

    private static void RenderProfileColumnHeader(
        MaterialRect bounds,
        string title,
        double totalMilliseconds,
        MaterialPalette palette,
        float alpha
    ) {
        MaterialUiKit.Text(title, new Vector2(bounds.X + 4f, bounds.Y + 2f), Vector2.Zero,
            MaterialTextRole.Label, palette.Primary, alpha, scaleOverride: 0.30f);
        MaterialUiKit.Text($"独占 CPU · {totalMilliseconds:0} ms",
            new Vector2(bounds.Right - 4f, bounds.Y + 4f),
            new Vector2(1f, 0f), MaterialTextRole.Caption, palette.OnSurfaceVariant,
            alpha, scaleOverride: 0.23f);
    }

    private static void RenderProfileRows(
        MaterialRect column,
        MaterialRect viewport,
        IReadOnlyList<ManagedProfileEntry> entries,
        bool simpleMode,
        MaterialPalette palette,
        float alpha,
        float scrollOffset
    ) {
        int visibleIndex = 0;
        foreach (ManagedProfileEntry entry in entries) {
            if (simpleMode && !entry.IsMod) continue;
            MaterialRect row = new(column.X,
                viewport.Y + visibleIndex * (ProfilerRowHeight + ProfilerRowGap) - scrollOffset,
                column.Width, ProfilerRowHeight);
            visibleIndex++;
            if (row.Bottom < viewport.Y || row.Y > viewport.Bottom) continue;
            MaterialUi.RoundedRect(row.X, row.Y, row.Width, row.Height, 16f,
                palette.SurfaceHigh * (0.68f * alpha));
            float bar = Math.Clamp((float)entry.Percent / 100f, 0f, 1f);
            MaterialUi.RoundedRect(row.X, row.Bottom - 4f, row.Width * bar, 4f, 2f,
                palette.Primary * (0.82f * alpha));
            string owner = entry.HookTarget is null ? entry.Owner : entry.Owner + "  ·  HOOK";
            MaterialUiKit.Text(MaterialTextUtil.Ellipsize(owner, row.Width - 88f, 0.22f),
                new Vector2(row.X + 12f, row.Y + 9f), Vector2.Zero,
                MaterialTextRole.Caption, entry.HookTarget is null ? palette.OnSurfaceVariant : Color.Orange,
                alpha, scaleOverride: 0.22f);
            MaterialUiKit.Text(MaterialTextUtil.Ellipsize(
                    entry.Method, row.Width - 24f, 0.24f, UiFontWeight.Bold),
                new Vector2(row.X + 12f, row.Y + 34f), Vector2.Zero,
                MaterialTextRole.Label, palette.OnSurface, alpha, scaleOverride: 0.24f);
            MaterialUiKit.Text($"{entry.Percent:0.0}%", new Vector2(row.Right - 12f, row.Y + 9f),
                new Vector2(1f, 0f), MaterialTextRole.Caption, palette.Primary,
                alpha, scaleOverride: 0.22f);
            if (entry.HookTarget is not null) {
                MaterialUiKit.Text(MaterialTextUtil.Ellipsize(
                        "→ " + entry.HookTarget, row.Width - 24f, 0.18f),
                    new Vector2(row.X + 12f, row.Bottom - 21f),
                    Vector2.Zero, MaterialTextRole.Caption, palette.OnSurfaceVariant,
                    alpha, scaleOverride: 0.18f);
            }
        }
        if (visibleIndex == 0) {
            string empty = simpleMode ? "没有捕获到 Mod 的主线程样本" : "没有捕获到该阶段的主线程样本";
            MaterialUiKit.Text(empty, new Vector2(column.X + 4f, viewport.Y + 14f),
                Vector2.Zero, MaterialTextRole.Caption, palette.OnSurfaceVariant,
                alpha, scaleOverride: 0.25f);
        }
    }

    private void RenderProfilerScrollbar(
        MaterialRect viewport,
        float maximum,
        MaterialPalette palette,
        float alpha
    ) {
        float contentHeight = viewport.Height + maximum;
        float thumbHeight = Math.Max(48f, viewport.Height * viewport.Height / contentHeight);
        float travel = viewport.Height - thumbHeight;
        float y = viewport.Y + rowScroll.Offset / maximum * travel;
        MaterialUi.RoundedRect(viewport.Right + 8f, viewport.Y, 5f, viewport.Height, 2.5f,
            palette.Outline * (0.18f * alpha));
        MaterialUi.RoundedRect(viewport.Right + 8f, y, 5f, thumbHeight, 2.5f,
            palette.Primary * (0.68f * alpha));
    }

    private static MaterialRect ProfilerSummaryRect(OverlayLayout layout) =>
        new(layout.Rows.X, layout.Rows.Y, layout.Rows.Width, 112f);

    private static MaterialRect ProfilerStartRect(OverlayLayout layout) {
        MaterialRect summary = ProfilerSummaryRect(layout);
        return new MaterialRect(summary.Right - 232f, summary.Y + 26f, 204f, 54f);
    }

    private static MaterialRect ProfilerModeRect(OverlayLayout layout) {
        MaterialRect summary = ProfilerSummaryRect(layout);
        return new MaterialRect(layout.Rows.X, summary.Bottom + 12f, 300f, 42f);
    }

    private static MaterialRect ProfilerSimpleModeRect(OverlayLayout layout) {
        MaterialRect mode = ProfilerModeRect(layout);
        return new MaterialRect(mode.X + 3f, mode.Y + 3f, mode.Width / 2f - 3f, mode.Height - 6f);
    }

    private static MaterialRect ProfilerProfessionalModeRect(OverlayLayout layout) {
        MaterialRect mode = ProfilerModeRect(layout);
        return new MaterialRect(mode.X + mode.Width / 2f, mode.Y + 3f,
            mode.Width / 2f - 3f, mode.Height - 6f);
    }

    private static MaterialRect ProfilerReportViewport(OverlayLayout layout) {
        MaterialRect mode = ProfilerModeRect(layout);
        float top = mode.Bottom + 12f;
        return new MaterialRect(layout.Rows.X, top, layout.Rows.Width,
            Math.Max(0f, layout.Rows.Bottom - top));
    }

    private static MaterialRect ProfilerListViewport(OverlayLayout layout) {
        MaterialRect report = ProfilerReportViewport(layout);
        float availableHeight = Math.Max(0f, report.Height - 34f);
        float rowStride = ProfilerRowHeight + ProfilerRowGap;
        int visibleRows = Math.Max(1, (int)MathF.Floor(
            (availableHeight + ProfilerRowGap) / rowStride));
        float height = Math.Min(availableHeight,
            visibleRows * ProfilerRowHeight + Math.Max(0, visibleRows - 1) * ProfilerRowGap);
        return new MaterialRect(report.X, report.Y + 34f, report.Width, height);
    }

    private float ProfilerMaxScroll(OverlayLayout layout) {
        ManagedProfileReport? report = ManagedCpuSampler.LatestReport;
        if (report is null) return 0f;
        bool simpleMode = MicroblocksQolUtilsModule.Settings.ProfilerSimpleMode;
        int updateCount = simpleMode ? report.Update.Count(entry => entry.IsMod) : report.Update.Count;
        int renderCount = simpleMode ? report.Render.Count(entry => entry.IsMod) : report.Render.Count;
        int count = Math.Max(updateCount, renderCount);
        float contentHeight = count == 0
            ? 0f
            : count * ProfilerRowHeight + (count - 1) * ProfilerRowGap;
        return Math.Max(0f, contentHeight - ProfilerListViewport(layout).Height);
    }

    private void SetProfilerSimpleMode(bool simple) {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        if (settings.ProfilerSimpleMode == simple) return;
        settings.ProfilerSimpleMode = simple;
        rowScroll.Reset();
        contentEase = 0f;
        Audio.Play("event:/ui/main/rollover_down");
    }
}
