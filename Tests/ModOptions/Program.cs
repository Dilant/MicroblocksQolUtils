using System.Reflection;
using System.Runtime.CompilerServices;
using Celeste;
using Celeste.Mod.MicroblocksQolUtils;

int assertions = 0;
void Check(bool condition, string message) {
    assertions++;
    if (!condition) throw new Exception(message);
}

List<object> Entries(params (string Label, int Value)[] pairs) =>
    pairs.Select(pair => (object)Tuple.Create(pair.Label, pair.Value)).ToList();

OptionShape Shape(bool isBool = false, bool isOnOff = false, bool isSlider = false,
    bool isIntOption = false) => new(isBool, isOnOff, isSlider, isIntOption);

foreach (string value in new[] {
             "0", "42", "-5", "+7", "1.5", "1,000", "1e3", "1x", "2×", "80%", "10 fps", "1.5 ms"
         }) {
    Check(OptionRules.LooksNumeric(value), $"expected a numeric label: \"{value}\"");
}
foreach (string value in new[] {
             "", " ", "-", "+", "1.2.3", "1 (recommended)", "1280×720", "low", "NaN", "Infinity"
         }) {
    Check(!OptionRules.LooksNumeric(value), $"expected a non-numeric label: \"{value}\"");
}

Check(OptionRules.EntryValue(Tuple.Create("label", 7)) is 7, "EntryValue should read Item2");

Check(OptionRules.Classify(Shape(isBool: true, isOnOff: true), null, ["开", "关"], [])
        == OptionKind.Switch,
    "OnOff should always be a switch");
Check(OptionRules.Classify(Shape(isBool: true), null, ["Off", "On"], []) == OptionKind.Switch,
    "boolean option with standard labels should be a switch");
Check(OptionRules.Classify(Shape(isBool: true), null, ["Fancy", "Subtle"], []) == OptionKind.Dropdown,
    "boolean option with custom labels should be a dropdown");
Check(OptionRules.Classify(Shape(), null, ["Off", "On"], []) == OptionKind.Dropdown,
    "non-int option should be a dropdown");
Check(OptionRules.Classify(Shape(isIntOption: true), null, ["0", "1", "2"],
        Entries(("0", 0), ("1", 1), ("2", 2))) == OptionKind.Range,
    "consecutive numeric int option should be a range");
Check(OptionRules.Classify(Shape(isIntOption: true), null, ["0", "5", "10"],
        Entries(("0", 0), ("5", 5), ("10", 10))) == OptionKind.Dropdown,
    "sparse int option should be a dropdown");
Check(OptionRules.Classify(Shape(isIntOption: true), null, ["Low", "Mid", "High"],
        Entries(("Low", 0), ("Mid", 1), ("High", 2))) == OptionKind.Dropdown,
    "named int option should be a dropdown");
Check(OptionRules.Classify(Shape(isSlider: true, isIntOption: true), null, ["0", "1", "2"],
        Entries(("0", 0), ("1", 1), ("2", 2))) == OptionKind.Range,
    "numeric slider with an unknown backing should be a range");
Check(OptionRules.Classify(Shape(isSlider: true, isIntOption: true), false, ["Low", "Mid"],
        Entries(("Low", 0), ("Mid", 1))) == OptionKind.Range,
    "int-backed slider should be a range");
Check(OptionRules.Classify(Shape(isSlider: true, isIntOption: true), true, ["0", "1", "2"],
        Entries(("0", 0), ("1", 1), ("2", 2))) == OptionKind.Dropdown,
    "enum-backed slider should be a dropdown");
Check(OptionRules.Classify(Shape(isIntOption: true), true, ["Low", "Mid"],
        Entries(("Low", 0), ("Mid", 1))) == OptionKind.Dropdown,
    "enum-backed int option should be a dropdown");

var enumProperty = typeof(TestModeHolder).GetProperty(nameof(TestModeHolder.Value))!;
var intProperty = typeof(TestIntHolder).GetProperty(nameof(TestIntHolder.Value))!;
var enumChange = new Action<int>(new PropertyHolder { EnumProperty = enumProperty }.Apply);
var intChange = new Action<int>(new PropertyHolder { IntProperty = intProperty }.Apply);
var mixedChange = new Action<int>(new PropertyHolder {
    EnumProperty = enumProperty,
    IntProperty = intProperty
}.Apply);

