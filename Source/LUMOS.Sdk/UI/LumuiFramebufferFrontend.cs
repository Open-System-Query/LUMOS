using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using LUMOS.UI;

namespace LUMOS.Sdk;

public sealed record QuickActionDescriptor(
    String Id,
    String Label,
    String Category,
    Int32 Glyph,
    String? SettingsRoute = null);

public sealed record StoredTimelineEvent(
    String Id,
    String Section,
    String AppId,
    String AppName,
    String TimeLabel,
    String Title,
    String Body,
    Boolean IsUnread);

public readonly record struct LumuiAppBarItem(
    Int32 Glyph,
    String Label,
    LiteAction Action,
    Int32 Param = 0,
    String? StrParam = null,
    Boolean IsAccent = false,
    Boolean IsDanger = false,
    Boolean IsDisabled = false);

public sealed record LumuiConfirmDialog(
    String Title,
    String Message,
    String ConfirmLabel,
    Int32 ConfirmGlyph,
    Boolean IsDanger,
    LiteAction ConfirmAction,
    Int32 ConfirmParam = 0,
    String? ConfirmStrParam = null);

public sealed record LumosAlarmItem(
    String Id,
    Int32 Hour,
    Int32 Minute,
    String Label,
    Boolean Enabled);

public readonly record struct LumuiTopCircleButton(
    Int32 Glyph,
    LiteAction Action,
    Int32 Param = 0,
    String? StrParam = null);

/// <summary>
/// Unified LUMUI chrome &amp; component kit built directly on LUMOS.UI.LumuiDesignTokens.
/// Enforces consistent fonts, spacing, margins, weights, Font Awesome 7 iconography,
/// aligned top-right action buttons, bottom Application Bars (+ ... slide-up overflow menus),
/// long-press context menus, and confirmation sheets — adapting automatically to Mosaic and Aura.
/// </summary>
public static class LumuiChrome
{
    public static Int32 PagePad(FramebufferCanvas fb) => fb.Sc(LumuiDesignTokens.Spacing.PageMarginDp);

    public static Int32 StatusBarHeight(FramebufferCanvas fb) => fb.Sc(LumuiDesignTokens.Spacing.StatusBarHeightDp);

    public static Int32 AppBarHeight(FramebufferCanvas fb) => fb.Sc(LumuiDesignTokens.Spacing.AppBarHeightDp);

    public static Int32 TopActionRadius(FramebufferCanvas fb) => fb.Sc(LumuiDesignTokens.Spacing.CircleActionRadiusDp);

    public static Int32 TopActionCenterY(FramebufferCanvas fb, Int32 barH) => barH + fb.Sc(LumuiDesignTokens.Spacing.CircleActionCenterOffsetDp);

    /// <summary>
    /// Draws 1..N top-right circular header action buttons with IDENTICAL size, Y alignment,
    /// right margin, stroke weight, and spacing across EVERY screen in LUMOS OS.
    /// Buttons are ordered right-to-left (index 0 = rightmost primary button).
    /// </summary>
    public static void DrawTopActionStrip(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 barH,
        UInt32 borderCol,
        UInt32 iconCol,
        ReadOnlySpan<LumuiTopCircleButton> rightToLeftButtons,
        Int32 centerYOverride = -1,
        Int32 clipTopMinY = -1)
    {
        Boolean narrow = fb.Width < fb.Sc(240);
        Int32 pad = narrow ? fb.Sc(10) : PagePad(fb);
        Int32 cr = narrow ? fb.Sc(13) : TopActionRadius(fb);
        Int32 cy = centerYOverride >= 0 ? centerYOverride : TopActionCenterY(fb, barH);
        Int32 gap = narrow ? fb.Sc(6) : fb.Sc(LumuiDesignTokens.Spacing.CircleActionGapDp);
        Int32 iconPx = narrow ? fb.Sc(11) : fb.Sc(LumuiDesignTokens.Spacing.CircleActionIconDp);
        Int32 cx = fb.Width - pad - cr;

        for (Int32 i = 0; i < rightToLeftButtons.Length; i++)
        {
            LumuiTopCircleButton btn = rightToLeftButtons[i];
            if (btn.Glyph != 0 && btn.Action != LiteAction.None)
            {
                Boolean allowHit = clipTopMinY < 0 || (cy + cr) >= clipTopMinY;
                Int32 before = hits.Count;
                LiteUiPrimitives.DrawCircleAction(fb, hits, cx, cy, cr, borderCol, iconCol, btn.Glyph, iconPx, allowHit ? btn.Action : LiteAction.None, btn.Param, btn.StrParam);
                if (clipTopMinY >= 0 && allowHit)
                {
                    ClampRecentHits(hits, before, clipTopMinY, fb.Height);
                }

                cx -= (cr * 2) + gap;
            }
        }
    }

    /// <summary>
    /// Clamps hitboxes added since <paramref name="startIdx"/> to vertical viewport bounds
    /// [<paramref name="minY"/>, <paramref name="maxY"/>], dropping any fully scrolled off-screen.
    /// </summary>
    public static void ClampRecentHits(List<HitBox> hits, Int32 startIdx, Int32 minY, Int32 maxY)
    {
        for (Int32 i = hits.Count - 1; i >= startIdx; i--)
        {
            HitBox hb = hits[i];
            Int32 top = Math.Max(minY, hb.Y);
            Int32 bot = Math.Min(maxY, hb.Y + hb.H);
            if (bot <= top)
            {
                hits.RemoveAt(i);
            }
            else if (top != hb.Y || (bot - top) != hb.H)
            {
                hits[i] = hb with { Y = top, H = bot - top };
            }
        }
    }

    /// <summary>
    /// Draws a subtle LUMOS inset scrollbar along the right edge when page content overflows.
    /// </summary>
    public static void DrawScrollbar(FramebufferCanvas fb, LiteTheme th, Int32 clipTop, Int32 clipBot, Int32 contentHeight, Int32 scrollPx)
    {
        Int32 viewH = clipBot - clipTop;
        if (viewH <= 0 || contentHeight <= viewH)
        {
            return;
        }

        Int32 thumbH = Math.Max(fb.Sc(28), (Int32)(((Int64)viewH * viewH) / contentHeight));
        Int32 maxS = Math.Max(1, contentHeight - viewH);
        Int32 thumbY = clipTop + (Int32)(((Int64)Math.Clamp(scrollPx, 0, maxS) * (viewH - thumbH)) / maxS);
        fb.FillRect(fb.Width - fb.Sc(5), thumbY, Math.Max(2, fb.Sc(2.0f)), thumbH, th.Ink2);
    }

    /// <summary>
    /// Page top spacing &amp; minimal sub-page navigation strip.
    /// Root app screens (<see cref="LiteAction.CloseApp"/> or <see cref="LiteAction.None"/>)
    /// render no header and no close button so full vertical space belongs to app content.
    /// Sub-pages render a single compact inline back/action bar without a tall title banner.
    /// </summary>
    public static Int32 DrawPageHeader(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 barH,
        String kicker,
        String title,
        LiteAction navAction = LiteAction.CloseApp,
        Int32 navGlyph = LumuiDesignTokens.Glyphs.Close,
        Int32 navParam = 0,
        LiteAction extraAction = LiteAction.None,
        Int32 extraGlyph = 0,
        Int32 extraParam = 0,
        Int32 clipTopMinY = -1)
    {
        _ = kicker;
        _ = navGlyph;

        Boolean isRootApp = navAction == LiteAction.CloseApp || navAction == LiteAction.None;
        Boolean hasExtra = extraAction != LiteAction.None && extraGlyph != 0;
        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;

        if (isRootApp)
        {
            if (auraChrome && !String.IsNullOrWhiteSpace(title))
            {
                Int32 stripH = fb.Sc(40);
                Int32 padA = fb.Width < fb.Sc(240) ? fb.Sc(10) : PagePad(fb);
                Int32 cyA = barH + (stripH / 2);
                UInt32 barTop = th.IsDark ? FramebufferCanvas.Hex(0x2F3744) : FramebufferCanvas.Hex(0xE8EEF5);
                UInt32 barBot = th.IsDark ? FramebufferCanvas.Hex(0x1B2028) : FramebufferCanvas.Hex(0xCFD8E4);
                fb.FillVGradAlpha(0, barH, fb.Width, stripH, barTop, barBot);
                fb.FillRect(0, barH + stripH - 1, fb.Width, 1, th.Hairline);
                fb.FillRect(0, barH + stripH - fb.Sc(2), fb.Sc(42), fb.Sc(2), th.Accent);

                String sentRoot = LumuiText.Sentence(LumuiLocale.T(title));
                Int32 maxWRoot = fb.Width - (padA * 2) - (hasExtra ? fb.Sc(40) : 0);
                fb.DrawText(padA, cyA + fb.Sc(6), sentRoot, fb.Sc(16), 1, th.Ink, maxWRoot);

                if (hasExtra)
                {
                    Int32 r = fb.Sc(14);
                    Int32 cx = fb.Width - padA - r;
                    Int32 hitStart = hits.Count;
                    LiteUiPrimitives.DrawCircleAction(fb, hits, cx, cyA, r, th.Ink2, th.Ink, extraGlyph, fb.Sc(12), extraAction, extraParam);
                    if (clipTopMinY >= 0) ClampRecentHits(hits, hitStart, clipTopMinY, fb.Height);
                }

                return barH + stripH + fb.Sc(10);
            }

            if (!hasExtra)
            {
                return barH + fb.Sc(8);
            }

            Int32 stripHPlain = fb.Sc(38);
            Int32 rPlain = fb.Sc(14);
            Int32 padR = fb.Width < fb.Sc(240) ? fb.Sc(10) : PagePad(fb);
            Int32 cxPlain = fb.Width - padR - rPlain;
            Int32 cyPlain = barH + (stripHPlain / 2);
            Int32 hitStartPlain = hits.Count;
            LiteUiPrimitives.DrawCircleAction(fb, hits, cxPlain, cyPlain, rPlain, th.Ink2, th.Ink, extraGlyph, fb.Sc(12), extraAction, extraParam);
            if (clipTopMinY >= 0)
            {
                ClampRecentHits(hits, hitStartPlain, clipTopMinY, fb.Height);
            }

            return barH + stripHPlain + fb.Sc(4);
        }

        // Sub-pages / modal sheets: compact single-row inline back + title (+ optional right action).
        Boolean narrow = fb.Width < fb.Sc(240);
        Int32 pad = narrow ? fb.Sc(10) : PagePad(fb);
        Int32 fw = fb.Width - (pad * 2);
        Int32 rowH = fb.Sc(auraChrome ? 42 : 40);
        Int32 cyRow = barH + (rowH / 2);
        Int32 extraReserve = hasExtra ? fb.Sc(42) : 0;
        Int32 backIconW = fb.Sc(auraChrome ? 36 : 26);
        Int32 titleMaxW = Math.Max(fb.Sc(48), fw - backIconW - extraReserve);
        String sentTitle = LumuiText.Sentence(LumuiLocale.T(title));
        Int32 titlePx = fb.Sc(narrow ? 14.0f : 15.5f);

        if (auraChrome)
        {
            UInt32 barTop = th.IsDark ? FramebufferCanvas.Hex(0x2F3744) : FramebufferCanvas.Hex(0xE8EEF5);
            UInt32 barBot = th.IsDark ? FramebufferCanvas.Hex(0x1B2028) : FramebufferCanvas.Hex(0xCFD8E4);
            fb.FillVGradAlpha(0, barH, fb.Width, rowH, barTop, barBot);
            fb.FillRect(0, barH + rowH - 1, fb.Width, 1, th.Hairline);
            Int32 pillSz = fb.Sc(26);
            Int32 py = cyRow - (pillSz / 2);
            if (th.IsDark)
            {
                fb.FillGlossyRoundedRect(pad, py, pillSz, pillSz, fb.Sc(6), FramebufferCanvas.Rgba(68, 76, 90, 215), FramebufferCanvas.Rgba(30, 36, 44, 232), glossySheen: true);
                fb.StrokeRoundedRect(pad, py, pillSz, pillSz, fb.Sc(6), 1, FramebufferCanvas.Rgba(255, 255, 255, 76));
                fb.DrawGlyphCentered(pad + (pillSz / 2), cyRow, LumuiDesignTokens.Glyphs.ArrowLeft, fb.Sc(12.5f), 3, FramebufferCanvas.Hex(0xFFFFFF));
            }
            else
            {
                fb.FillGlossyRoundedRect(pad, py, pillSz, pillSz, fb.Sc(6), FramebufferCanvas.Rgba(250, 252, 255, 232), FramebufferCanvas.Rgba(224, 232, 242, 240), glossySheen: true);
                fb.StrokeRoundedRect(pad, py, pillSz, pillSz, fb.Sc(6), 1, th.Hairline);
                fb.DrawGlyphCentered(pad + (pillSz / 2), cyRow, LumuiDesignTokens.Glyphs.ArrowLeft, fb.Sc(12.5f), 3, th.Ink);
            }
        }

        Int32 navHitStart = hits.Count;
        if (!auraChrome)
        {
            fb.DrawGlyphCentered(pad + fb.Sc(10), cyRow, LumuiDesignTokens.Glyphs.ArrowLeft, fb.Sc(14), 3, th.Ink);
        }

        fb.DrawText(pad + backIconW, cyRow + fb.Sc(5.5f), sentTitle, titlePx, 1, th.Ink, titleMaxW);
        LiteUiPrimitives.AddHit(fb, hits, pad - fb.Sc(4), barH, backIconW + Math.Min(titleMaxW, fb.MeasureText(sentTitle, titlePx, 1) + fb.Sc(14)), rowH, navAction, navParam);

        if (hasExtra)
        {
            Int32 r = fb.Sc(14);
            Int32 ecx = fb.Width - pad - r;
            LiteUiPrimitives.DrawCircleAction(fb, hits, ecx, cyRow, r, th.Ink2, th.Ink, extraGlyph, fb.Sc(12), extraAction, extraParam);
        }

        if (clipTopMinY >= 0)
        {
            ClampRecentHits(hits, navHitStart, clipTopMinY, fb.Height);
        }

        return barH + rowH + fb.Sc(auraChrome ? 10 : 6);
    }

