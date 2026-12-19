namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class QolSettingsOverlay {
    private enum RecorderSettingsSection { Automatic, DeathReplay, Quality, Storage, Controls, Library }

    private enum SettingKind {
        Toggle,
        Range,
        Enum,
        Text,
        Action,
        Status
    }

    private enum CloseDestination {
        None,
        PauseMenu,
        Game
    }

    private sealed record SettingsTab(
        string Title,
        string Icon,
        List<SettingRow> Rows,
        bool RecorderPage = false,
        bool ProfilerPage = false
    );

    private sealed class SettingRow {
        public string Label { get; }
        public SettingKind Kind { get; }
        public Func<string> Value { get; }
        public Action<int>? Change { get; }
        public Func<bool>? IsVisible { get; set; }
        public Func<bool>? IsEnabled { get; }
        public Func<bool>? ToggleValue { get; }
        public bool HighlightWhenOn { get; }
        public Func<float>? Normalized { get; }
        public Action<float>? SetNormalized { get; }
        public IReadOnlyList<string>? Options { get; }
        public Func<int>? SelectedOption { get; }
        public Action<int>? SelectOption { get; }
        public Func<string>? EditValue { get; }
        public Func<string, bool>? CommitEdit { get; }
        public bool NumericInput { get; }
        public string? Placeholder { get; }
        public int MaxInputLength { get; }
        public float FocusAnimation { get; set; }
        public float HoverAnimation { get; set; }
        public float ToggleAnimation { get; set; }
        public float SliderAnimation { get; set; }
        public float Pulse { get; set; }

        public SettingRow(
            string label,
            SettingKind kind,
            Func<string> value,
            Action<int>? change = null,
            Func<bool>? isEnabled = null,
            Func<bool>? toggleValue = null,
            bool highlightWhenOn = false,
            Func<float>? normalized = null,
            Action<float>? setNormalized = null,
            IReadOnlyList<string>? options = null,
            Func<int>? selectedOption = null,
            Action<int>? selectOption = null,
            Func<string>? editValue = null,
            Func<string, bool>? commitEdit = null,
            bool numericInput = false,
            string? placeholder = null,
            int maxInputLength = 120
        ) {
            Label = label;
            Kind = kind;
            Value = value;
            Change = change;
            IsEnabled = isEnabled;
            ToggleValue = toggleValue;
            HighlightWhenOn = highlightWhenOn;
            Normalized = normalized;
            SetNormalized = setNormalized;
            Options = options;
            SelectedOption = selectedOption;
            SelectOption = selectOption;
            EditValue = editValue;
            CommitEdit = commitEdit;
            NumericInput = numericInput;
            Placeholder = placeholder;
            MaxInputLength = maxInputLength;
        }

        public bool Enabled() => IsEnabled?.Invoke() ?? true;

        public void InitializeVisuals() {
            ToggleAnimation = ToggleValue?.Invoke() == true ? 1f : 0f;
            SliderAnimation = Normalized?.Invoke() ?? 0f;
        }
    }

    private readonly record struct OverlayLayout(
        MaterialRect Panel,
        MaterialRect Header,
        MaterialRect Navigation,
        MaterialRect NavigationItems,
        MaterialRect Body,
        MaterialRect ContentHeader,
        MaterialRect Rows
    ) {
        public const float NavigationHeaderHeight = 64f;

        public static OverlayLayout Create(float transition) {
            MaterialSplitPageLayout page = MaterialSplitPageLayout.Create(transition);
            return new OverlayLayout(page.Frame, page.Header, page.Navigation,
                page.NavigationItems(NavigationHeaderHeight), page.Content, page.ContentHeader,
                page.ContentBody);
        }

        public MaterialRect Tab(int index, int count) {
            _ = count;
            return MaterialSplitPageLayout.Tab(NavigationItems, index);
        }

        public MaterialRect Row(int index, float scrollOffset) {
            int column = index % Columns;
            int band = index / Columns;
            float width = (Rows.Width - RowGap) / Columns;
            return new MaterialRect(
                Rows.X + column * (width + RowGap),
                Rows.Y + band * (RowHeight + RowGap) - scrollOffset,
                width,
                RowHeight
            );
        }
    }
}