Check(OptionRules.ChangeTargetsEnum(null) is null, "a missing handler should be unknown");
Check(OptionRules.ChangeTargetsEnum(enumChange) is true, "enum property should be detected");
Check(OptionRules.ChangeTargetsEnum(intChange) is false, "int property should be detected");
Check(OptionRules.ChangeTargetsEnum(mixedChange) is null, "mixed captures should be ambiguous");

Console.WriteLine($"OptionRules tests passed ({assertions} assertions)");

// --- TextEditBuffer: real spaces, caret, selection, cut/paste semantics ---

var edit = new TextEditBuffer("ab c", 10);
Check(edit.Text == "ab c", "text should be kept verbatim, spaces included");
Check(edit.Cursor == 4, "the caret should start at the end");
Check(!edit.HasSelection, "a fresh buffer should not select anything");

edit.MoveHome();
edit.MoveRight(extend: true);
edit.MoveRight(extend: true);
Check(edit.SelectionStart == 0 && edit.SelectionLength == 2,
    "shift+right should extend the selection from the caret");
Check(edit.SelectedText == "ab", "the selection should expose the selected text");
edit.MoveLeft(extend: true);
Check(edit.SelectionLength == 1, "shift+left should shrink the selection");
edit.MoveLeft();
Check(!edit.HasSelection && edit.Cursor == 0,
    "a plain left should collapse the selection to its start");
edit.MoveRight();
Check(edit.Cursor == 1, "a plain right on a collapsed caret should move one character");

edit = new TextEditBuffer("ac", 5);
edit.MoveHome();
edit.MoveRight();
Check(edit.Insert('b') && edit.Text == "abc" && edit.Cursor == 2,
    "inserting should happen at the caret, not at the end");

edit = new TextEditBuffer("hello", 5);
edit.SelectAll();
Check(edit.Backspace() && edit.Text == "" && edit.Cursor == 0,
    "backspace should remove the selection");
edit = new TextEditBuffer("hello", 5);
edit.MoveHome();
edit.MoveRight();
Check(edit.Delete() && edit.Text == "hllo", "delete should remove the character after the caret");

edit = new TextEditBuffer("old value", 20);
edit.SelectAll();
Check(edit.InsertText("new") && edit.Text == "new" && edit.Cursor == 3,
    "pasting should replace the selection");
edit = new TextEditBuffer("", 20);
Check(edit.InsertText("a\r\n\tb") && edit.Text == "ab",
    "line breaks and tabs should be dropped from pasted text");
Check(new TextEditBuffer("  a  ", 10).Text == "  a  ",
    "leading and trailing spaces should survive");

edit = new TextEditBuffer("abc", 3);
edit.MoveEnd();
Check(!edit.InsertText("de"), "an insert at the limit should be rejected");
edit.SelectAll();
Check(edit.InsertText("abcdef") && edit.Text == "abc",
    "replacing a selection should stay within the maximum length");

edit = new TextEditBuffer("hello", 10);
edit.MoveHome();
edit.MoveEnd(extend: true);
Check(edit.SelectionStart == 0 && edit.SelectionLength == 5,
    "shift+end should select from the anchor to the end");
edit.SetCursor(9);
Check(edit.Cursor == 5, "the caret should clamp to the text length");

// --- TextKeyRepeat: press, delay, repeat interval, release ---

var repeat = new TextKeyRepeat();
Check(repeat.Update(true, 1f / 60f), "a press should act on the first frame");
Check(!repeat.Update(true, TextKeyRepeat.InitialDelay * 0.5f),
    "a held key should wait for the initial delay");
Check(repeat.Update(true, TextKeyRepeat.InitialDelay * 0.6f),
    "a held key should repeat after the initial delay");
Check(!repeat.Update(true, TextKeyRepeat.Interval * 0.5f),
    "repeats should respect the repeat interval");
Check(repeat.Update(true, TextKeyRepeat.Interval * 0.6f),
    "a held key should keep repeating");
repeat.Update(false, 0f);
Check(repeat.Update(true, 0f), "releasing and pressing again should act immediately");

// --- TextCaretBlink: starts visible, holds the visible half, then blinks ---