    /// <summary>
    /// Mosaic typographic pivot header: spacious peers, active item bold with crisp
    /// accent underline, inactive peers cleanly muted, plus optional inline right action.
    /// </summary>
    public static Int32 DrawPivotHeader(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 y,
        String[] labels,
        Int32 activeIdx,
        LiteAction action,
        Int32 clipTopMinY = -1,
        Int32 clipBotMaxY = -1,
        LiteAction rightAction = LiteAction.None,
        Int32 rightGlyph = 0,
        Int32 rightParam = 0)
    {
        Boolean narrow = fb.Width < fb.Sc(240);
        Int32 pad = narrow ? fb.Sc(10) : PagePad(fb);
        Int32 fw = fb.Width - (pad * 2);
        Boolean hasRight = rightAction != LiteAction.None && rightGlyph != 0;
        Int32 rightReserve = hasRight ? fb.Sc(38) : 0;
        Int32 availW = Math.Max(fb.Sc(80), fw - rightReserve);
        Int32 pivH = fb.Sc(LumuiDesignTokens.Spacing.PivotHeightDp);

        Int32 totalNeeded = 0;
        Int32 gap = fb.Sc(20);
        String[] locLabels = new String[labels.Length];
        for (Int32 i = 0; i < labels.Length; i++)
        {
            locLabels[i] = LumuiLocale.T(labels[i]);
            Boolean act = i == activeIdx;
            Int32 px = fb.Sc(act ? LumuiDesignTokens.Typography.PivotActiveDp : LumuiDesignTokens.Typography.PivotInactiveDp);
            totalNeeded += fb.MeasureText(locLabels[i], px, act ? 1 : 0) + gap;
        }

        Boolean compact = totalNeeded - gap > availW;
        Boolean ultraCompact = narrow;
        if (compact && !ultraCompact)
        {
            Int32 cTot = 0;
            Int32 cGap = fb.Sc(14);
            for (Int32 i = 0; i < locLabels.Length; i++)
            {
                Boolean act = i == activeIdx;
                cTot += fb.MeasureText(locLabels[i], fb.Sc(act ? 15.0f : 14.0f), act ? 1 : 0) + cGap;
            }

            if (cTot - cGap > availW) ultraCompact = true;
        }

        Int32 x = pad;
        Int32 hitStart = hits.Count;
        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;

        if (auraChrome && locLabels.Length > 0)
        {
            // Signature Aura segmented smoked-glass tab bar matching the Power Control Bar aesthetic!
            Int32 barW = availW;
            Int32 barH = fb.Sc(36);
            Int32 barY = y + ((pivH - barH) / 2);
            Int32 rad = fb.Sc(7);
            UInt32 topC = th.IsDark ? FramebufferCanvas.Hex(0x2D3542) : FramebufferCanvas.Hex(0xE8EEF5);
            UInt32 botC = th.IsDark ? FramebufferCanvas.Hex(0x191E26) : FramebufferCanvas.Hex(0xCDD7E3);
            fb.FillGlossyRoundedRect(pad, barY, barW, barH, rad, topC, botC, glossySheen: false);
            fb.StrokeRoundedRect(pad, barY, barW, barH, rad, 1, th.Hairline);

            Int32 segW = Math.Max(fb.Sc(40), barW / locLabels.Length);
            Int32 indH = fb.Sc(3);
            for (Int32 i = 0; i < locLabels.Length; i++)
            {
                Boolean act = i == activeIdx;
                Int32 sx = pad + (i * segW);
                Int32 sw = (i == locLabels.Length - 1) ? (pad + barW - sx) : segW;
                if (i > 0)
                {
                    fb.FillRect(sx, barY + fb.Sc(6), 1, barH - fb.Sc(12), th.Hairline);
                }

                if (act)
                {
                    fb.FillRect(sx + fb.Sc(6), barY + barH - indH - fb.Sc(2), Math.Max(fb.Sc(16), sw - fb.Sc(12)), indH, th.Accent);
                }

                Int32 px = fb.Sc(ultraCompact ? 11.5f : (compact ? 12.5f : 13.5f));
                Int32 style = act ? 1 : 0;
                Int32 tw = Math.Min(sw - fb.Sc(10), fb.MeasureText(locLabels[i], px, style));
                fb.DrawText(sx + ((sw - tw) / 2), barY + fb.Sc(22), locLabels[i], px, style, act ? th.Ink : th.Ink2, sw - fb.Sc(8));
                LiteUiPrimitives.AddHit(fb, hits, sx, barY, sw, barH, action, i);
            }

            if (hasRight)
            {
                Int32 r = fb.Sc(14);
                Int32 rcx = fb.Width - pad - r;
                Int32 rcy = y + (pivH / 2);
                LiteUiPrimitives.DrawCircleAction(fb, hits, rcx, rcy, r, th.Ink2, th.Ink, rightGlyph, fb.Sc(12), rightAction, rightParam);
            }

            if (clipTopMinY >= 0)
            {
                ClampRecentHits(hits, hitStart, clipTopMinY, clipBotMaxY > clipTopMinY ? clipBotMaxY : fb.Height);
            }

            return y + pivH + fb.Sc(12);
        }

        for (Int32 i = 0; i < locLabels.Length; i++)
        {
            Boolean act = i == activeIdx;
            Single dp = ultraCompact
                ? (act ? 11.2f : 10.6f)
                : (compact
                    ? (act ? 15.0f : 14.0f)
                    : (act ? LumuiDesignTokens.Typography.PivotActiveDp : LumuiDesignTokens.Typography.PivotInactiveDp));
            Int32 px = fb.Sc(dp);
            Int32 style = act ? 1 : 0;
            Int32 tw = fb.MeasureText(locLabels[i], px, style);
            Int32 itemGap = ultraCompact ? fb.Sc(8) : (compact ? fb.Sc(14) : gap);

            fb.DrawText(x, y + fb.Sc(24), locLabels[i], px, style, act ? th.Ink : th.Ink2, tw + fb.Sc(10));
            if (act)
            {
                fb.FillRect(x, y + pivH - fb.Sc(3), tw, fb.Sc(3), th.Accent);
            }

            LiteUiPrimitives.AddHit(fb, hits, x - fb.Sc(4), y, tw + fb.Sc(12), pivH, action, i);
            x += tw + itemGap;
        }

        if (hasRight)
        {
            Int32 r = fb.Sc(14);
            Int32 rcx = fb.Width - pad - r;
            Int32 rcy = y + (pivH / 2);
            LiteUiPrimitives.DrawCircleAction(fb, hits, rcx, rcy, r, th.Ink2, th.Ink, rightGlyph, fb.Sc(12), rightAction, rightParam);
        }

        if (clipTopMinY >= 0)
        {
            ClampRecentHits(hits, hitStart, clipTopMinY, clipBotMaxY > clipTopMinY ? clipBotMaxY : fb.Height);
        }

        fb.FillRect(pad, y + pivH, fw, 1, th.Hairline);
        return y + pivH + fb.Sc(14);
    }

    /// <summary>
    /// Bottom Application Bar: monochrome circular outlined action buttons with
    /// Sentence-case labels underneath.
    /// </summary>
    public static void DrawBottomAppBar(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 navH,
        ReadOnlySpan<LumuiAppBarItem> items,
        Boolean hasOverflowMenu = false,
        LiteAction overflowAction = LiteAction.AppBarToggleOverflow)
    {
        if (items.Length == 0 && !hasOverflowMenu)
        {
            return;
        }

        Int32 barH = AppBarHeight(fb);
        Int32 topY = fb.Height - navH - barH;
        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;
        if (auraChrome)
        {
            UInt32 topC = th.IsDark ? FramebufferCanvas.Hex(0x2B323E) : FramebufferCanvas.Hex(0xE2E9F2);
            UInt32 botC = th.IsDark ? FramebufferCanvas.Hex(0x151920) : FramebufferCanvas.Hex(0xC6D1DE);
            fb.FillVGradAlpha(0, topY, fb.Width, barH, topC, botC);
            fb.FillRect(0, topY, fb.Width, 1, th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 68) : FramebufferCanvas.Rgba(24, 34, 48, 52));
        }
        else
        {
            fb.FillRect(0, topY, fb.Width, barH, th.Surface);
            fb.FillRect(0, topY, fb.Width, 1, th.Hairline);
        }

        Int32 overflowW = hasOverflowMenu ? fb.Sc(46) : 0;
        Int32 count = items.Length;
        // Always center primary bottom-bar actions cleanly against the full screen width (fb.Width / 2)
        // so the far-right overflow ellipsis (...) never shifts centered buttons off-center!
        Int32 centerGuardW = Math.Max(1, fb.Width - (overflowW * 2));
        Int32 slotW = count > 0
            ? (auraChrome
                ? Math.Min(fb.Width / count, centerGuardW / count)
                : Math.Min(fb.Sc(88), centerGuardW / count))
            : 0;
        Int32 stripW = slotW * count;
        Int32 startX = (fb.Width - stripW) / 2;
        Int32 r = fb.Sc(17);
        Int32 cy = topY + fb.Sc(auraChrome ? 21 : 23);
        Int32 lblPx = fb.Sc(LumuiDesignTokens.Typography.AppBarLabelDp);

        for (Int32 i = 0; i < count; i++)
        {
            LumuiAppBarItem it = items[i];
            Int32 sx = startX + (i * slotW);
            Int32 cx = sx + (slotW / 2);

            UInt32 disabledCol = th.IsDark ? FramebufferCanvas.Hex(0x474E5C) : FramebufferCanvas.Hex(0xB4B0A4);
            UInt32 borderCol = it.IsDisabled ? disabledCol : th.Ink;
            UInt32 iconCol = it.IsDisabled ? disabledCol : (auraChrome && it.IsAccent ? th.Accent : th.Ink);
            UInt32 lblCol = it.IsDisabled ? disabledCol : (auraChrome && it.IsAccent ? th.InkAccent : th.Ink2);

            if (auraChrome)
            {
                if (i > 0)
                {
                    fb.FillRect(sx, topY + fb.Sc(10), 1, barH - fb.Sc(20), th.Hairline);
                }

                if (it.IsAccent && !it.IsDisabled)
                {
                    fb.FillRect(sx + fb.Sc(14), topY + barH - fb.Sc(3), Math.Max(fb.Sc(18), slotW - fb.Sc(28)), fb.Sc(2.5f), th.Accent);
                }

                fb.DrawGlyphCentered(cx, cy, it.Glyph, fb.Sc(16), it.IsAccent && !it.IsDisabled ? 4 : 3, iconCol);
            }
            else
            {
                fb.CircleOutline(cx, cy, r, fb.Sc(1.5f), borderCol);
                Int32 glyphStyle = it.IsAccent && !it.IsDisabled ? 4 : 3;
                fb.DrawGlyphCentered(cx, cy, it.Glyph, fb.Sc(13.5f), glyphStyle, iconCol);
            }

            String lbl = LumuiText.Sentence(LumuiLocale.T(it.Label));
            Int32 lw = fb.MeasureText(lbl, lblPx, 1);
            fb.DrawText(cx - (lw / 2), topY + barH - fb.Sc(7), lbl, lblPx, 1, lblCol, slotW - fb.Sc(6));

            if (!it.IsDisabled && it.Action != LiteAction.None)
            {
                LiteUiPrimitives.AddHit(fb, hits, sx, topY, slotW, barH, it.Action, it.Param, it.StrParam);
            }
        }

