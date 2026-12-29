using System.Reflection;
using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialModOptions {

    private sealed class ModTab(string id, string title, string version, List<TextMenu.Item> items,
        bool pinnable) {
        public string Id { get; } = id;
        public string Title { get; } = title;
        public string Version { get; } = version;
        public List<TextMenu.Item> Items { get; } = items;
        public string Icon { get; } = ResolveTabIcon(id, title);
        public int AccentIndex { get; } = (int)(StableHash(id) % (uint)TabAccentSeeds.Length);
        public bool Pinnable { get; } = pinnable;
        public int Selection { get; set; } = -1;
    }

    private readonly record struct TabVisual(string Icon, Color Accent);

    private sealed class StringSettingEntry(
        string displayName,
        TextMenu.Item item,
        Func<string> getter,
        Action<string> setter,
        int minLength,
        int maxLength,
        Action<bool>? onExit
    ) {
        public string DisplayName { get; } = displayName;
        public TextMenu.Item Item { get; } = item;
        public Func<string> Getter { get; } = getter;
        public Action<string> Setter { get; } = setter;
        public int MinLength { get; } = minLength;
        public int MaxLength { get; } = maxLength;
        public Action<bool>? DefaultExit { get; set; } = onExit;
        public Action<bool>? OnExit { get; set; } = onExit;

        public string Value() => Getter();
    }

    private readonly record struct OptionSnapshot(
        string Label,
        OptionKind Kind,
        int Index,
        List<string> Options,
        List<object> Entries,
        FieldInfo IndexField,
        FieldInfo? PreviousIndexField,
        FieldInfo? ChangeField
    );

    private sealed class OptionMetadata {
        public bool Valid;
        public FieldInfo? LabelField;
        public FieldInfo? IndexField;
        public FieldInfo? PreviousIndexField;
        public FieldInfo? ValuesField;
        public FieldInfo? ChangeField;
        public Delegate? Change;
        public OptionKind Kind;
        public readonly List<string> Labels = [];
        public readonly List<object> Entries = [];
    }

    private readonly record struct IntSliderSnapshot(
        string Label,
        int Value,
        int Minimum,
        int Maximum
    );

    private readonly record struct RowEntry(
        TextMenu.Item Item,
        TextMenuExt.SubHeaderExt? Description
    );

    private readonly record struct RowPlacement(
        TextMenu.Item Item,
        TextMenuExt.SubHeaderExt? Description,
        MaterialRect Rect
    );

    private sealed class SubpageEntry(TextMenu.Item container) {
        public TextMenu.Item Container { get; } = container;
        public int Selection { get; set; } = -1;
        public MaterialScrollController Scroll { get; } = new();
        public TextEditBuffer Search { get; } = new("", SearchTextLimit);
    }

    private sealed class PendingReturn(Oui source, List<SubpageFrameSnapshot>? frames) {
        public Oui Source { get; } = source;
        public List<SubpageFrameSnapshot>? Frames { get; } = frames;
    }

    private readonly record struct SubpageFrameSnapshot(
        int ContainerIndex,
        string? ContainerLabel,
        int? OptionMenuIndex,
        int Selection,
        float ScrollOffset,
        string SearchText
    );

    private sealed class DescriptionOverlayState(
        TextMenu.Item owner, TextMenuExt.SubHeaderExt description, List<string> lines) {
        public TextMenu.Item Owner { get; } = owner;
        public TextMenuExt.SubHeaderExt Description { get; } = description;
        public List<string> Lines { get; } = lines;
        public MaterialScrollController Scroll { get; } = new();
    }

    private enum CloseDestination {
        None,
        PauseMenu,
        Game
    }

    private enum SearchTarget {
        None,
        Tabs,
        Settings,
        Subpage
    }

    private readonly record struct ModOptionsLayout(
        MaterialRect Frame,
        MaterialRect Header,
        MaterialRect Navigation,
        MaterialRect TabSearch,
        MaterialRect NavigationItems,
        MaterialRect Content,
        MaterialRect ContentHeader,
        MaterialRect SettingSearch,
        MaterialRect Rows
    ) {
        public static ModOptionsLayout Create(float transition) {
            MaterialSplitPageLayout page = MaterialSplitPageLayout.Create(transition);
            MaterialRect tabSearch = new(
                page.Navigation.X + 12f,
                page.Navigation.Y + 14f,
                page.Navigation.Width - 24f,
                52f
            );
            MaterialRect navigationItems = page.NavigationItems(116f);
            MaterialRect contentHeader = page.ContentHeader;
            MaterialRect settingSearch = new(
                contentHeader.Right - 430f,
                contentHeader.Center.Y - 23f,
                430f,
                46f
            );
            return new ModOptionsLayout(page.Frame, page.Header, page.Navigation, tabSearch,
                navigationItems, page.Content, contentHeader, settingSearch, page.ContentBody);
        }

        public MaterialRect Tab(int index, float scrollOffset) =>
            MaterialSplitPageLayout.Tab(NavigationItems, index, scrollOffset);

        public MaterialRect SubpageBack => new(
            ContentHeader.X,
            ContentHeader.Center.Y - 22f,
            116f,
            44f
        );

        public MaterialRect SubpageVariant => new(
            ContentHeader.Right - 340f,
            ContentHeader.Center.Y - 23f,
            340f,
            46f
        );

        public MaterialRect SubpageVariantArrow(bool left) {
            MaterialRect control = SubpageVariant;
            return new(left ? control.X : control.Right - 44f, control.Y, 44f, control.Height);
        }

        public MaterialRect SubpageSearch(bool hasVariant) => new(
            hasVariant ? SubpageVariant.X - 16f - 300f : ContentHeader.Right - 300f,
            ContentHeader.Center.Y - 23f,
            300f,
            46f
        );

        public MaterialRect DescriptionOverlayPanel => Content.Inset(18f, 18f, 18f, 18f);

        public MaterialRect DescriptionOverlayHeader => new(
            DescriptionOverlayPanel.X + 28f,
            DescriptionOverlayPanel.Y + 18f,
            DescriptionOverlayPanel.Width - 128f,
            56f
        );

        public MaterialRect DescriptionOverlayClose => new(
            DescriptionOverlayPanel.Right - 68f,
            DescriptionOverlayPanel.Y + 22f,
            44f,
            44f
        );

        public MaterialRect DescriptionOverlayBody => new(
            DescriptionOverlayPanel.X + 32f,
            DescriptionOverlayHeader.Bottom + 12f,
            DescriptionOverlayPanel.Width - 64f,
            DescriptionOverlayPanel.Bottom - (DescriptionOverlayHeader.Bottom + 12f) - 26f
        );
    }
}