var blink = new TextCaretBlink();
Check(blink.Visible, "a fresh caret should be visible");
blink.Advance(TextCaretBlink.HalfPeriod * 0.5f);
Check(blink.Visible, "the caret should stay visible for the first half of the cycle");
blink.Advance(TextCaretBlink.HalfPeriod * 0.6f);
Check(!blink.Visible, "the caret should be hidden for the second half of the cycle");
blink.Advance(TextCaretBlink.HalfPeriod);
Check(blink.Visible, "the caret should come back at the start of a new cycle");
blink.Advance(TextCaretBlink.HalfPeriod + TextCaretBlink.HalfPeriod * 0.1f);
Check(!blink.Visible, "a full cycle should land back in the hidden half");

// Moving the caret or typing restarts the cycle from the visible half,
// so the caret never disappears right after a keystroke.
blink.Reset();
Check(blink.Visible, "moving the caret should restart the visible half");
blink.Advance(TextCaretBlink.HalfPeriod * 0.25f);
blink.Reset();
blink.Advance(TextCaretBlink.HalfPeriod * 0.25f);
Check(blink.Visible, "a reset should restart the cycle, not just keep the phase");
blink.Advance(TextCaretBlink.HalfPeriod * 4.3f);
Check(blink.Visible, "the cycle should wrap around exactly");

// --- TextEditBuffer: spaces and caret geometry stay independent of the ink ---

var spaced = new TextEditBuffer("  a  ", 16);
spaced.SetCursor(0);
Check(spaced.Cursor == 0, "the caret should sit before the leading spaces");
spaced.SetCursor(3);
Check(spaced.Cursor == 3, "the caret should sit between the spaces and the letter");
Check(spaced.SelectionLength == 0, "setting the caret without extending should drop the selection");
spaced.SetCursor(2);
spaced.MoveEnd(extend: true);
Check(spaced.SelectedText == "a  ", "a selection should keep the trailing spaces");

// --- TextEditBuffer: unbounded fields accept empty and arbitrary-length input ---

var unbounded = new TextEditBuffer("", TextEditBuffer.UnboundedLength);
Check(unbounded.IsUnbounded, "the unbounded sentinel should mark the buffer as unlimited");
unbounded.SetCursor(0);
var longText = new string('x', 5000);
Check(unbounded.InsertText(longText) && unbounded.Text.Length == 5000,
    "an unbounded buffer should accept a long insert without truncation");
Check(new TextEditBuffer("keep me", TextEditBuffer.UnboundedLength).Text == "keep me",
    "opening an unbounded field should keep the loaded value verbatim");

// A loaded value beyond the limit is accepted as-is;
// typing more is refused until it is shortened.
var overLimit = new TextEditBuffer("0123456789", 4);
Check(overLimit.Text == "0123456789", "a loaded value beyond the limit should be kept");
overLimit.SetCursor(overLimit.Text.Length);
Check(!overLimit.Insert('x'), "an over-limit field should refuse more input");
Check(overLimit.Backspace() && overLimit.Text.Length == 9,
    "an over-limit field should still shrink");

// --- TextEditError: a too-short error only clears once the value reaches the minimum ---

var tooShort = TextEditError.TooShort(3);
Check(!tooShort.IsResolvedBy(0), "an empty value should not resolve a 3-character minimum");
Check(!tooShort.IsResolvedBy(2), "two characters should not resolve a 3-character minimum");
Check(tooShort.IsResolvedBy(3), "exactly the minimum length should resolve the error");
var saveFailed = TextEditError.SaveFailed;
Check(!saveFailed.IsResolvedBy(999), "editing never resolves a save failure");

// --- StickDirectionFilter: engage confirm, angular hysteresis, release dwell ---

(float X, float Y) StickAt(float degrees, float magnitude = 0.8f) {
    float radians = degrees * MathF.PI / 180f;
    return (MathF.Cos(radians) * magnitude, MathF.Sin(radians) * magnitude);
}

var direction = new StickDirectionFilter();
Check(direction.Update(0f, 0f) == StickDirection.Neutral, "centered input is neutral");
(float x, float y) nearCenter = StickAt(0f, 0.4f);
Check(direction.Update(nearCenter.x, nearCenter.y) == StickDirection.Neutral,
    "below the engage magnitude stays neutral");

(float x, float y) right = StickAt(0f);
Check(direction.Update(right.x, right.y) == StickDirection.Neutral,
    "a new direction needs a confirm frame");
Check(direction.Update(right.x, right.y) == StickDirection.Neutral,
    "the start confirm holds the first direction");
Check(direction.Update(right.x, right.y) == StickDirection.Neutral,
    "the start confirm lasts four frames");
Check(direction.Update(right.x, right.y) == StickDirection.Right,
    "a held direction engages after the start confirm frames");