        if (hasOverflowMenu)
        {
            Int32 ox = fb.Width - overflowW;
            fb.DrawGlyphCentered(ox + (overflowW / 2), cy, LumuiDesignTokens.Glyphs.Ellipsis, fb.Sc(14), 4, th.Ink);
            LiteUiPrimitives.AddHit(fb, hits, ox, topY, overflowW, barH, overflowAction);
        }
    }

    /// <summary>
    /// Renders a declarative LUMOS.UI.LumuiAppBarSpec (primary monochrome bottom icons + slide-up ... overflow menu).
    /// </summary>
    public static void DrawAppBarFromSpec(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 navH,
        LumuiAppBarSpec spec,
        Boolean overflowOpen,
        Func<String, (LiteAction Action, Int32 Param, String? StrParam)> actionMapper,
        LiteAction overflowToggleAction = LiteAction.AppBarToggleOverflow)
    {
        Boolean hasMenu = spec.MenuItems is { Count: > 0 };
        Int32 barH = AppBarHeight(fb);
        Int32 barTopY = fb.Height - navH - barH;

        if (overflowOpen && hasMenu)
        {
            // Dim content cleanly and raise WP-style slide-up menu sheet directly above the app bar
            hits.Clear();
            fb.FillRect(0, 0, fb.Width, barTopY, FramebufferCanvas.Rgba(8, 10, 16, 150));
            LiteUiPrimitives.AddHit(fb, hits, 0, 0, fb.Width, barTopY, overflowToggleAction);

            IReadOnlyList<LumuiAppBarMenuItemSpec> menu = spec.MenuItems!;
            Int32 rowH = fb.Sc(46);
            Int32 sheetPadY = fb.Sc(8);
            Int32 sheetH = (menu.Count * rowH) + (sheetPadY * 2);
            Int32 sy = Math.Max(StatusBarHeight(fb) + fb.Sc(12), barTopY - sheetH);
            Int32 actualH = barTopY - sy;

            fb.FillRect(0, sy, fb.Width, actualH, th.Surface);
            fb.FillRect(0, sy, fb.Width, fb.Sc(2), th.Accent);

            Int32 pad = PagePad(fb);
            Int32 fw = fb.Width - (pad * 2);
            Int32 ry = sy + sheetPadY;
            UInt32 menuDisabled = th.IsDark ? FramebufferCanvas.Hex(0x474E5C) : FramebufferCanvas.Hex(0xB4B0A4);
            for (Int32 i = 0; i < menu.Count && ry + rowH <= barTopY; i++)
            {
                LumuiAppBarMenuItemSpec mi = menu[i];
                UInt32 fg = mi.Enabled ? th.Ink : menuDisabled;
                Int32 tx = pad;
                if (mi.Glyph != 0)
                {
                    fb.DrawGlyphCentered(pad + fb.Sc(12), ry + (rowH / 2), mi.Glyph, fb.Sc(14), 3, mi.Enabled ? th.Ink2 : menuDisabled);
                    tx += fb.Sc(34);
                }

                String label = LumuiText.Sentence(LumuiLocale.T(mi.Label));
                fb.DrawText(tx, ry + fb.Sc(29), label, fb.Sc(16), 0, fg, fw - fb.Sc(90));
                if (!String.IsNullOrEmpty(mi.Detail))
                {
                    String detailTxt = LumuiLocale.T(mi.Detail);
                    Int32 dw = fb.MeasureText(detailTxt, fb.Sc(12), 0);
                    fb.DrawText(fb.Width - pad - dw, ry + fb.Sc(28), detailTxt, fb.Sc(12), 0, th.Ink2, dw + 6);
                }

                if (mi.Enabled)
                {
                    (LiteAction act, Int32 p, String? sp) = actionMapper(mi.Id);
                    if (act != LiteAction.None)
                    {
                        LiteUiPrimitives.AddHit(fb, hits, 0, ry, fb.Width, rowH, act, p, sp);
                    }
                }

                ry += rowH;
            }
        }

        Int32 n = spec.Actions.Count;
        LumuiAppBarItem[] items = new LumuiAppBarItem[n];
        for (Int32 i = 0; i < n; i++)
        {
            LumuiAppBarActionSpec a = spec.Actions[i];
            (LiteAction act, Int32 p, String? sp) = actionMapper(a.Id);
            items[i] = new LumuiAppBarItem(a.Glyph, a.Label, act, p, sp, IsAccent: a.IsActive, IsDanger: false, IsDisabled: !a.Enabled);
        }

        DrawBottomAppBar(fb, hits, th, navH, items, hasOverflowMenu: hasMenu, overflowAction: overflowToggleAction);
    }

    public static Int32 ContextMenuMaxScroll(FramebufferCanvas fb, Int32 navH, LumuiContextMenuSpec menu)
    {
        if (menu.Items.Count == 0) return 0;
        Int32 safeBot = fb.Height - navH;
        Int32 minY = StatusBarHeight(fb) + fb.Sc(24);
        Int32 rowH = fb.Sc(52);
        Int32 titleH = String.IsNullOrWhiteSpace(menu.Title) ? 0 : fb.Sc(34);
        Int32 rawMenuH = titleH + (menu.Items.Count * rowH) + fb.Sc(10);
        Int32 maxMenuH = Math.Max(fb.Sc(160), safeBot - minY - fb.Sc(20));
        if (rawMenuH <= maxMenuH) return 0;
        Int32 itemsViewH = Math.Max(1, maxMenuH - titleH - fb.Sc(10));
        Int32 contentH = menu.Items.Count * rowH;
        return Math.Max(0, contentH - itemsViewH);
    }

    /// <summary>
    /// Universal long-press floating context menu rendered from LumuiContextMenuSpec,
    /// supporting smooth pop-open reveal animation and vertical scrolling for long lists.
    /// </summary>
    public static void DrawContextMenu(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 navH,
        LumuiContextMenuSpec menu,
        Single revealProgress = 1.0f,
        Int32 scrollPx = 0)
    {
        if (menu.Items.Count == 0)
        {
            return;
        }

        Single p = Math.Clamp(revealProgress, 0.0f, 1.0f);
        hits.Clear();
        Int32 safeBot = fb.Height - navH;
        Byte scrimA = (Byte)Math.Clamp((Int32)MathF.Round(155.0f * p), 0, 155);
        if (scrimA > 0)
        {
            fb.FillRect(0, 0, fb.Width, safeBot, FramebufferCanvas.Rgba(8, 10, 16, scrimA));
        }

        if (p >= 0.99f)
        {
            LiteUiPrimitives.AddHit(fb, hits, 0, 0, fb.Width, safeBot, LiteAction.ContextMenuDismiss);
        }

        Int32 pad = PagePad(fb);
        Int32 fw = fb.Width - (pad * 2);
        Int32 rowH = fb.Sc(52);
        Int32 titleH = String.IsNullOrWhiteSpace(menu.Title) ? 0 : fb.Sc(34);
        Int32 minY = StatusBarHeight(fb) + fb.Sc(24);
        Int32 rawMenuH = titleH + (menu.Items.Count * rowH) + fb.Sc(10);
        Int32 maxMenuH = Math.Max(fb.Sc(160), safeBot - minY - fb.Sc(20));
        Int32 fullMenuH = Math.Min(rawMenuH, maxMenuH);
        Int32 maxY = Math.Max(minY, safeBot - fullMenuH - fb.Sc(20));
        Int32 finalMy = Math.Clamp(menu.AnchorY - (fullMenuH / 2), minY, maxY);

        Int32 contentH = menu.Items.Count * rowH;
        Int32 itemsViewH = Math.Max(1, fullMenuH - titleH - fb.Sc(10));
        Int32 maxScroll = Math.Max(0, contentH - itemsViewH);
        Int32 clampedScroll = Math.Clamp(scrollPx, 0, maxScroll);

        // Smooth pop-open expansion around menu center + crisp vertical slide-in
        Int32 visH = p >= 0.99f ? fullMenuH : Math.Max(fb.Sc(14), (Int32)MathF.Round(fullMenuH * (0.28f + (0.72f * p))));
        Int32 centerY = finalMy + (fullMenuH / 2);
        Int32 my = Math.Clamp(centerY - (visH / 2), minY, Math.Max(minY, safeBot - visH - fb.Sc(8)));
        Int32 itemSlideY = p >= 0.99f ? 0 : (Int32)MathF.Round((1.0f - p) * fb.Sc(16));

        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;
        if (auraChrome)
        {
            Int32 mx = pad;
            Int32 mw = fw;
            Int32 rad = fb.Sc(10);
            LiteUiPrimitives.DrawAuraSmokedCard(fb, mx, my, mw, visH, rad, alpha: (Byte)Math.Clamp((Int32)MathF.Round(235.0f * p), 0, 235), isDark: th.IsDark);
            fb.FillRect(mx + fb.Sc(10), my + fb.Sc(2), mw - fb.Sc(20), fb.Sc(2.5f), th.Accent);

            fb.SetClip(mx, my + fb.Sc(4), mx + mw, Math.Max(my + fb.Sc(5), my + visH - 2));
            Int32 hdrTop = finalMy + fb.Sc(6) + itemSlideY;
            if (titleH > 0)
            {
                fb.DrawText(mx + fb.Sc(14), hdrTop + fb.Sc(22), LumuiText.Eyebrow(LumuiLocale.T(menu.Title)), fb.Sc(10.5f), 1, th.Accent, mw - fb.Sc(28));
                fb.FillRect(mx + fb.Sc(12), hdrTop + titleH - 1, mw - fb.Sc(24), 1, th.Hairline);
            }

            Int32 itemsClipTop = Math.Max(my + fb.Sc(4), hdrTop + titleH);
            Int32 itemsClipBot = Math.Max(itemsClipTop + 1, my + visH - fb.Sc(4));
            fb.SetClip(mx, itemsClipTop, mx + mw, itemsClipBot);

            Int32 yA = hdrTop + titleH - clampedScroll;
            for (Int32 i = 0; i < menu.Items.Count; i++)
            {
                LumuiContextMenuItemSpec item = menu.Items[i];
                if (yA + rowH >= itemsClipTop && yA <= itemsClipBot)
                {
                    UInt32 fg = item.Enabled ? th.Ink : th.Ink2;
                    Int32 tx = mx + fb.Sc(14);
                    if (item.Glyph != 0)
                    {
                        fb.DrawGlyphCentered(mx + fb.Sc(26), yA + (rowH / 2), item.Glyph, fb.Sc(15), 3, item.Enabled ? th.Accent : th.Ink2);
                        tx += fb.Sc(34);
                    }

                    fb.DrawText(tx, yA + fb.Sc(32), LumuiText.Sentence(LumuiLocale.T(item.Label)), fb.Sc(16.5f), 0, fg, mw - fb.Sc(56));
                    if (i + 1 < menu.Items.Count)
                    {
                        fb.FillRect(mx + fb.Sc(12), yA + rowH - 1, mw - fb.Sc(24), 1, th.Hairline);
                    }

                    if (p >= 0.99f && item.Enabled)
                    {
                        Int32 hy0 = Math.Max(itemsClipTop, yA);
                        Int32 hy1 = Math.Min(itemsClipBot, yA + rowH);
                        if (hy1 > hy0)
                        {
                            LiteUiPrimitives.AddHit(fb, hits, mx, hy0, mw, hy1 - hy0, LiteAction.ContextMenuSelect, i, item.Id);
                        }
                    }
                }

                yA += rowH;
            }

            if (maxScroll > 0 && p >= 0.99f)
            {
                Int32 sbW = Math.Max(3, fb.Sc(3));
                Int32 trackH = Math.Max(1, itemsClipBot - itemsClipTop - fb.Sc(8));
                Int32 thumbH = Math.Max(fb.Sc(24), (Int32)((Int64)trackH * itemsViewH / contentH));
                Int32 thumbY = itemsClipTop + fb.Sc(4) + (Int32)((Int64)(trackH - thumbH) * clampedScroll / maxScroll);
                fb.FillRoundedRect(mx + mw - sbW - fb.Sc(4), thumbY, sbW, thumbH, sbW / 2, FramebufferCanvas.Rgba(255, 255, 255, 110));
            }

            fb.ResetClip();
            return;
        }

        Byte shTopA = (Byte)Math.Clamp((Int32)MathF.Round(64.0f * p), 0, 64);
        Byte shBotA = (Byte)Math.Clamp((Int32)MathF.Round(72.0f * p), 0, 72);
        fb.FillRect(0, my - fb.Sc(3), fb.Width, fb.Sc(3), FramebufferCanvas.Rgba(0, 0, 0, shTopA));
        fb.FillRect(0, my + visH, fb.Width, fb.Sc(6), FramebufferCanvas.Rgba(0, 0, 0, shBotA));
        fb.FillRect(0, my, fb.Width, visH, th.Bg);
        fb.FillRect(0, my, fb.Width, fb.Sc(3), th.Accent);
        fb.FillRect(0, my + visH - 1, fb.Width, 1, th.Hairline);

        fb.SetClip(0, my + fb.Sc(3), fb.Width, Math.Max(my + fb.Sc(4), my + visH - 1));
        Int32 hdrTopM = finalMy + fb.Sc(5) + itemSlideY;
        if (titleH > 0)
        {
            fb.DrawText(pad, hdrTopM + fb.Sc(22), LumuiText.Eyebrow(LumuiLocale.T(menu.Title)), fb.Sc(10), 1, th.InkAccent, fw);
        }

        Int32 mClipTop = Math.Max(my + fb.Sc(3), hdrTopM + titleH);
        Int32 mClipBot = Math.Max(mClipTop + 1, my + visH - 2);
        fb.SetClip(0, mClipTop, fb.Width, mClipBot);

        Int32 y = hdrTopM + titleH - clampedScroll;
        for (Int32 i = 0; i < menu.Items.Count; i++)
        {
            LumuiContextMenuItemSpec item = menu.Items[i];
            if (y + rowH >= mClipTop && y <= mClipBot)
            {
                UInt32 fg = item.Enabled ? th.Ink : th.Hairline;
                Int32 tx = pad;
                if (item.Glyph != 0)
                {
                    fb.DrawGlyphCentered(pad + fb.Sc(12), y + (rowH / 2), item.Glyph, fb.Sc(15), 3, item.Enabled ? th.Ink2 : th.Hairline);
                    tx += fb.Sc(34);
                }

                fb.DrawText(tx, y + fb.Sc(33), LumuiText.Sentence(LumuiLocale.T(item.Label)), fb.Sc(18), 0, fg, fw - fb.Sc(36));
                if (i + 1 < menu.Items.Count)
                {
                    fb.FillRect(pad, y + rowH - 1, fw, 1, th.Hairline);
                }

                if (p >= 0.99f && item.Enabled)
                {
                    Int32 hy0 = Math.Max(mClipTop, y);
                    Int32 hy1 = Math.Min(mClipBot, y + rowH);
                    if (hy1 > hy0)
                    {
                        LiteUiPrimitives.AddHit(fb, hits, 0, hy0, fb.Width, hy1 - hy0, LiteAction.ContextMenuSelect, i, item.Id);
                    }
                }
            }

            y += rowH;
        }

        if (maxScroll > 0 && p >= 0.99f)
        {
            Int32 sbW = Math.Max(3, fb.Sc(3));
            Int32 trackH = Math.Max(1, mClipBot - mClipTop - fb.Sc(8));
            Int32 thumbH = Math.Max(fb.Sc(24), (Int32)((Int64)trackH * itemsViewH / contentH));
            Int32 thumbY = mClipTop + fb.Sc(4) + (Int32)((Int64)(trackH - thumbH) * clampedScroll / maxScroll);
            fb.FillRect(fb.Width - sbW - fb.Sc(3), thumbY, sbW, thumbH, th.Ink2);
        }

        fb.ResetClip();
    }

    /// <summary>
    /// Consistent LUMUI button featuring a leading Font Awesome 7 Pro glyph + concise label.
    /// </summary>
    public static void DrawIconLabelButton(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 x, Int32 y, Int32 w, Int32 h,
        UInt32 bg, UInt32 border, UInt32 fg,
        Int32 glyph, Int32 glyphStyle,
        String label,
        LiteAction action,
        Int32 param = 0,
        String? strParam = null,
        Boolean disabled = false)
    {
        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;
        UInt32 effFg = fg;
        if (auraChrome)
        {
            Int32 rad = fb.Sc(7);
            Boolean isFilledAccent = (border >> 24) == 0 && ((bg >> 24) > 200);
            UInt32 topC = LiteUiPrimitives.LightenColor(bg, isFilledAccent ? 0.14f : 0.06f);
            UInt32 botC = LiteUiPrimitives.DarkenColor(bg, isFilledAccent ? 0.80f : 0.90f);
            fb.FillGlossyRoundedRect(x, y, w, h, rad, topC, botC, glossySheen: isFilledAccent);
            fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), (border >> 24) > 0 ? border : FramebufferCanvas.Rgba(255, 255, 255, 92));
            if (isFilledAccent && fg == FramebufferCanvas.Hex(0xFFFFFF))
            {
                effFg = LiteUiPrimitives.ContrastInkFor(bg);
            }
        }
        else
        {
            fb.FillRect(x, y, w, h, bg);
            if ((border >> 24) > 0)
            {
                fb.StrokeRect(x, y, w, h, fb.Sc(1.0f), border);
            }
        }

        String locLabel = LumuiLocale.T(label);
        Int32 px = fb.Sc(LumuiDesignTokens.Typography.ButtonDp);
        Int32 tw = fb.MeasureText(locLabel, px, 1);
        Int32 iconGap = glyph != 0 ? fb.Sc(22) : 0;
        Int32 totalW = tw + iconGap;
        Int32 startX = x + Math.Max(fb.Sc(10), (w - totalW) / 2);
        Int32 cy = y + (h / 2);

        if (glyph != 0)
        {
            fb.DrawGlyphCentered(startX + fb.Sc(7), cy, glyph, fb.Sc(13), glyphStyle, effFg);
        }

        fb.DrawText(startX + iconGap, y + ((h + ((px * 7) / 10)) / 2), locLabel, px, 1, effFg, Math.Max(fb.Sc(24), w - iconGap - fb.Sc(14)));

        if (!disabled && action != LiteAction.None)
        {
            LiteUiPrimitives.AddHit(fb, hits, x, y, w, h, action, param, strParam);
        }
    }

    /// <summary>
    /// LUMUI navigation list row: FA icon badge/glyph + bold title +
    /// concise 1-line live value/subtitle + subtle right chevron.
    /// </summary>
    public static void DrawDetailRow(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 x, Int32 y, Int32 w, Int32 h,
        Int32 glyph,
        UInt32? iconTileBg,
        String title,
        String? subtitle,
        String? rightValue,
        LiteAction action,
        Int32 param = 0,
        String? strParam = null,
        Boolean showAccentBar = false)
    {
        Boolean aura = LumosPresentationRegistry.Current.IsAuraChrome;
        if (aura)
        {
            Int32 rad = fb.Sc(10);
            fb.FillGlossyRoundedRect(x, y, w, h, rad, LiteUiPrimitives.LightenColor(th.Surface, 0.04f), LiteUiPrimitives.DarkenColor(th.Surface, 0.94f), glossySheen: false);
            fb.StrokeRoundedRect(x, y, w, h, rad, Math.Max(1, fb.Sc(1.0f)), showAccentBar ? th.Accent : th.Hairline);
        }
        else
        {
            fb.FillRect(x, y, w, h, th.Surface);
            if (showAccentBar)
            {
                fb.FillRect(x, y, fb.Sc(LumuiDesignTokens.Spacing.AccentRuleDp), h, th.Accent);
            }
            else
            {
                fb.StrokeRect(x, y, w, h, fb.Sc(1.0f), th.Hairline);
            }
        }

        Int32 textX;
        if (iconTileBg.HasValue)
        {
            Int32 sq = fb.Sc(32);
            Int32 sy = y + ((h - sq) / 2);
            if (aura)
            {
                LiteUiPrimitives.DrawAuraAppIcon(fb, x + fb.Sc(12), sy, sq, iconTileBg.Value, glyph, fb.Sc(14), LumosPresentationRegistry.Current.AuraGlossyIcons);
            }
            else
            {
                fb.FillRect(x + fb.Sc(12), sy, sq, sq, iconTileBg.Value);
                fb.DrawGlyphCentered(x + fb.Sc(12) + (sq / 2), sy + (sq / 2), glyph, fb.Sc(14), 3, FramebufferCanvas.Hex(0xFFFFFF));
            }

            textX = x + fb.Sc(54);
        }
        else if (glyph != 0)
        {
            fb.DrawGlyphCentered(x + fb.Sc(24), y + (h / 2), glyph, fb.Sc(15), 3, th.InkAccent);
            textX = x + fb.Sc(46);
        }
        else
        {
            textX = x + fb.Sc(14);
        }

        Int32 rightPad = fb.Sc(28);
        if (!String.IsNullOrEmpty(rightValue))
        {
            String locRight = LumuiLocale.T(rightValue);
            Int32 rvPx = fb.Sc(LumuiDesignTokens.Typography.RowSubtitleDp);
            Int32 rvW = fb.MeasureText(locRight, rvPx, 1);
            fb.DrawText(x + w - fb.Sc(26) - rvW, y + ((h + ((rvPx * 7) / 10)) / 2), locRight, rvPx, 1, th.Ink2, rvW + 8);
            rightPad += rvW + fb.Sc(10);
        }

        fb.DrawGlyphCentered(x + w - fb.Sc(14), y + (h / 2), LumuiDesignTokens.Glyphs.ChevronRight, fb.Sc(11), 3, th.Ink2);

        Int32 maxTextW = Math.Max(fb.Sc(60), (x + w - rightPad) - textX);
        Int32 titlePx = fb.TSc(LumuiDesignTokens.Typography.RowTitleDp);
        String locTitle = LumuiLocale.T(title);
        if (!String.IsNullOrEmpty(subtitle))
        {
            fb.DrawText(textX, y + fb.Sc(24), locTitle, titlePx, 1, th.Ink, maxTextW);
            fb.DrawText(textX, y + fb.Sc(43), LumuiLocale.T(subtitle), fb.Sc(LumuiDesignTokens.Typography.RowSubtitleDp), 0, th.Ink2, maxTextW);
        }
        else
        {
            fb.DrawText(textX, y + ((h + ((titlePx * 7) / 10)) / 2), locTitle, titlePx, 1, th.Ink, maxTextW);
        }

        if (action != LiteAction.None)
        {
            LiteUiPrimitives.AddHit(fb, hits, x, y, w, h, action, param, strParam);
        }
    }

    /// <summary>
    /// Quiet, centered LUMUI empty state (minimal icon + concise title + optional single button).
    /// </summary>
    public static void DrawEmptyState(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 topY,
        Int32 botY,
        Int32 glyph,
        String title,
        String? actionLabel = null,
        Int32 actionGlyph = 0,
        LiteAction action = LiteAction.None)
    {
        Int32 midX = fb.Width / 2;
        Int32 midY = topY + ((botY - topY) / 2) - fb.Sc(14);
        fb.DrawGlyphCentered(midX, midY - fb.Sc(26), glyph, fb.Sc(30), 3, th.Hairline);

        String locTitle = LumuiLocale.T(title);
        Int32 px = fb.Sc(17);
        Int32 tw = fb.MeasureText(locTitle, px, 0);
        fb.DrawText(midX - (tw / 2), midY + fb.Sc(16), locTitle, px, 0, th.Ink2, fb.Width - fb.Sc(40));

        if (!String.IsNullOrEmpty(actionLabel) && action != LiteAction.None)
        {
            Int32 bw = fb.Sc(164);
            Int32 bh = fb.Sc(42);
            DrawIconLabelButton(fb, hits, midX - (bw / 2), midY + fb.Sc(38), bw, bh, th.Accent, 0, FramebufferCanvas.Hex(0xFFFFFF), actionGlyph, 3, actionLabel, action);
        }
    }

    /// <summary>
    /// Unified LUMUI confirmation sheet for destructive or system-critical actions.
    /// </summary>
    public static void DrawConfirmSheet(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        Int32 navH,
        LumuiConfirmDialog dialog)
    {
        hits.Clear();
        fb.FillRect(0, 0, fb.Width, fb.Height, FramebufferCanvas.Rgba(8, 10, 16, (Byte)(th.IsDark ? 175 : 135)));

        Int32 pad = PagePad(fb);
        Int32 fw = fb.Width - (pad * 2);
        Int32 sheetH = fb.Sc(184);
        Int32 sy = fb.Height - navH - sheetH;
        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;

        if (auraChrome)
        {
            Int32 rad = fb.Sc(10);
            Int32 cardY = sy - fb.Sc(12);
            LiteUiPrimitives.DrawAuraSmokedCard(fb, pad, cardY, fw, sheetH, rad, alpha: 240, isDark: th.IsDark);
            fb.FillRect(pad + fb.Sc(10), cardY + fb.Sc(2), fw - fb.Sc(20), fb.Sc(2.5f), dialog.IsDanger ? th.Danger : th.Accent);
            fb.DrawText(pad + fb.Sc(14), cardY + fb.Sc(38), LumuiLocale.T(dialog.Title), fb.Sc(20), 1, th.Ink, fw - fb.Sc(28));
            fb.DrawWrappedText(pad + fb.Sc(14), cardY + fb.Sc(66), LumuiLocale.T(dialog.Message), fb.Sc(13), 0, th.Ink2, fw - fb.Sc(28), fb.Sc(19), 2);

            Int32 aBtnY = cardY + sheetH - fb.Sc(58);
            Int32 aBtnH = fb.Sc(LumuiDesignTokens.Spacing.ButtonHeightDp);
            Int32 aGap = fb.Sc(10);
            Int32 innerW = fw - fb.Sc(28);
            Int32 aHalfW = (innerW - aGap) / 2;
            UInt32 cancelBg = th.IsDark ? FramebufferCanvas.Hex(0x2D3542) : th.Surface2;
            UInt32 cancelBorder = th.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 64) : th.Hairline;
            DrawIconLabelButton(fb, hits, pad + fb.Sc(14), aBtnY, aHalfW, aBtnH, cancelBg, cancelBorder, th.Ink, LumuiDesignTokens.Glyphs.Close, 3, "Cancel", LiteAction.ConfirmCancel);
            DrawIconLabelButton(fb, hits, pad + fb.Sc(14) + aHalfW + aGap, aBtnY, innerW - aHalfW - aGap, aBtnH, dialog.IsDanger ? th.Danger : th.Accent, 0, FramebufferCanvas.Hex(0xFFFFFF), dialog.ConfirmGlyph, 3, dialog.ConfirmLabel, LiteAction.ConfirmAccept);
            LiteUiPrimitives.AddHit(fb, hits, 0, 0, fb.Width, cardY, LiteAction.ConfirmCancel);
            return;
        }

        fb.FillRect(0, sy, fb.Width, sheetH, th.Bg);
        fb.FillRect(0, sy, fb.Width, fb.Sc(3), dialog.IsDanger ? th.Danger : th.Accent);

        fb.DrawText(pad, sy + fb.Sc(38), LumuiLocale.T(dialog.Title), fb.Sc(22), 2, th.Ink, fw);
        fb.DrawWrappedText(pad, sy + fb.Sc(68), LumuiLocale.T(dialog.Message), fb.Sc(13), 0, th.Ink2, fw, fb.Sc(19), 2);

        Int32 btnY = sy + sheetH - fb.Sc(62);
        Int32 btnH = fb.Sc(LumuiDesignTokens.Spacing.ButtonHeightDp);
        Int32 gap = fb.Sc(10);
        Int32 halfW = (fw - gap) / 2;

        DrawIconLabelButton(fb, hits, pad, btnY, halfW, btnH, th.Surface, th.Hairline, th.Ink, LumuiDesignTokens.Glyphs.Close, 3, "Cancel", LiteAction.ConfirmCancel);
        DrawIconLabelButton(fb, hits, pad + halfW + gap, btnY, fw - halfW - gap, btnH, dialog.IsDanger ? th.Danger : th.Accent, 0, FramebufferCanvas.Hex(0xFFFFFF), dialog.ConfirmGlyph, 3, dialog.ConfirmLabel, LiteAction.ConfirmAccept);
        LiteUiPrimitives.AddHit(fb, hits, 0, 0, fb.Width, sy, LiteAction.ConfirmCancel);
    }
}

