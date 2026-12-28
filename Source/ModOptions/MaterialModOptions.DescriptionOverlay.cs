using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private static string DescriptionDetailsKey(TextMenu.Item owner) =>
        $"mod-options.row-description-details.{RuntimeHelpers.GetHashCode(owner)}";

    private void OpenDescriptionOverlay(TextMenu.Item owner, TextMenuExt.SubHeaderExt description) {
        if (descriptionOverlay is not null) CloseDescriptionOverlay(playSound: false);
        CloseDropdown(playSound: false);
        MaterialRect body = ModOptionsLayout.Create(0f).DescriptionOverlayBody;
        List<string> lines = MaterialTextUtil.WrapLines(description.Title,
            Math.Max(120f, body.Width - 16f), DescriptionOverlayScale, int.MaxValue);
        descriptionOverlay = new DescriptionOverlayState(owner, description, lines);
        ConsumeMenuButton(Input.MenuConfirm);
        ConsumeMenuButton(Input.MenuJournal);
        ConsumeMenuButton(Input.Pause);
        Audio.Play("event:/ui/main/button_select");
    }

    private void CloseDescriptionOverlay(bool playSound = true) {
        if (descriptionOverlay is null) return;
        descriptionOverlay = null;
        if (playSound) Audio.Play("event:/ui/main/button_back");
    }

    private void UpdateDescriptionOverlay(ModOptionsLayout layout) {
        DescriptionOverlayState? overlay = descriptionOverlay;
        if (overlay is null) return;
        MaterialRect panel = layout.DescriptionOverlayPanel;
        MaterialRect close = layout.DescriptionOverlayClose;
        MaterialRect body = layout.DescriptionOverlayBody;
        float maximum = DescriptionOverlayMaxScroll(overlay, layout);
        Vector2 mouse = MaterialTouch.Position;

        if (MaterialTouch.WheelDelta != 0 && body.Contains(mouse))
            overlay.Scroll.Scroll(-Math.Sign(MaterialTouch.WheelDelta) * 220f, maximum);
        bool up = Input.MenuUp.Check || MInput.Keyboard.Check(Keys.PageUp);
        bool down = Input.MenuDown.Check || MInput.Keyboard.Check(Keys.PageDown);
        if (up != down)
            overlay.Scroll.Scroll((down ? 1f : -1f) * 900f * Engine.RawDeltaTime, maximum);
        overlay.Scroll.Update(maximum);

        if (MaterialTouch.PressedLeftButton && close.Contains(mouse)) {
            CloseDescriptionOverlay();
            ConsumeSubpageInput();
            return;
        }
        if (MaterialTouch.PressedLeftButton && !panel.Contains(mouse)) {
            CloseDescriptionOverlay();
            ConsumeSubpageInput();
            return;
        }
        if (Input.MenuConfirm.Pressed
            || MInput.Keyboard.Pressed(Keys.Enter)
            || MInput.Keyboard.Pressed(Keys.Space)
            || Input.MenuCancel.Pressed
            || Input.ESC.Pressed
            || MInput.Keyboard.Pressed(Keys.Escape)
            || Input.Pause.Pressed) {
            CloseDescriptionOverlay();
            ConsumeSubpageInput();
            return;
        }
        ConsumeSubpageInput();
    }

    private void RenderDescriptionOverlay(ModOptionsLayout layout, MaterialPalette palette,
        float alpha) {
        DescriptionOverlayState? overlay = descriptionOverlay;
        if (overlay is null) return;
        MaterialRect panel = layout.DescriptionOverlayPanel;
        MaterialRect header = layout.DescriptionOverlayHeader;
        MaterialRect close = layout.DescriptionOverlayClose;
        MaterialRect body = layout.DescriptionOverlayBody;

        Draw.Rect(0f, 0f, ScreenWidth, ScreenHeight, Color.Black * (0.58f * alpha));
        MaterialUi.RoundedRect(panel.X, panel.Y + 10f, panel.Width, panel.Height, 30f,
            Color.Black * (0.30f * alpha));
        MaterialUi.RoundedRect(panel.X, panel.Y, panel.Width, panel.Height, 30f,
            palette.SurfaceHigh * alpha);
        MaterialUi.RoundedOutline(panel.X, panel.Y, panel.Width, panel.Height, 30f, 2f,
            palette.Outline * (0.72f * alpha));

        MaterialUiKit.Icon("info", new Vector2(header.X + 22f, header.Center.Y), 26f,
            palette.Primary, alpha, filled: true);
        string title = overlay.Owner is { } owner
            && TryGetLabel(owner, out string ownerLabel)
            && !string.IsNullOrWhiteSpace(ownerLabel)
            ? ownerLabel
            : UiText.Get("microblocks_qol_modoptions_description_title", "完整说明");
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(title, header.Width - 70f, 0.40f,
                UiFontWeight.Bold),
            new Vector2(header.X + 50f, header.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Title, palette.OnSurface, alpha, scaleOverride: 0.40f);

        MaterialUi.RoundedRect(close.X, close.Y, close.Width, close.Height, close.Height / 2f,
            palette.SurfaceHighest * (0.88f * alpha));
        motion.RenderStateLayer("mod-options.description.close", close, close.Height / 2f,
            palette.Primary, alpha);
        MaterialUiKit.Icon("close", close.Center, 20f, palette.OnSurfaceVariant, alpha, filled: true);
        MaterialUi.Line(new Vector2(panel.X + 28f, body.Y - 14f),
            new Vector2(panel.Right - 28f, body.Y - 14f), 1f, palette.Outline * (0.42f * alpha));

        Color textColor = overlay.Description.TextColor == Color.Gray
            ? palette.OnSurfaceVariant
            : Color.Lerp(overlay.Description.TextColor, Color.White, 0.2f);
        descriptionOverlayViewport.Render(body, () => {
            float top = body.Y + DescriptionOverlayPadding - overlay.Scroll.Offset;
            for (int index = 0; index < overlay.Lines.Count; index++) {
                float centerY = top + index * DescriptionOverlayLineHeight
                    + DescriptionOverlayLineHeight * 0.5f;
                if (centerY + DescriptionOverlayLineHeight * 0.5f < body.Y
                    || centerY - DescriptionOverlayLineHeight * 0.5f > body.Bottom) continue;
                MaterialUiKit.Text(overlay.Lines[index], new Vector2(body.X + 8f, centerY),
                    new Vector2(0f, 0.5f), MaterialTextRole.Body, textColor, alpha,
                    scaleOverride: DescriptionOverlayScale);
            }
        });

        float maximum = DescriptionOverlayMaxScroll(overlay, layout);
        if (maximum <= 0f) return;
        float ratio = body.Height / (body.Height + maximum);
        float thumbHeight = Math.Max(46f, body.Height * ratio);
        float travel = body.Height - thumbHeight;
        float thumbY = body.Y + overlay.Scroll.Offset / maximum * travel;
        MaterialUi.RoundedRect(body.Right + 8f, body.Y, 5f, body.Height, 2.5f,
            palette.Outline * (0.22f * alpha));
        MaterialUi.RoundedRect(body.Right + 8f, thumbY, 5f, thumbHeight, 2.5f,
            palette.Primary * (0.78f * alpha));
    }

    private void RenderDescriptionDetailsButton(MaterialRect rect, TextMenu.Item owner, Color accent,
        MaterialPalette palette, float alpha) {
        string key = DescriptionDetailsKey(owner);
        MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, 15f,
            palette.SurfaceHighest * (0.88f * alpha));
        MaterialUi.RoundedOutline(rect.X, rect.Y, rect.Width, rect.Height, 15f, 1f,
            palette.Outline * (alpha * 0.45f));
        motion.RenderStateLayer(key, rect, 15f, accent, alpha);
        MaterialUiKit.Icon("info", new Vector2(rect.X + 20f, rect.Center.Y), 16f,
            palette.OnSurfaceVariant, alpha);
        MTexture? glyph = owner.OnAltPressed is null
            ? Input.GuiButton(Input.MenuJournal, Input.PrefixMode.Latest)
            : null;
        float glyphScale = 0f;
        float glyphWidth = 0f;
        if (glyph is not null) {
            glyphScale = Math.Min(1f, 18f / Math.Max(1, glyph.Height));
            glyphWidth = glyph.Width * glyphScale;
        }
        MaterialUiKit.Text(MaterialTextUtil.Ellipsize(
                UiText.Get("microblocks_qol_modoptions_description_details", "查看完整说明"),
                rect.Width - 52f - (glyph is null ? 0f : glyphWidth + 10f), 0.25f, UiFontWeight.Bold),
            new Vector2(rect.X + 36f, rect.Center.Y), new Vector2(0f, 0.5f),
            MaterialTextRole.Label, palette.OnSurface, alpha, scaleOverride: 0.25f);
        glyph?.DrawJustified(new Vector2(rect.Right - 14f, rect.Center.Y), new Vector2(1f, 0.5f),
            Color.White * alpha, glyphScale);
    }
}