var tolerance = new StickDirectionFilter();
(float x, float y) up = StickAt(-90f);
(float x, float y) upRight = StickAt(-45f);
Check(tolerance.Update(up.x, up.y) == StickDirection.Neutral,
    "a single frame of an orthogonal direction does not engage");
Check(tolerance.Update(upRight.x, upRight.y) == StickDirection.Neutral,
    "a diagonal restarts the start confirm");
tolerance.Update(upRight.x, upRight.y);
tolerance.Update(upRight.x, upRight.y);
Check(tolerance.Update(upRight.x, upRight.y) == StickDirection.UpRight,
    "a short initial orthogonal collapses into the following diagonal");
Check(tolerance.Current == StickDirection.UpRight,
    "the initial orthogonal never became a step");

var edge = new StickDirectionFilter();
(float x, float y) edgeHigh = StickAt(0f, 0.55f);
(float x, float y) edgeLow = StickAt(0f, 0.45f);
for (int frame = 0; frame < 3; frame++) {
    Check(edge.Update(edgeHigh.x, edgeHigh.y) == StickDirection.Neutral,
        "engage-edge jitter does not step above the band");
    Check(edge.Update(edgeLow.x, edgeLow.y) == StickDirection.Neutral,
        "engage-edge jitter does not step inside the band");
    Check(edge.Update(edgeLow.x, edgeLow.y) == StickDirection.Neutral,
        "engage-edge jitter does not commit during the band");
}

var tap = new StickDirectionFilter();
tap.Update(up.x, up.y);
(float x, float y) dropped = StickAt(0f, 0.2f);
for (int frame = 0; frame < 3; frame++) {
    Check(tap.Update(dropped.x, dropped.y) == StickDirection.Neutral,
        "a release must dwell before committing a tap");
}
Check(tap.Update(dropped.x, dropped.y) == StickDirection.Up,
    "releasing past the dwell commits the pending direction once");
Check(tap.Update(dropped.x, dropped.y) == StickDirection.Neutral,
    "the committed tap does not repeat");

var hold = new StickDirectionFilter();
for (int frame = 0; frame < 4; frame++) hold.Update(right.x, right.y);
Check(hold.Current == StickDirection.Right, "a held direction engages");
for (int frame = 0; frame < 4; frame++) {
    Check(hold.Update(dropped.x, dropped.y) == StickDirection.Right,
        "a brief low-magnitude dip keeps the held direction");
}
Check(hold.Update(dropped.x, dropped.y) == StickDirection.Neutral,
    "the release dwell eventually clears the held direction");

var turn = new StickDirectionFilter();
for (int frame = 0; frame < 4; frame++) turn.Update(up.x, up.y);
Check(turn.Current == StickDirection.Up, "a fresh press uses the full start buffer");
(float x, float y) center = StickAt(0f, 0f);
for (int frame = 0; frame < 5; frame++) turn.Update(center.x, center.y);
Check(turn.Current == StickDirection.Neutral, "the held direction clears after the dwell");

(float x, float y) down = StickAt(90f);
Check(turn.Update(down.x, down.y) == StickDirection.Down,
    "a far turn after neutral needs no start buffer");

for (int frame = 0; frame < 5; frame++) turn.Update(center.x, center.y);
(float x, float y) rightPress = StickAt(0f);
Check(turn.Update(rightPress.x, rightPress.y) == StickDirection.Neutral,
    "a two-step turn keeps a two-frame buffer");
Check(turn.Update(rightPress.x, rightPress.y) == StickDirection.Right,
    "the two-frame buffer confirms on the second frame");

for (int frame = 0; frame < 5; frame++) turn.Update(center.x, center.y);
(float x, float y) upRightPress = StickAt(-45f);
turn.Update(upRightPress.x, upRightPress.y);
turn.Update(upRightPress.x, upRightPress.y);
turn.Update(upRightPress.x, upRightPress.y);
Check(turn.Current == StickDirection.Neutral,
    "an adjacent turn keeps the full start buffer");
Check(turn.Update(upRightPress.x, upRightPress.y) == StickDirection.UpRight,
    "the full buffer confirms on the fourth frame");

(float x, float y) downRight = StickAt(45f);
Check(direction.Update(downRight.x, downRight.y) == StickDirection.DownRight,
    "a diagonal target switches on the first frame");