/// <summary>
/// Genuine LUMOS.UI.ILumuiFrontend implementation rendering canonical LUMUI 1.0 LumuiSurfaceDocument
/// trees and WpoThemeCatalog palettes directly onto FramebufferCanvas with exact LumuiDesignTokens rhythm.
/// </summary>
public sealed class LumuiFramebufferFrontend : ILumuiFrontend
{
    private FramebufferCanvas? _fb;
    private List<HitBox>? _hits;
    private WpoThemePalette _palette = WpoThemeCatalog.Resolve(WpoAppearanceMode.Light, WpoThemeCatalog.Cerise.Id, false);
    private LiteTheme _theme = LiteUiPrimitives.ResolveTheme(false, 0);
    private Int32 _contentTop;
    private Int32 _clipTop;
    private Int32 _contentBottom;
    private Int32 _scrollPx;
    private Int32 _preContentHeight;
    private Boolean _preScrolled;
    private Func<String, (LiteAction Action, Int32 Param, String? StrParam)>? _actionMapper;
    private String? _openComboId;
    private String _activeSurfaceId = String.Empty;

    public String FrontendId => "liteshell";
    public String DisplayName => "LUMOS 1.0 Display Frontend";
    public Int32 MinimumRamMegabytes => 64;
    public Boolean SupportsHardwareGpu => true;

    public WpoThemePalette ActivePalette => _palette;
    public LiteTheme ActiveTheme => _theme;
    public Int32 LastContentHeight { get; private set; }
    public Int32 LastViewportHeight { get; private set; }
    public Boolean IsComboOpen => !String.IsNullOrEmpty(_openComboId);
    public String? OpenComboId => _openComboId;

    public Boolean TryHandleComboHit(HitBox hit)
    {
        if (hit.Action == LiteAction.LumuiComboToggle && !String.IsNullOrEmpty(hit.StrParam))
        {
            _openComboId = String.Equals(_openComboId, hit.StrParam, StringComparison.Ordinal)
                ? null
                : hit.StrParam;
            return true;
        }

        return false;
    }

    public Boolean CloseComboIfOpen()
    {
        if (String.IsNullOrEmpty(_openComboId))
        {
            return false;
        }

        _openComboId = null;
        return true;
    }

    public void BindFrame(
        FramebufferCanvas fb,
        List<HitBox> hits,
        Int32 contentTop,
        Int32 contentBottom,
        Int32 scrollPx,
        Func<String, (LiteAction Action, Int32 Param, String? StrParam)> actionMapper,
        Int32 clipTopOverride = -1,
        Int32 preContentHeight = 0,
        LiteTheme? themeOverride = null)
    {
        _fb = fb;
        _hits = hits;
        _contentTop = contentTop;
        _preScrolled = clipTopOverride >= 0;
        _clipTop = clipTopOverride >= 0 ? clipTopOverride : contentTop;
        if (themeOverride is { } ov) _theme = ov;
        _contentBottom = contentBottom;
        _scrollPx = scrollPx;
        _preContentHeight = Math.Max(0, preContentHeight);
        _actionMapper = actionMapper;
    }

    public void ApplyTheme(WpoThemePalette palette)
    {
        _palette = palette;
        _theme = FromLumuiPalette(palette);
    }

    public static LiteTheme FromLumuiPalette(WpoThemePalette p)
    {
        UInt32 bg = ParseHex(p.CanvasTop, p.IsDark ? 0x0B0D12U : 0xF4F2ECU);
        UInt32 surf = ParseHex(p.SubtleSurface, p.IsDark ? 0x141820U : 0xEAE7DEU);
        UInt32 surf2 = ParseHex(p.SubtleBorder, p.IsDark ? 0x1D2330U : 0xDFDCD1U);
        UInt32 ink = ParseHex(p.PrimaryText, p.IsDark ? 0xF3F5F8U : 0x14171FU);
        UInt32 ink2 = ParseHex(p.SecondaryText, p.IsDark ? 0x9BA3B2U : 0x525866U);
        UInt32 accent = ParseHex(p.Accent, 0x9B1650U);
        UInt32 warn = ParseHex(p.WarningAccent, 0xD9822BU);
        UInt32 danger = ParseHex(p.DangerAccent, 0xC93B3BU);
        UInt32 ok = FramebufferCanvas.Hex(0x2D8A56);
        UInt32 hairline = p.IsHighContrast
            ? FramebufferCanvas.Hex(0xFFFFFF)
            : (p.IsDark ? FramebufferCanvas.Rgba(255, 255, 255, 36) : FramebufferCanvas.Rgba(20, 23, 31, 32));

        return new LiteTheme(p.IsDark, bg, surf, surf2, ink, ink2, hairline, accent, warn, danger, ok);
    }

    public static UInt32 ParseHex(String? hex, UInt32 fallbackRgb)
    {
        if (!String.IsNullOrWhiteSpace(hex))
        {
            String clean = hex.Trim().TrimStart('#');
            if (clean.Length == 6 && UInt32.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out UInt32 rgb))
            {
                return FramebufferCanvas.Hex(rgb);
            }
        }