direction.Update(downRight.x, downRight.y);
Check(direction.Current == StickDirection.DownRight, "45° holds down-right");
(float x, float y) twenty = StickAt(20f);
Check(direction.Update(twenty.x, twenty.y) == StickDirection.DownRight,
    "20° stays inside down-right's wider hold sector");
(float x, float y) ten = StickAt(10f);
Check(direction.Update(ten.x, ten.y) == StickDirection.DownRight,
    "leaving the hold sector needs a confirm frame");
Check(direction.Update(ten.x, ten.y) == StickDirection.Right,
    "the second frame switches to right");

(float x, float y) released = StickAt(0f, 0.35f);
Check(direction.Update(released.x, released.y) == StickDirection.Right,
    "above the release magnitude keeps the direction");
(float x, float y) centered = StickAt(0f, 0.2f);
for (int frame = 0; frame < 4; frame++) {
    Check(direction.Update(centered.x, centered.y) == StickDirection.Right,
        "the release dwell keeps a held direction");
}
Check(direction.Update(centered.x, centered.y) == StickDirection.Neutral,
    "released past the dwell returns to neutral");

Console.WriteLine($"Text editing tests passed ({assertions} assertions)");

// --- UiText: dialog lookup fallbacks and placeholder-preserving format ---
int uiTextAssertions = 0;
void CheckUiText(bool condition, string message) {
    uiTextAssertions++;
    if (!condition) throw new Exception(message);
}

Dialog.Raw["UITEXT_TEST_PLAIN"] = "章节选择";
Dialog.Cleaned["UITEXT_TEST_PLAIN"] = "章节选择";
CheckUiText(UiText.Get("UITEXT_TEST_PLAIN", "章节") == "章节选择",
    "Get returns the cleaned dialog text when the key exists");

Dialog.Raw["UITEXT_TEST_FORMAT"] = "已绑定 {0} 项";
Dialog.Cleaned["UITEXT_TEST_FORMAT"] = "已绑定 1 项";
CheckUiText(UiText.Format("UITEXT_TEST_FORMAT", "未绑定") == "已绑定 {0} 项",
    "Format keeps the {0} placeholder from the raw dialog text");

CheckUiText(UiText.Get("UITEXT_TEST_MISSING", "回退") == "回退",
    "Get falls back when the key is missing");
CheckUiText(UiText.Format("UITEXT_TEST_MISSING", "回退") == "回退",
    "Format falls back when the key is missing");

Dialog.Cleaned["UITEXT_TEST_ECHO"] = "UITEXT_TEST_ECHO";
CheckUiText(UiText.Get("UITEXT_TEST_ECHO", "回退") == "回退",
    "Get falls back when the cleaned value is the key itself");

Dialog.Cleaned["UITEXT_TEST_BLANK"] = "  ";
CheckUiText(UiText.Get("UITEXT_TEST_BLANK", "回退") == "回退",
    "Get falls back when the cleaned value is blank");

Dialog.Raw["UITEXT_TEST_ECHO"] = "UITEXT_TEST_ECHO";
CheckUiText(UiText.Format("UITEXT_TEST_ECHO", "回退") == "回退",
    "Format falls back when the raw value is the key itself");

Dialog.Raw["UITEXT_TEST_BLANK"] = "   ";
CheckUiText(UiText.Format("UITEXT_TEST_BLANK", "回退") == "回退",
    "Format falls back when the raw value is blank");

string? missingKey = null;
CheckUiText(UiText.Get(missingKey, "回退") == "回退",
    "Get falls back for a null key");
CheckUiText(UiText.Format(missingKey, "回退") == "回退",
    "Format falls back for a null key");
CheckUiText(UiText.Get("", "回退") == "回退",
    "Get falls back for an empty key");
CheckUiText(UiText.Format("", "回退") == "回退",
    "Format falls back for an empty key");
CheckUiText(UiText.Get("  ", "回退") == "回退",
    "Get falls back for a blank key");
CheckUiText(UiText.Format("  ", "回退") == "回退",
    "Format falls back for a blank key");

Console.WriteLine($"UiText tests passed ({uiTextAssertions} assertions)");

int helperAssertions = 0;
void CheckHelper(bool condition, string message) {
    helperAssertions++;
    if (!condition) throw new Exception(message);
}

Action<bool> userExit = _ => { };
FakeOptionString fakeOptionString = new();
CheckHelper(OptionStringCallbacks.UnwrapExit(fakeOptionString.Navigate, typeof(FakeOptionString)) is null,
    "the default navigation delegate should be ignored");
FakeOptionString.ExitWrapper exitWrapper = new() { OnExit = userExit };
Action<bool> wrappedExit = exitWrapper.Invoke;
CheckHelper(ReferenceEquals(
        OptionStringCallbacks.UnwrapExit(wrappedExit, typeof(FakeOptionString)), userExit),
    "the user exit callback should be unwrapped from its closure");
Action<bool> staticExit = static _ => { };
CheckHelper(ReferenceEquals(
        OptionStringCallbacks.UnwrapExit(staticExit, typeof(FakeOptionString)), staticExit),
    "an untargeted user exit callback should be kept");
CheckHelper(OptionStringCallbacks.UnwrapExit(null, typeof(FakeOptionString)) is null,
    "a missing exit callback should stay null");

FakeItem ownerItem = new();
FakeItem firstItem = new() { Description = new FakeDescription { Title = "first" } };
FakeItem blankItem = new() { Description = new FakeDescription { Title = "  " } };
FakeItem secondItem = new() { Description = new FakeDescription { Title = "second" } };
FakeItem nextOwnerItem = new();
FakeItem thirdItem = new() { Description = new FakeDescription { Title = "third" } };
List<FakeItem> candidateItems = [
    ownerItem, firstItem, blankItem, secondItem, nextOwnerItem, thirdItem
];
List<FakeDescription> Follow(FakeItem target) => OptionDescriptionCandidates.Following(
    candidateItems, target, item => item.Description, description => description.Title);
CheckHelper(Follow(ownerItem).Select(description => description.Title)
        .SequenceEqual(["first", "second"]),
    "blank descriptions should be skipped and non-descriptions should stop the scan");
CheckHelper(Follow(nextOwnerItem).Select(description => description.Title)
        .SequenceEqual(["third"]),
    "descriptions should attach only to the preceding owner");
candidateItems.Insert(1, new FakeItem { Description = new FakeDescription { Title = "inserted" } });
CheckHelper(Follow(ownerItem).Select(description => description.Title)
        .SequenceEqual(["inserted", "first", "second"]),
    "inserting a middle item should be visible to the next lookup");
firstItem.Description = new FakeDescription { Title = "replaced" };
CheckHelper(Follow(ownerItem).Select(description => description.Title)
        .SequenceEqual(["inserted", "replaced", "second"]),
    "replacing a middle item should be visible to the next lookup");

FakeDescription regularDescription = new() { IsSticky = true };
FakeDescription newRegularDescription = new() { IsSticky = true };
FakeDescription warningDescription = new() { IsWarning = true };
DescriptionVisibilityTracker<FakeDescription> tracker = new();
bool Controlled(FakeDescription _) => true;
bool IsWarning(FakeDescription description) => description.IsWarning;
bool IsSticky(FakeDescription description) => description.IsSticky;
bool FadeVisible(FakeDescription description) => description.FadeVisible;

CheckHelper(!tracker.ShouldProbe(true, false, false, true, 1000),
    "the first observation of a regular description should defer its probe");
CheckHelper(tracker.ShouldProbe(true, false, false, true, 1016),
    "the deferred regular description probe should run once");
regularDescription.FadeVisible = true;
tracker.Observe([regularDescription], false, probed: true, Controlled, IsWarning, IsSticky, FadeVisible);
CheckHelper(ReferenceEquals(tracker.Sticky, regularDescription),
    "the visible regular description should become sticky");
regularDescription.FadeVisible = false;
CheckHelper(!tracker.ShouldProbe(true, false, false, true, 5000),
    "leaving a row should not probe regular descriptions again");
tracker.Observe([regularDescription], false, probed: false, Controlled, IsWarning, IsSticky, FadeVisible);
CheckHelper(ReferenceEquals(tracker.Sticky, regularDescription),
    "the sticky description should survive OnLeave");
regularDescription.FadeVisible = false;
newRegularDescription.FadeVisible = true;
tracker.Observe([regularDescription, newRegularDescription], true, probed: false,
    Controlled, IsWarning, IsSticky, FadeVisible);
CheckHelper(ReferenceEquals(tracker.Sticky, newRegularDescription),
    "a visible description for the new value should replace sticky");

tracker.Reset();
CheckHelper(!tracker.ShouldProbe(true, false, true, false, 1000),
    "warning probes should wait one frame before the first probe");
CheckHelper(tracker.ShouldProbe(true, false, true, false, 1016),
    "the deferred warning probe should run once");