        return FramebufferCanvas.Hex(fallbackRgb);
    }

    public void RenderSurface(LumuiSurfaceDocument surface)
    {
        if (_fb is null || _hits is null || _actionMapper is null || surface.Pages.Count == 0)
        {
            return;
        }

        FramebufferCanvas fb = _fb;
        List<HitBox> hits = _hits;
        LiteTheme th = _theme;
        LumuiPage page = surface.Pages[0];
        String surfId = surface.SurfaceId ?? String.Empty;
        if (!String.Equals(_activeSurfaceId, surfId, StringComparison.Ordinal))
        {
            _activeSurfaceId = surfId;
            _openComboId = null;
        }

        Int32 pad = LumuiChrome.PagePad(fb);
        Int32 fw = fb.Width - (pad * 2);

        fb.SetClip(0, _clipTop, fb.Width, _contentBottom);
        Int32 y = _preScrolled ? _contentTop : (_contentTop - _scrollPx);
        Int32 startY = y;

        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;
        for (Int32 r = 0; r < page.Regions.Count; r++)
        {
            LumuiRegion reg = page.Regions[r];
            if (!String.IsNullOrWhiteSpace(reg.Label))
            {
                if (y + fb.Sc(18) >= _clipTop && y <= _contentBottom)
                {
                    if (auraChrome)
                    {
                        fb.FillRoundedRect(pad, y + fb.Sc(3), fb.Sc(3), fb.Sc(11), 1, th.Accent);
                        fb.DrawText(pad + fb.Sc(9), y + fb.Sc(12), LumuiLocale.T(reg.Label).ToUpperInvariant(), fb.Sc(LumuiDesignTokens.Typography.SectionKickerDp), 1, th.InkAccent, fw - fb.Sc(10));
                    }
                    else
                    {
                        fb.DrawText(pad, y + fb.Sc(12), LumuiLocale.T(reg.Label).ToUpperInvariant(), fb.Sc(LumuiDesignTokens.Typography.SectionKickerDp), 1, th.InkAccent, fw);
                    }
                }

                y += fb.Sc(22);
            }

            for (Int32 i = 0; i < reg.Items.Count; i++)
            {
                LumuiComponent item = reg.Items[i];
                if (!item.Visible)
                {
                    continue;
                }

                y = RenderComponent(fb, hits, th, item, pad, fw, y);
            }

            y += fb.Sc(10);
        }

        LastContentHeight = _preContentHeight + Math.Max(0, y - startY);

        // Subtle inset scroll indicator when full page overflows viewport
        Int32 viewH = Math.Max(1, _contentBottom - _clipTop);
        LastViewportHeight = viewH;
        if (LastContentHeight > viewH && viewH > 0)
        {
            Int32 thumbH = Math.Max(fb.Sc(28), (viewH * viewH) / LastContentHeight);
            Int32 maxS = Math.Max(1, LastContentHeight - viewH);
            Int32 thumbY = _clipTop + (Int32)(((Int64)Math.Min(_scrollPx, maxS) * (viewH - thumbH)) / maxS);
            fb.FillRect(fb.Width - fb.Sc(5), thumbY, Math.Max(2, fb.Sc(2.0f)), thumbH, th.Ink2);
        }

        fb.ResetClip();
    }

    private Int32 RenderComponent(
        FramebufferCanvas fb,
        List<HitBox> hits,
        LiteTheme th,
        LumuiComponent item,
        Int32 pad,
        Int32 fw,
        Int32 y)
    {
        String kind = item.Kind.ToLowerInvariant();
        (LiteAction act, Int32 param, String? strParam) = !String.IsNullOrEmpty(item.ActionId)
            ? _actionMapper!(item.ActionId)
            : (LiteAction.None, 0, null);
        Int32 rowGap = fb.Sc(LumuiDesignTokens.Spacing.RowGapDp);

        if (kind == "toggle")
        {
            Int32 h = String.IsNullOrEmpty(item.Description) ? fb.Sc(50) : fb.Sc(LumuiDesignTokens.Spacing.RowHeightDp);
            if (y + h >= _clipTop && y <= _contentBottom)
            {
                Int32 before = hits.Count;
                LiteUiPrimitives.DrawToggleRow(fb, hits, th, pad, y, fw, h, item.Label ?? item.Title ?? String.Empty, item.Description, item.ResolveBooleanValue(), act, param, strParam);
                ClampRecentHits(hits, before, _clipTop, _contentBottom);
            }

            return y + h + rowGap;
        }

        if (kind == "detailoption")
        {
            Int32 h = String.IsNullOrEmpty(item.Description) ? fb.Sc(50) : fb.Sc(LumuiDesignTokens.Spacing.RowHeightDp);
            if (y + h >= _clipTop && y <= _contentBottom)
            {
                Int32 before = hits.Count;
                Int32 glyph = ParseGlyph(item.Icon, 0);
                UInt32? tileBg = !String.IsNullOrEmpty(item.Tone) && item.Tone.StartsWith('#')
                    ? ParseHex(item.Tone, 0x2E3542U)
                    : null;
                Boolean showBar = String.Equals(item.Tone, "accent", StringComparison.OrdinalIgnoreCase);
                LumuiChrome.DrawDetailRow(fb, hits, th, pad, y, fw, h, glyph, tileBg, item.Label ?? item.Title ?? String.Empty, item.Description, item.StringValue, act, param, strParam, showBar);
                ClampRecentHits(hits, before, _clipTop, _contentBottom);
            }

            return y + h + rowGap;
        }

        Boolean auraChrome = LumosPresentationRegistry.Current.IsAuraChrome;
        if (kind is "valuedisplay" or "stat")
        {
            Int32 h = fb.Sc(46);
            if (y + h >= _clipTop && y <= _contentBottom)
            {
                if (auraChrome)
                {
                    Int32 rad = fb.Sc(8);
                    fb.FillGlossyRoundedRect(pad, y, fw, h, rad, LiteUiPrimitives.LightenColor(th.Surface, 0.04f), LiteUiPrimitives.DarkenColor(th.Surface, 0.93f), glossySheen: false);
                    fb.StrokeRoundedRect(pad, y, fw, h, rad, 1, th.Hairline);
                    fb.FillRoundedRect(pad + 2, y + fb.Sc(8), fb.Sc(3), h - fb.Sc(16), 1, th.Accent);
                }
                else
                {
                    fb.FillRect(pad, y, fw, h, th.Surface);
                    fb.FillRect(pad, y, fb.Sc(LumuiDesignTokens.Spacing.AccentRuleDp), h, th.Accent);
                }

                Int32 glyph = ParseGlyph(item.Icon, LumuiDesignTokens.Glyphs.Info);
                fb.DrawGlyphCentered(pad + fb.Sc(22), y + (h / 2), glyph, fb.Sc(14), 3, th.InkAccent);
                fb.DrawText(pad + fb.Sc(42), y + fb.Sc(17), LumuiLocale.T(item.Label ?? String.Empty).ToUpperInvariant(), fb.Sc(9), 1, th.Ink2, fw - fb.Sc(52));
                fb.DrawText(pad + fb.Sc(42), y + fb.Sc(36), LumuiLocale.T(item.ResolveDisplayValue()), fb.Sc(13.5f), 1, th.Ink, fw - fb.Sc(52));
                if (act != LiteAction.None)
                {
                    Int32 ht = Math.Max(_clipTop, y);
                    Int32 hb = Math.Min(_contentBottom, y + h);
                    if (hb > ht) LiteUiPrimitives.AddHit(fb, hits, pad, ht, fw, hb - ht, act, param, strParam);
                }
            }

            return y + h + rowGap;
        }

        if (kind is "button" or "action")
        {
            Int32 h = fb.Sc(LumuiDesignTokens.Spacing.ButtonHeightDp);
            if (y + h >= _clipTop && y <= _contentBottom)
            {
                Int32 before = hits.Count;
                Boolean isAccent = String.Equals(item.Tone, "accent", StringComparison.OrdinalIgnoreCase);
                Boolean isDanger = String.Equals(item.Tone, "danger", StringComparison.OrdinalIgnoreCase);
                UInt32 bg = isDanger ? th.Danger : (isAccent ? th.Accent : th.Surface);
                UInt32 fg = (isDanger || isAccent) ? FramebufferCanvas.Hex(0xFFFFFF) : th.Ink;
                UInt32 border = (isDanger || isAccent) ? 0U : th.Hairline;
                Int32 glyph = ParseGlyph(item.Icon, 0);
                LumuiChrome.DrawIconLabelButton(fb, hits, pad, y, fw, h, bg, border, fg, glyph, 3, item.Label ?? item.Title ?? String.Empty, act, param, strParam, !item.Enabled);
                ClampRecentHits(hits, before, _clipTop, _contentBottom);
            }

            return y + h + rowGap;
        }

        if (kind == "choice" && item.Options is { Count: > 0 })
        {
            String activeVal = item.StringValue ?? String.Empty;
            LumuiOptionItem selectedOpt = item.Options[0];
            for (Int32 o = 0; o < item.Options.Count; o++)
            {
                if (String.Equals(item.Options[o].Id, activeVal, StringComparison.OrdinalIgnoreCase))
                {
                    selectedOpt = item.Options[o];
                    break;
                }
            }

            String comboKey = $"{_activeSurfaceId}:{item.Id}";
            Boolean isOpen = String.Equals(_openComboId, comboKey, StringComparison.Ordinal);
            Boolean hasFieldLabel = !String.IsNullOrWhiteSpace(item.Label);
            Int32 hdrH = fb.Sc(hasFieldLabel ? 56.0f : LumuiDesignTokens.Spacing.CompactRowHeightDp);

            // Compact LUMUI Combobox header (shows selected option + dropdown chevron)
            if (y + hdrH >= _clipTop && y <= _contentBottom)
            {
                if (auraChrome)
                {
                    Int32 rad = fb.Sc(8);
                    UInt32 baseC = isOpen ? th.Surface2 : th.Surface;
                    fb.FillGlossyRoundedRect(pad, y, fw, hdrH, rad, LiteUiPrimitives.LightenColor(baseC, 0.05f), LiteUiPrimitives.DarkenColor(baseC, 0.92f), glossySheen: false);
                    fb.StrokeRoundedRect(pad, y, fw, hdrH, rad, Math.Max(1, fb.Sc(isOpen ? 1.5f : 1.0f)), isOpen ? th.Accent : th.Hairline);
                }
                else
                {
                    fb.FillRect(pad, y, fw, hdrH, isOpen ? th.Surface2 : th.Surface);
                    if (isOpen)
                    {
                        fb.FillRect(pad, y, fb.Sc(LumuiDesignTokens.Spacing.AccentRuleDp), hdrH, th.Accent);
                        fb.StrokeRect(pad, y, fw, hdrH, fb.Sc(1.5f), th.Accent);
                    }
                    else
                    {
                        fb.StrokeRect(pad, y, fw, hdrH, fb.Sc(1.0f), th.Hairline);
                    }
                }

                Int32 hdrGlyph = ParseGlyph(selectedOpt.Icon ?? item.Icon, 0);
                Int32 tx = pad + (hdrGlyph != 0 ? fb.Sc(42) : fb.Sc(14));
                if (hdrGlyph != 0)
                {
                    fb.DrawGlyphCentered(pad + fb.Sc(22), y + (hdrH / 2), hdrGlyph, fb.Sc(14), 3, isOpen ? th.InkAccent : th.Ink2);
                }

                String selLabel = LumuiLocale.T(selectedOpt.Label);
                if (hasFieldLabel)
                {
                    fb.DrawText(tx, y + fb.Sc(23), LumuiLocale.T(item.Label!), fb.TSc(14), 1, th.Ink, fw - fb.Sc(74));
                    fb.DrawText(tx, y + fb.Sc(42), selLabel, fb.Sc(12), 1, th.InkAccent, fw - fb.Sc(74));
                }
                else if (!String.IsNullOrEmpty(selectedOpt.Description) && !isOpen)
                {
                    fb.DrawText(tx, y + fb.Sc(21), selLabel, fb.TSc(14), 1, th.Ink, fw - fb.Sc(74));
                    fb.DrawText(tx, y + fb.Sc(38), LumuiLocale.T(selectedOpt.Description), fb.Sc(11), 0, th.Ink2, fw - fb.Sc(74));
                }
                else
                {
                    Int32 lpx = fb.TSc(14);
                    fb.DrawText(tx, y + ((hdrH + ((lpx * 7) / 10)) / 2), selLabel, lpx, 1, th.Ink, fw - fb.Sc(74));
                }

                if (auraChrome)
                {
                    Int32 chSz = fb.Sc(24);
                    Int32 chX = pad + fw - fb.Sc(12) - chSz;
                    Int32 chY = y + ((hdrH - chSz) / 2);
                    fb.FillRoundedRect(chX, chY, chSz, chSz, fb.Sc(5), isOpen ? th.Accent : th.Surface2);
                    fb.DrawGlyphCentered(
                        chX + (chSz / 2),
                        chY + (chSz / 2),
                        isOpen ? LumuiDesignTokens.Glyphs.ChevronUp : LumuiDesignTokens.Glyphs.ChevronDown,
                        fb.Sc(11),
                        3,
                        isOpen ? LiteUiPrimitives.ContrastInkFor(th.Accent) : th.Ink2);
                }
                else
                {
                    fb.DrawGlyphCentered(
                        pad + fw - fb.Sc(20),
                        y + (hdrH / 2),
                        isOpen ? LumuiDesignTokens.Glyphs.ChevronUp : LumuiDesignTokens.Glyphs.ChevronDown,
                        fb.Sc(12),
                        3,
                        isOpen ? th.InkAccent : th.Ink2);
                }

                Int32 ht = Math.Max(_clipTop, y);
                Int32 hb = Math.Min(_contentBottom, y + hdrH);
                if (hb > ht)
                {
                    LiteUiPrimitives.AddHit(fb, hits, pad, ht, fw, hb - ht, LiteAction.LumuiComboToggle, 0, comboKey);
                }
            }

            y += hdrH;

            // Expanded combobox dropdown list directly beneath header
            if (isOpen)
            {
                Int32 listTopY = y;
                for (Int32 o = 0; o < item.Options.Count; o++)
                {
                    LumuiOptionItem opt = item.Options[o];
                    Boolean selected = String.Equals(opt.Id, activeVal, StringComparison.OrdinalIgnoreCase);
                    Boolean hasDesc = !String.IsNullOrEmpty(opt.Description);
                    Int32 optH = fb.Sc(hasDesc ? 50.0f : 42.0f);

                    if (y + optH >= _clipTop && y <= _contentBottom)
                    {
                        fb.FillRect(pad, y, fw, optH, selected ? th.Surface2 : th.Bg);
                        fb.FillRect(pad, y, fb.Sc(LumuiDesignTokens.Spacing.AccentRuleDp), optH, selected ? th.Accent : th.Hairline);
                        fb.FillRect(pad + fw - 1, y, 1, optH, th.Accent);
                        if (o + 1 < item.Options.Count)
                        {
                            fb.FillRect(pad + fb.Sc(12), y + optH - 1, fw - fb.Sc(24), 1, th.Hairline);
                        }
                        else
                        {
                            fb.FillRect(pad, y + optH - fb.Sc(1.5f), fw, fb.Sc(1.5f), th.Accent);
                        }

                        Int32 glyph = ParseGlyph(opt.Icon, 0);
                        Int32 tx = pad + (glyph != 0 ? fb.Sc(42) : fb.Sc(16));
                        if (glyph != 0)
                        {
                            fb.DrawGlyphCentered(pad + fb.Sc(22), y + (optH / 2), glyph, fb.Sc(13.5f), 3, selected ? th.InkAccent : th.Ink2);
                        }

                        String optLabel = LumuiLocale.T(opt.Label);
                        if (hasDesc)
                        {
                            fb.DrawText(tx, y + fb.Sc(21), optLabel, fb.TSc(13.5f), selected ? 1 : 0, selected ? th.InkAccent : th.Ink, fw - fb.Sc(74));
                            fb.DrawText(tx, y + fb.Sc(38), LumuiLocale.T(opt.Description!), fb.Sc(11), 0, th.Ink2, fw - fb.Sc(74));
                        }
                        else
                        {
                            Int32 opx = fb.TSc(13.5f);
                            fb.DrawText(tx, y + ((optH + ((opx * 7) / 10)) / 2), optLabel, opx, selected ? 1 : 0, selected ? th.InkAccent : th.Ink, fw - fb.Sc(74));
                        }

                        if (selected)
                        {
                            fb.DrawGlyphCentered(pad + fw - fb.Sc(20), y + (optH / 2), LumuiDesignTokens.Glyphs.Check, fb.Sc(13), 4, th.InkAccent);
                        }

                        if (act != LiteAction.None)
                        {
                            Int32 ht = Math.Max(_clipTop, y);
                            Int32 hb = Math.Min(_contentBottom, y + optH);
                            if (hb > ht) LiteUiPrimitives.AddHit(fb, hits, pad, ht, fw, hb - ht, act, o, opt.Id);
                        }
                    }

                    y += optH;
                }

                _ = listTopY;
            }

            return y + rowGap;
        }

        if (kind is "alert" or "banner")
        {
            String? alertBody = !String.IsNullOrEmpty(item.Message) ? item.Message : item.Description;
            Int32 h = String.IsNullOrEmpty(alertBody) ? fb.Sc(44) : fb.Sc(58);
            if (y + h >= _clipTop && y <= _contentBottom)
            {
                UInt32 barCol = String.Equals(item.Tone, "danger", StringComparison.OrdinalIgnoreCase)
                    ? th.Danger
                    : (String.Equals(item.Tone, "warning", StringComparison.OrdinalIgnoreCase) ? th.Warn : th.Accent);
                if (auraChrome)
                {
                    Int32 rad = fb.Sc(8);
                    fb.FillGlossyRoundedRect(pad, y, fw, h, rad, LiteUiPrimitives.LightenColor(th.Surface, 0.04f), LiteUiPrimitives.DarkenColor(th.Surface, 0.93f), glossySheen: false);
                    fb.StrokeRoundedRect(pad, y, fw, h, rad, 1, th.Hairline);
                    fb.FillRoundedRect(pad + 2, y + fb.Sc(8), fb.Sc(3), h - fb.Sc(16), 1, barCol);
                }
                else
                {
                    fb.FillRect(pad, y, fw, h, th.Surface);
                    fb.FillRect(pad, y, fb.Sc(4), h, barCol);
                }

                Int32 glyph = ParseGlyph(item.Icon, LumuiDesignTokens.Glyphs.Info);
                fb.DrawGlyphCentered(pad + fb.Sc(22), y + (h / 2), glyph, fb.Sc(14), 3, barCol);
                fb.DrawText(pad + fb.Sc(42), y + fb.Sc(23), LumuiLocale.T(item.Title ?? item.Label ?? String.Empty), fb.Sc(13.5f), 1, th.Ink, fw - fb.Sc(52));
                if (!String.IsNullOrEmpty(alertBody))
                {
                    fb.DrawText(pad + fb.Sc(42), y + fb.Sc(43), LumuiLocale.T(alertBody), fb.Sc(11), 0, th.Ink2, fw - fb.Sc(52));
                }
            }

            return y + h + rowGap;
        }

        if (kind == "emptystate")
        {
            Int32 glyph = ParseGlyph(item.Icon, LumuiDesignTokens.Glyphs.Info);
            LumuiChrome.DrawEmptyState(fb, hits, th, _clipTop, _contentBottom, glyph, item.Title ?? item.Label ?? String.Empty);
            return _contentBottom;
        }

        if (kind == "text")
        {
            Int32 h = fb.Sc(24);
            if (y + h >= _clipTop && y <= _contentBottom)
            {
                fb.DrawText(pad, y + fb.Sc(16), LumuiLocale.T(item.Text ?? item.Label ?? String.Empty), fb.Sc(12.5f), 0, th.Ink2, fw);
            }

            return y + h + fb.Sc(4);
        }

        return y;
    }

    private static void ClampRecentHits(List<HitBox> hits, Int32 startIdx, Int32 minY, Int32 maxY)
    {
        for (Int32 i = hits.Count - 1; i >= startIdx; i--)
        {
            HitBox hb = hits[i];
            Int32 top = Math.Max(minY, hb.Y);
            Int32 bot = Math.Min(maxY, hb.Y + hb.H);
            if (bot <= top)
            {
                hits.RemoveAt(i);
            }
            else if (top != hb.Y || (bot - top) != hb.H)
            {
                hits[i] = hb with { Y = top, H = bot - top };
            }
        }
    }

    private static Int32 ParseGlyph(String? icon, Int32 fallback)
    {
        if (!String.IsNullOrWhiteSpace(icon) &&
            icon.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            Int32.TryParse(icon[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out Int32 parsed))
        {
            return parsed;
        }

        return fallback;
    }
}

/// <summary>
/// Persisted local clock, timezone offset, and 12h/24h preference (/data/lumos/clock.cfg).
/// Shared across Status Bar, Today, Lock Screen, Timeline, Clock, and Settings.
/// </summary>
public static class LumosClockSettings
{
    private const String StorePath = "/data/lumos/clock.cfg";

    public static readonly (String Label, Int32 OffsetMinutes)[] Timezones =
    [
        ("Amsterdam (UTC+1)", 60),
        ("London (UTC+0)", 0),
        ("Helsinki (UTC+2)", 120),
        ("New York (UTC-5)", -300),
        ("Los Angeles (UTC-8)", -480),
        ("Tokyo (UTC+9)", 540)
    ];

    private static Int32 _tzOffsetMin = 60;
    private static Boolean _use24Hour = true;
    private static Int32 _manualOffsetMin;
    private static Int64 _lastLoadMs = -10000;

    public static Int32 TimezoneOffsetMinutes { get { EnsureLoaded(); return _tzOffsetMin; } }
    public static Boolean Use24Hour { get { EnsureLoaded(); return _use24Hour; } }
    public static Int32 ManualOffsetMinutes { get { EnsureLoaded(); return _manualOffsetMin; } }

    public static DateTime GetLocalNow()
    {
        EnsureLoaded();
        return DateTime.UtcNow.AddMinutes(_tzOffsetMin + _manualOffsetMin);
    }

    public static String FormatTime(DateTime dt)
    {
        EnsureLoaded();
        return _use24Hour
            ? dt.ToString("HH:mm", CultureInfo.InvariantCulture)
            : dt.ToString("h:mm tt", CultureInfo.InvariantCulture);
    }

    public static String FormatTimeWithSeconds(DateTime dt)
    {
        EnsureLoaded();
        return _use24Hour
            ? dt.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
            : dt.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
    }

    public static String FormatDate(DateTime dt) => LumuiLocale.FormatDate(dt);

    public static void SetUse24Hour(Boolean use24h)
    {
        EnsureLoaded();
        _use24Hour = use24h;
        Save();
    }

    public static void SetTimezoneOffset(Int32 offsetMinutes)
    {
        EnsureLoaded();
        _tzOffsetMin = Math.Clamp(offsetMinutes, -720, 840);
        Save();
    }

    public static void AdjustManualMinutes(Int32 deltaMinutes)
    {
        EnsureLoaded();
        _manualOffsetMin += deltaMinutes;
        Save();
    }