warningDescription.FadeVisible = true;
tracker.Observe([warningDescription], false, probed: true, Controlled, IsWarning, IsSticky, FadeVisible);
CheckHelper(tracker.Active.Contains(warningDescription),
    "a visible warning should become active");
CheckHelper(!tracker.ShouldProbe(true, false, true, false, 1515),
    "warning probes should respect the probe interval");
CheckHelper(tracker.ShouldProbe(true, false, true, false, 1516),
    "warning probes should run after the interval");
CheckHelper(!tracker.ShouldProbe(true, true, true, false, 10_000),
    "the selected row should not be warning-probed");
CheckHelper(!tracker.ShouldProbe(true, false, true, false, 2015),
    "warning probes should throttle after a probe");
warningDescription.FadeVisible = false;
tracker.Observe([warningDescription], false, probed: true, Controlled, IsWarning, IsSticky, FadeVisible);
CheckHelper(!tracker.Active.Contains(warningDescription),
    "a hidden warning should be removed after a probe");

Console.WriteLine($"Option helper tests passed ({helperAssertions} assertions)");

int bindingAssertions = 0;
void CheckBinding(bool condition, string message) {
    bindingAssertions++;
    if (!condition) throw new Exception(message);
}

CheckBinding(OptionBindingRules.NormalizeModName("  Mod\tName  ") == "modname",
    "mod names should ignore case and whitespace");
CheckBinding(OptionBindingRules.NormalizeModName("   ") == "",
    "blank mod names should normalize to empty");

BindingSettings bindingSettings = new() { Value = "seed" };
PropertyInfo valueProperty = typeof(BindingSettings).GetProperty(nameof(BindingSettings.Value))!;
int maxValueLength = 24;
int minValueLength = 1;
Action propertyBinding = () => {
    valueProperty.SetValue(bindingSettings, new string('x', maxValueLength));
    _ = minValueLength;
};
int? boundMax = null;
int? boundMin = null;
CheckBinding(OptionBindingRules.TryFindPropertyBinding(propertyBinding.Target!,
        out PropertyInfo? boundProperty, out object? boundTarget,
        ref boundMax, ref boundMin),
    "a compiler-generated closure capturing a PropertyInfo should bind");
CheckBinding(boundProperty == valueProperty,
    "the captured PropertyInfo should be returned");
CheckBinding(ReferenceEquals(boundTarget, bindingSettings),
    "the captured settings target should be returned");
CheckBinding(boundMax == 24 && boundMin == 1,
    "captured string bounds should be read from the closure");

OuterNestedClosure nested = new(
    new NestedFailureClosure(),
    new NestedPropertyClosure { Property = valueProperty, Target = bindingSettings });
int? nestedMax = null;
int? nestedMin = null;
CheckBinding(OptionBindingRules.TryFindPropertyBinding(nested,
        out PropertyInfo? nestedProperty, out object? nestedTarget,
        ref nestedMax, ref nestedMin),
    "nested closures capturing a PropertyInfo should bind");
CheckBinding(nestedProperty == valueProperty && ReferenceEquals(nestedTarget, bindingSettings),
    "the nested property and target should be returned");
CheckBinding(nestedMax is null,
    "bounds from a failed nested closure should not leak");

CallbackBindingClosure callback = new();
callback.OnChange = callback.ApplyFirst;
callback.OnExit = callback.Exit;
CheckBinding(OptionBindingRules.TryResolveCallbackBinding(callback, "Option: alpha",
        out MethodInfo? callbackApply, out FieldInfo? callbackField, out MethodInfo? callbackExit,
        out int? callbackMax, out int? callbackMin),
    "callback closures should resolve to the matching callback method");
CheckBinding(callbackApply!.Name == nameof(CallbackBindingClosure.ApplyFirst),
    "the apply method should match the captured delegate field");
CheckBinding(callbackField!.Name == "first",
    "the written string field should be identified");
CheckBinding(callbackExit!.Name == nameof(CallbackBindingClosure.Exit),
    "the exit method should match the captured delegate field");
CheckBinding(callbackMax == 20 && callbackMin == 3,
    "callback closures should expose captured string bounds");

CallbackBindingClosure ambiguous = new() { first = "same", second = "same" };
CheckBinding(!OptionBindingRules.TryResolveCallbackBinding(ambiguous, "Option: same",
        out _, out _, out _, out _, out _),
    "multiple matching callback methods without delegate hints should be rejected");
ambiguous.OnChange = ambiguous.ApplySecond;
ambiguous.OnExit = ambiguous.ExitOther;
CheckBinding(OptionBindingRules.TryResolveCallbackBinding(ambiguous, "Option: same",
        out MethodInfo? ambiguousApply, out FieldInfo? ambiguousField, out MethodInfo? ambiguousExit,
        out _, out _),
    "delegate fields should disambiguate callback methods");
CheckBinding(ambiguousApply!.Name == nameof(CallbackBindingClosure.ApplySecond)
        && ambiguousField!.Name == "second"
        && ambiguousExit!.Name == nameof(CallbackBindingClosure.ExitOther),
    "the disambiguated callback binding should use the delegate's method");

MethodInfo compareMethod = typeof(CallbackBindingClosure).GetMethod(
    nameof(CallbackBindingClosure.ApplyAfterCompare))!;
List<FieldInfo> compareFields = OptionBindingRules.FindWrittenStringFields(
    compareMethod, typeof(CallbackBindingClosure));
CheckBinding(compareFields.Any(field => field.Name == "first"),
    "IL scanning should pass two-byte opcodes and find the written field");

MethodInfo switchMethod = typeof(CallbackBindingClosure).GetMethod(
    nameof(CallbackBindingClosure.ApplyAfterSwitch))!;
List<FieldInfo> switchFields = OptionBindingRules.FindWrittenStringFields(
    switchMethod, typeof(CallbackBindingClosure));
CheckBinding(switchFields.Any(field => field.Name == "first")
        && switchFields.Any(field => field.Name == "second"),
    "IL scanning should handle switch operands and collect every written field");

MethodInfo bothMethod = typeof(CallbackBindingClosure).GetMethod(
    nameof(CallbackBindingClosure.ApplyBoth))!;
List<FieldInfo> bothFields = OptionBindingRules.FindWrittenStringFields(
    bothMethod, typeof(CallbackBindingClosure));
CheckBinding(bothFields.Count == 2,
    "every written string field should be reported");

Console.WriteLine($"Option binding tests passed ({bindingAssertions} assertions)");

enum TestMode {
    Off,
    On,
    Auto
}

static class TestModeHolder {
    public static TestMode Value { get; set; }
}

static class TestIntHolder {
    public static int Value { get; set; }
}

sealed class PropertyHolder {
    public PropertyInfo? EnumProperty;
    public PropertyInfo? IntProperty;
    public void Apply(int value) { }
}

sealed class FakeOptionString {
    public void Navigate(bool value) { _ = value; }

    public sealed class ExitWrapper {
        public Action<bool>? OnExit;
        public void Invoke(bool value) => OnExit?.Invoke(value);
    }
}

sealed class FakeDescription {
    public string Title = "";
    public bool IsWarning;
    public bool IsSticky;
    public bool FadeVisible;
}

sealed class FakeItem {
    public FakeDescription? Description;
}

sealed class BindingSettings {
    public string Value { get; set; } = "";
}

[CompilerGenerated]
sealed class NestedFailureClosure {
    public int maxValueLength = 99;
}

[CompilerGenerated]
sealed class NestedPropertyClosure {
    public PropertyInfo? Property;
    public BindingSettings? Target;
}

[CompilerGenerated]
sealed class OuterNestedClosure(NestedFailureClosure? first, NestedPropertyClosure? second) {
    public NestedFailureClosure? First = first;
    public NestedPropertyClosure? Second = second;
}

[CompilerGenerated]
sealed class CallbackBindingClosure {
    public string first = "alpha";
    public string second = "beta";
    public int maxValueLength = 20;
    public int minValueLength = 3;
    public Action<string>? OnChange;
    public Action<bool>? OnExit;

    public void ApplyFirst(string value) => first = value;

    public void ApplySecond(string value) => second = value;

    public void ApplyBoth(string value) {
        first = value;
        second = value;
    }

    public void ApplyAfterCompare(string value) {
        if (value == null) return;
        first = value;
    }

    public void ApplyAfterSwitch(string value) {
        switch (value.Length) {
            case 0: first = value; break;
            case 1: second = value; break;
            case 2: first = value; break;
            case 3: second = value; break;
            case 4: first = value; break;
            default: second = value; break;
        }
    }

    public void Exit(bool confirmed) => _ = confirmed;

    public void ExitOther(bool confirmed) => _ = confirmed;
}