    public static void ForceReload()
    {
        _lastLoadMs = -10000;
        EnsureLoaded();
    }

    private static void EnsureLoaded()
    {
        Int64 now = Environment.TickCount64;
        if (now - _lastLoadMs < 2000) return;
        _lastLoadMs = now;
        try
        {
            if (!File.Exists(StorePath)) return;
            String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                Int32 eq = lines[i].IndexOf('=');
                if (eq <= 0) continue;
                String k = lines[i][..eq].Trim();
                String v = lines[i][(eq + 1)..].Trim();
                if (k == "tz_min" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 tz)) _tzOffsetMin = tz;
                else if (k == "use_24h") _use24Hour = v != "0";
                else if (k == "manual_min" && Int32.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 mm)) _manualOffsetMin = mm;
            }
        }
        catch { }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText(StorePath, $"tz_min={_tzOffsetMin}\nuse_24h={(_use24Hour ? 1 : 0)}\nmanual_min={_manualOffsetMin}\n");
        }
        catch { }
    }
}

/// <summary>
/// Persisted variable-length lock screen PIN store using salted iterated SHA-256
/// (/data/lumos/pin.hash) with zero length disclosure and constant-time verification.
/// </summary>
public static class LumosPasscodeStore
{
    public const Int32 MinPinLength = 4;
    public const Int32 MaxPinLength = 16;
    public const Int32 StretchIterations = 10_000;
    public const String HashPrefix = "lumos-sha256-v1";

    private const String PinHashPath = "/data/lumos/pin.hash";
    private const String LegacyPinPath = "/data/lumos/pin_code";

    public static Boolean IsValidPin(String? pin)
    {
        if (String.IsNullOrEmpty(pin) || pin.Length < MinPinLength || pin.Length > MaxPinLength)
        {
            return false;
        }

        for (Int32 i = 0; i < pin.Length; i++)
        {
            Char c = pin[i];
            if (c < '0' || c > '9') return false;
        }

        return true;
    }

    public static String ComputeHashRecord(String pin, ReadOnlySpan<Byte> salt)
    {
        if (!IsValidPin(pin)) throw new ArgumentException("PIN must be 4 to 16 ASCII digits.", nameof(pin));
        if (salt.Length != 16) throw new ArgumentException("Salt must be exactly 16 bytes.", nameof(salt));

        String saltHex = Convert.ToHexString(salt).ToLowerInvariant();
        Byte[] digest = DeriveDigest(pin, saltHex, salt);
        String digestHex = Convert.ToHexString(digest).ToLowerInvariant();
        return $"{HashPrefix}:{saltHex}:{digestHex}";
    }

    public static Boolean VerifyPinAgainstHashRecord(String? candidate, String? hashRecord)
    {
        if (!IsValidPin(candidate) || String.IsNullOrWhiteSpace(hashRecord))
        {
            return false;
        }

        String[] parts = hashRecord.Trim().Split(':');
        if (parts.Length != 3 ||
            !String.Equals(parts[0], HashPrefix, StringComparison.Ordinal) ||
            parts[1].Length != 32 ||
            parts[2].Length != 64)
        {
            return false;
        }

        Byte[] saltBytes;
        Byte[] expectedDigest;
        try
        {
            saltBytes = Convert.FromHexString(parts[1]);
            expectedDigest = Convert.FromHexString(parts[2]);
        }
        catch
        {
            return false;
        }

        if (saltBytes.Length != 16 || expectedDigest.Length != 32)
        {
            return false;
        }

        String saltHexLower = parts[1].ToLowerInvariant();
        Byte[] computed = DeriveDigest(candidate!, saltHexLower, saltBytes);
        return CryptographicOperations.FixedTimeEquals(computed, expectedDigest);
    }

    private static Byte[] DeriveDigest(String pin, String saltHexLower, ReadOnlySpan<Byte> saltBytes)
    {
        Byte[] initial = Encoding.UTF8.GetBytes($"{saltHexLower}:{pin}");
        Byte[] digest = SHA256.HashData(initial);
        Array.Clear(initial);

        Byte[] block = new Byte[48];
        saltBytes.CopyTo(block.AsSpan(32, 16));
        for (Int32 i = 1; i < StretchIterations; i++)
        {
            Buffer.BlockCopy(digest, 0, block, 0, 32);
            SHA256.HashData(block, digest);
        }

        Array.Clear(block);
        return digest;
    }

    public static void EnsureMigrated()
    {
        try
        {
            if (File.Exists(PinHashPath))
            {
                if (File.Exists(LegacyPinPath))
                {
                    try { File.Delete(LegacyPinPath); } catch { }
                }

                return;
            }

            if (!File.Exists(LegacyPinPath)) return;
            String raw = File.ReadAllText(LegacyPinPath, Encoding.UTF8).Trim();
            if (IsValidPin(raw))
            {
                SavePin(raw);
            }
            else
            {
                try { File.Delete(LegacyPinPath); } catch { }
            }
        }
        catch { }
    }

    public static Boolean HasPin()
    {
        EnsureMigrated();
        try
        {
            if (!File.Exists(PinHashPath)) return false;
            String rec = File.ReadAllText(PinHashPath, Encoding.UTF8).Trim();
            return rec.StartsWith(HashPrefix + ":", StringComparison.Ordinal) && rec.Length >= 110;
        }
        catch
        {
            return false;
        }
    }

    public static Boolean VerifyPin(String? candidate)
    {
        EnsureMigrated();
        if (!IsValidPin(candidate)) return false;
        try
        {
            if (!File.Exists(PinHashPath)) return false;
            String rec = File.ReadAllText(PinHashPath, Encoding.UTF8).Trim();
            return VerifyPinAgainstHashRecord(candidate, rec);
        }
        catch
        {
            return false;
        }
    }

    public static void SavePin(String pin)
    {
        String trimmed = (pin ?? String.Empty).Trim();
        if (!IsValidPin(trimmed)) return;
        try
        {
            Directory.CreateDirectory("/data/lumos");
            Byte[] salt = RandomNumberGenerator.GetBytes(16);
            String record = ComputeHashRecord(trimmed, salt) + "\n";
            Array.Clear(salt);

            String tmpPath = PinHashPath + ".tmp";
            File.WriteAllText(tmpPath, record, Encoding.ASCII);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(tmpPath, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
            }

            File.Move(tmpPath, PinHashPath, overwrite: true);
            if (File.Exists(LegacyPinPath))
            {
                try { File.Delete(LegacyPinPath); } catch { }
            }
        }
        catch { }
    }

    public static void SavePasscode(String pin) => SavePin(pin);
}

/// <summary>
/// Lock screen grace period and failed-attempt backoff rules.
/// </summary>
public static class LumosLockPolicy
{
    public static readonly Int32[] AllowedGraceSeconds = [0, 30, 60, 180, 300];

    public static Int32 NormalizeGraceSeconds(Int32 seconds)
    {
        if (seconds <= 0) return 0;
        if (seconds <= 30) return 30;
        if (seconds <= 60) return 60;
        if (seconds <= 180) return 180;
        return 300;
    }

    public static String FormatGraceLabel(Int32 seconds)
    {
        return NormalizeGraceSeconds(seconds) switch
        {
            0 => "Every time",
            30 => "30 seconds",
            60 => "1 minute",
            180 => "3 minutes",
            _ => "5 minutes"
        };
    }

    public static Int64 ComputeBackoffSeconds(Int32 consecutiveFailures)
    {
        // 1st wrong: 0, 2nd wrong: 0, 3rd wrong: 1 min (60s),
        // 4th: 5 min (300s), 5th: 10 min, 6th: 20 min, 7th: 40 min, 8th: 80 min, doubling continuously.
        if (consecutiveFailures <= 2) return 0;
        if (consecutiveFailures == 3) return 60;
        Int32 shift = Math.Min(consecutiveFailures - 4, 24);
        return 300L << shift;
    }

    public static String FormatWaitDuration(Int64 seconds)
    {
        if (seconds <= 0) return "0s";
        if (seconds < 60) return $"{seconds}s";
        if (seconds < 3600)
        {
            Int64 mins = seconds / 60;
            Int64 remS = seconds % 60;
            return $"{mins}m {remS:00}s";
        }

        Int64 totalMins = (seconds + 59) / 60;
        Int64 hours = totalMins / 60;
        Int64 remM = totalMins % 60;
        return remM > 0 ? $"{hours}h {remM}m" : $"{hours}h";
    }
}

/// <summary>
/// Shared failed-attempt counter and lockout timer synchronized across touch screen
/// and USB unlock interfaces (/run/lumos-pin-attempts + persistent /data/lumos/pin_fail_count).
/// Always resets to zero on any valid unlock from any interface.
/// </summary>
public static class LumosPinAttemptTracker
{
    public const String RuntimeAttemptsPath = "/run/lumos-pin-attempts";
    public const String PersistentFailCountPath = "/data/lumos/pin_fail_count";

    public static Int64 CurrentMonotonicSeconds() => Environment.TickCount64 / 1000L;

    public static (Int32 Fails, Int64 CooldownRemainingSeconds) GetStatus()
    {
        if (OperatingSystem.IsWindows()) return (0, 0);
        Int64 nowSec = CurrentMonotonicSeconds();
        if (TryReadRuntime(out Int32 fails, out Int64 untilSec))
        {
            Int64 rem = untilSec > nowSec ? (untilSec - nowSec) : 0;
            return (fails, rem);
        }

        Int32 persisted = ReadPersistedFailCount();
        if (persisted > 0)
        {
            Int64 backoff = LumosLockPolicy.ComputeBackoffSeconds(persisted);
            Int64 until = backoff > 0 ? nowSec + backoff : 0;
            WriteRuntime(persisted, until);
            return (persisted, backoff);
        }

        return (0, 0);
    }

    public static (Int32 Fails, Int64 BackoffSeconds) RecordWrongAttempt()
    {
        Int64 nowSec = CurrentMonotonicSeconds();
        (Int32 curFails, _) = GetStatus();
        Int32 nextFails = curFails + 1;
        Int64 backoff = LumosLockPolicy.ComputeBackoffSeconds(nextFails);
        Int64 until = backoff > 0 ? nowSec + backoff : 0;
        if (!OperatingSystem.IsWindows())
        {
            WriteRuntime(nextFails, until);
            WritePersistedFailCount(nextFails);
        }

        return (nextFails, backoff);
    }

    public static void Reset()
    {
        if (OperatingSystem.IsWindows()) return;
        try { if (File.Exists(RuntimeAttemptsPath)) File.Delete(RuntimeAttemptsPath); } catch { }
        try { if (File.Exists(PersistentFailCountPath)) File.Delete(PersistentFailCountPath); } catch { }
        try { if (File.Exists("/run/wpo-usb-auth-fail")) File.Delete("/run/wpo-usb-auth-fail"); } catch { }
    }

    private static Boolean TryReadRuntime(out Int32 fails, out Int64 untilSec)
    {
        fails = 0;
        untilSec = 0;
        try
        {
            if (!File.Exists(RuntimeAttemptsPath)) return false;
            String raw = File.ReadAllText(RuntimeAttemptsPath, Encoding.ASCII).Trim();
            String[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 &&
                Int32.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 f) &&
                Int64.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int64 u))
            {
                fails = Math.Max(0, f);
                untilSec = Math.Max(0, u);
                return true;
            }
        }
        catch { }

        return false;
    }

    private static void WriteRuntime(Int32 fails, Int64 untilSec)
    {
        try
        {
            if (!Directory.Exists("/run")) return;
            String tmp = RuntimeAttemptsPath + ".tmp";
            File.WriteAllText(tmp, $"{fails} {untilSec}\n", Encoding.ASCII);
            File.Move(tmp, RuntimeAttemptsPath, overwrite: true);
        }
        catch { }
    }

    private static Int32 ReadPersistedFailCount()
    {
        try
        {
            if (!File.Exists(PersistentFailCountPath)) return 0;
            String raw = File.ReadAllText(PersistentFailCountPath, Encoding.ASCII).Trim();
            if (Int32.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 f) && f > 0)
            {
                return f;
            }
        }
        catch { }

        return 0;
    }

    private static void WritePersistedFailCount(Int32 fails)
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            String tmp = PersistentFailCountPath + ".tmp";
            File.WriteAllText(tmp, $"{fails}\n", Encoding.ASCII);
            File.Move(tmp, PersistentFailCountPath, overwrite: true);
        }
        catch { }
    }
}

/// <summary>
/// Generic OS USB security gate: disables USB Mass Storage and revokes USB host
/// control access while PIN-locked, and synchronizes silent unlock events from USB.
/// </summary>
public static class LumosUsbSecurityGate
{
    public const String UsbUnlockedMarkerPath = "/run/lumos-usb-unlocked";
    public const String UsbUnlockEventPath = "/run/lumos-usb-unlock-event";
    public const String LockStatePath = "/run/lumos-lock-state";
    private const String UsbMassStorageImagePath = "/data/wpo-usb-drive.img";
    private const String UsbMassStorageStatusPath = "/run/wpo-usb-ms.txt";
    private const String UsbGadgetRoot = "/sys/kernel/config/usb_gadget";

    public static Boolean IsUsbUnlockedMarkerPresent()
    {
        try { return File.Exists(UsbUnlockedMarkerPath); }
        catch { return false; }
    }

    public static Boolean TryConsumeUsbUnlockEvent()
    {
        try
        {
            if (!File.Exists(UsbUnlockEventPath)) return false;
            try { File.Delete(UsbUnlockEventPath); } catch { }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void SetUsbAccessAllowed(Boolean allowed)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            if (Directory.Exists("/run"))
            {
                if (allowed)
                {
                    File.WriteAllText(UsbUnlockedMarkerPath, "1\n", Encoding.ASCII);
                }
                else if (File.Exists(UsbUnlockedMarkerPath))
                {
                    File.Delete(UsbUnlockedMarkerPath);
                }
            }
        }
        catch { }

        UpdateMassStorageLun(allowed);
    }

    private static void UpdateMassStorageLun(Boolean attach)
    {
        try
        {
            if (!Directory.Exists(UsbGadgetRoot)) return;
            Boolean hasImage = File.Exists(UsbMassStorageImagePath);
            String desired = (attach && hasImage) ? UsbMassStorageImagePath : String.Empty;
            Boolean updatedAny = false;

            foreach (String gadgetDir in Directory.EnumerateDirectories(UsbGadgetRoot))
            {
                String funcsDir = Path.Combine(gadgetDir, "functions");
                if (!Directory.Exists(funcsDir)) continue;
                foreach (String fnDir in Directory.EnumerateDirectories(funcsDir, "mass_storage.*"))
                {
                    String lunFile = Path.Combine(fnDir, "lun.0", "file");
                    if (!File.Exists(lunFile)) continue;
                    String current = String.Empty;
                    try { current = File.ReadAllText(lunFile, Encoding.UTF8).Trim(); } catch { }
                    if (!String.Equals(current, desired, StringComparison.Ordinal))
                    {
                        try
                        {
                            File.WriteAllText(lunFile, desired.Length > 0 ? desired + "\n" : "\n", Encoding.ASCII);
                            updatedAny = true;
                        }
                        catch { }
                    }
                    else
                    {
                        updatedAny = true;
                    }
                }
            }

            if (updatedAny && Directory.Exists("/run"))
            {
                String status = attach
                    ? (hasImage ? $"ON ({UsbMassStorageImagePath})\n" : "OFF (no image)\n")
                    : "LOCKED\n";
                try { File.WriteAllText(UsbMassStorageStatusPath, status, Encoding.ASCII); } catch { }
            }
        }
        catch { }
    }

    public static void PublishLockState(
        Boolean pinEnabled,
        Boolean isLocked,
        Boolean pinRequired,
        Boolean usbUnlocked,
        Boolean screenOn,
        Int64 graceRemainingSec)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            if (!Directory.Exists("/run")) return;
            String body =
                $"pin_enabled={(pinEnabled ? 1 : 0)}\n" +
                $"locked={(isLocked ? 1 : 0)}\n" +
                $"pin_required={(pinRequired ? 1 : 0)}\n" +
                $"usb_unlocked={(usbUnlocked ? 1 : 0)}\n" +
                $"screen_on={(screenOn ? 1 : 0)}\n" +
                $"grace_remaining_sec={Math.Max(0, graceRemainingSec)}\n";
            String tmp = LockStatePath + ".tmp";
            File.WriteAllText(tmp, body, Encoding.ASCII);
            File.Move(tmp, LockStatePath, overwrite: true);
        }
        catch { }
    }
}

/// <summary>
/// Persisted alarms store (/data/lumos/alarms.cfg) for Clock app.
/// </summary>
public static class LumosAlarmStore
{
    private const String StorePath = "/data/lumos/alarms.cfg";

    public static List<LumosAlarmItem> Load()
    {
        List<LumosAlarmItem> list = [];
        try
        {
            if (File.Exists(StorePath))
            {
                String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length; i++)
                {
                    String[] p = lines[i].Split('|');
                    if (p.Length >= 5 &&
                        Int32.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 hh) &&
                        Int32.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out Int32 mm))
                    {
                        list.Add(new LumosAlarmItem(p[0], Math.Clamp(hh, 0, 23), Math.Clamp(mm, 0, 59), p[3], p[4] == "1"));
                    }
                }
            }
        }
        catch { }

        if (list.Count == 0)
        {
            list.Add(new LumosAlarmItem("al-1", 7, 30, "Morning", false));
        }

        return list;
    }

    public static void Save(List<LumosAlarmItem> items)
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            for (Int32 i = 0; i < items.Count; i++)
            {
                LumosAlarmItem a = items[i];
                sb.Append(a.Id).Append('|')
                  .Append(a.Hour).Append('|')
                  .Append(a.Minute).Append('|')
                  .Append(a.Label.Replace('|', ' ')).Append('|')
                  .Append(a.Enabled ? "1" : "0").Append('\n');
            }

            File.WriteAllText(StorePath, sb.ToString());
        }
        catch { }
    }
}

/// <summary>
/// Persisted Quick Actions catalog &amp; user pin/reorder store (/data/lumos/quick_actions.cfg).
/// </summary>
public sealed class LumosQuickActionStore
{
    public const Int32 MaxPinned = 18;
    private const String StorePath = "/data/lumos/quick_actions.cfg";

    public static readonly IReadOnlyList<QuickActionDescriptor> Catalog =
    [
        new("wifi",       "Wi-Fi",         "Connectivity", LumuiDesignTokens.Glyphs.Wifi,        "settings:wifi"),
        new("bluetooth",  "Bluetooth",     "Connectivity", LumuiDesignTokens.Glyphs.Bluetooth,   "settings:bluetooth"),
        new("location",   "Location",      "Connectivity", LumuiDesignTokens.Glyphs.LocationDot, "settings:location"),
        new("brightness", "Brightness",    "Display",      LumuiDesignTokens.Glyphs.Sun,         "settings:display"),
        new("auto_rotate","Auto-rotate",   "Display",      LumuiDesignTokens.Glyphs.Refresh,    "settings:display"),
        new("torch",      "Flashlight",    "Utility",      LumuiDesignTokens.Glyphs.Bolt,       null),
        new("audio_out",  "Audio output",  "Sound",        LumuiDesignTokens.Glyphs.VolumeHigh, "settings:sound"),
        new("dark",       "Appearance",    "Display",      LumuiDesignTokens.Glyphs.Moon,       "settings:personalization"),
        new("cap_glow",   "Key glow",      "Display",      LumuiDesignTokens.Glyphs.Lightbulb,  "settings:display"),
        new("saver",      "Battery saver", "Power",        LumuiDesignTokens.Glyphs.Leaf,       "settings:battery"),
        new("nav_bar",    "Nav bar",       "Navigation",   LumuiDesignTokens.Glyphs.Bars,       "settings:navigation"),
        new("lock",       "Lock",          "Power",        LumuiDesignTokens.Glyphs.Lock,       "settings:lockscreen"),
        new("settings",   "Personalize",   "Shortcut",     LumuiDesignTokens.Glyphs.Palette,    "settings:personalization"),
        new("camera",     "Camera",        "Shortcut",     LumuiDesignTokens.Glyphs.Camera,     null),
        new("browser",    "Browser",       "Shortcut",     LumuiDesignTokens.Glyphs.Globe,      null),
        new("music",      "Music",         "Shortcut",     LumuiDesignTokens.Glyphs.Music,      null),
        new("compass",    "Compass",       "Utility",      LumuiDesignTokens.Glyphs.Compass,    null),
        new("recorder",   "Recorder",      "Utility",      LumuiDesignTokens.Glyphs.Microphone, null),
        new("calculator", "Calculator",    "Utility",      LumuiDesignTokens.Glyphs.Calculator, null),
        new("notes",      "Notes",         "Utility",      LumuiDesignTokens.Glyphs.StickyNote, null),
        new("clock",      "Clock",         "Utility",      LumuiDesignTokens.Glyphs.Clock,      "settings:language"),
        new("battery",    "Battery",       "Power",        LumuiDesignTokens.Glyphs.BatteryFull,"settings:battery")
    ];

    private static readonly String[] DefaultPins =
    [
        "wifi", "bluetooth", "location", "brightness", "auto_rotate", "torch", "audio_out", "dark", "saver"
    ];

    private static readonly String[] LegacyDefaultPins =
    [
        "wifi", "bluetooth", "brightness", "auto_rotate", "torch", "audio_out", "dark", "saver", "camera"
    ];

    private readonly List<String> _pinned = [];

    public IReadOnlyList<String> PinnedIds => _pinned;

    public LumosQuickActionStore()
    {
        Load();
    }

    public static QuickActionDescriptor? Find(String id)
    {
        for (Int32 i = 0; i < Catalog.Count; i++)
        {
            if (Catalog[i].Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                return Catalog[i];
            }
        }

        return null;
    }

    public Boolean IsPinned(String id)
    {
        for (Int32 i = 0; i < _pinned.Count; i++)
        {
            if (_pinned[i].Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public void Load()
    {
        _pinned.Clear();
        try
        {
            if (File.Exists(StorePath))
            {
                String[] lines = File.ReadAllLines(StorePath, Encoding.UTF8);
                for (Int32 i = 0; i < lines.Length && _pinned.Count < MaxPinned; i++)
                {
                    String id = lines[i].Trim().ToLowerInvariant();
                    if (Find(id) is not null && !IsPinned(id))
                    {
                        _pinned.Add(id);
                    }
                }
            }
        }
        catch { }

        if (_pinned.Count == 0)
        {
            _pinned.AddRange(DefaultPins);
        }
        else if (_pinned.Count == LegacyDefaultPins.Length &&
                 _pinned.SequenceEqual(LegacyDefaultPins, StringComparer.OrdinalIgnoreCase))
        {
            _pinned.Clear();
            _pinned.AddRange(DefaultPins);
            Save();
        }
    }

    public Boolean TogglePin(String id)
    {
        String norm = id.Trim().ToLowerInvariant();
        if (Find(norm) is null) return false;

        Int32 idx = _pinned.FindIndex(x => x.Equals(norm, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            if (_pinned.Count <= 1) return false;
            _pinned.RemoveAt(idx);
            Save();
            return true;
        }

        if (_pinned.Count >= MaxPinned) return false;
        _pinned.Add(norm);
        Save();
        return true;
    }

    public void MovePinned(String id, Int32 delta)
    {
        Int32 idx = _pinned.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;
        Int32 next = Math.Clamp(idx + delta, 0, _pinned.Count - 1);
        MovePinnedToIndex(id, next);
    }

    public Boolean MovePinnedToIndex(String id, Int32 targetIndex)
    {
        Int32 idx = _pinned.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        Int32 next = Math.Clamp(targetIndex, 0, _pinned.Count - 1);
        if (next == idx) return false;
        String item = _pinned[idx];
        _pinned.RemoveAt(idx);
        _pinned.Insert(next, item);
        Save();
        return true;
    }

    public Boolean Unpin(String id)
    {
        Int32 idx = _pinned.FindIndex(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0 || _pinned.Count <= 1) return false;
        _pinned.RemoveAt(idx);
        Save();
        return true;
    }

    public void ResetDefaults()
    {
        _pinned.Clear();
        _pinned.AddRange(DefaultPins);
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllLines(StorePath, _pinned);
        }
        catch { }
    }
}

/// <summary>
/// Persisted clean Timeline notification &amp; activity store (/data/lumos/timeline_events.cfg).
/// </summary>
public static class LumosTimelineStore
{
    private const String EventsPath = "/data/lumos/timeline_events.cfg";
    private const String WelcomeDismissedPath = "/data/lumos/welcome_dismissed";

    public static Boolean IsWelcomeDismissed()
    {
        try { return File.Exists(WelcomeDismissedPath); } catch { return false; }
    }

    public static void DismissWelcome()
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            File.WriteAllText(WelcomeDismissedPath, "1\n");
        }
        catch { }
    }

    public static void AppendEvent(String appId, String appName, String title, String body)
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            List<StoredTimelineEvent> existing = LoadEvents();
            String id = $"ev-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            String timeStr = LumosClockSettings.FormatTime(LumosClockSettings.GetLocalNow());
            existing.Insert(0, new StoredTimelineEvent(
                id, "RECENT", appId, appName, timeStr,
                Sanitize(title), Sanitize(body), IsUnread: true));
            while (existing.Count > 12) existing.RemoveAt(existing.Count - 1);
            SaveEvents(existing);
        }
        catch { }
    }

    public static List<StoredTimelineEvent> LoadEvents()
    {
        List<StoredTimelineEvent> list = [];
        try
        {
            if (!File.Exists(EventsPath)) return list;
            String[] lines = File.ReadAllLines(EventsPath, Encoding.UTF8);
            for (Int32 i = 0; i < lines.Length; i++)
            {
                String[] parts = lines[i].Split('|');
                if (parts.Length >= 7)
                {
                    list.Add(new StoredTimelineEvent(
                        parts[0], parts[1], parts[2], parts[3],
                        parts[4], parts[5], parts[6],
                        parts.Length >= 8 && parts[7] == "1"));
                }
            }
        }
        catch { }

        return list;
    }

    public static void RemoveEvent(String id)
    {
        if (String.Equals(id, "welcome", StringComparison.OrdinalIgnoreCase))
        {
            DismissWelcome();
            return;
        }

        List<StoredTimelineEvent> list = LoadEvents();
        if (list.RemoveAll(e => e.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) > 0)
        {
            SaveEvents(list);
        }
    }

    public static void ClearAll()
    {
        DismissWelcome();
        SaveEvents([]);
    }

    private static void SaveEvents(List<StoredTimelineEvent> list)
    {
        try
        {
            Directory.CreateDirectory("/data/lumos");
            StringBuilder sb = new();
            for (Int32 i = 0; i < list.Count; i++)
            {
                StoredTimelineEvent e = list[i];
                sb.Append(e.Id).Append('|')
                  .Append(e.Section).Append('|')
                  .Append(e.AppId).Append('|')
                  .Append(e.AppName).Append('|')
                  .Append(e.TimeLabel).Append('|')
                  .Append(Sanitize(e.Title)).Append('|')
                  .Append(Sanitize(e.Body)).Append('|')
                  .Append(e.IsUnread ? "1" : "0").Append('\n');
            }

            File.WriteAllText(EventsPath, sb.ToString());
        }
        catch { }
    }

    private static String Sanitize(String s) => s.Replace('|', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
}
