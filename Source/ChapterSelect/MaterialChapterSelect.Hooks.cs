using System.Collections;
using System.Reflection;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private static IEnumerator DetourGotoRoutine(GotoRoutineOrig orig, Overworld self, Oui next) {
        if (next is OuiChapterSelect vanilla
            && MicroblocksQolUtilsModule.Settings.ReplaceChapterSelect
            && (replaceNextChapterSelect || materialSessionActive && self.Current is OuiChapterPanel)
            && !IsAutoAdvancing(vanilla)
            && self.GetUI<MaterialChapterSelect>() is { } material) {
            next = material;
        }
        return orig(self, next);
    }

    private static void FileSelectContinue(
        On.Celeste.OuiFileSelectSlot.orig_OnContinueSelected orig,
        OuiFileSelectSlot self
    ) {
        replaceNextChapterSelect = true;
        try {
            orig(self);
        } finally {
            replaceNextChapterSelect = false;
        }
    }

    private static bool IsAutoAdvancing(OuiChapterSelect select) {
        try {
            return (bool?)typeof(OuiChapterSelect)
                .GetField("autoAdvancing", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.GetValue(select) == true;
        } catch {
            return false;
        }
    }

    private delegate IEnumerator GotoRoutineOrig(Overworld self, Oui next);
    private delegate IEnumerator GotoRoutineDetour(GotoRoutineOrig orig, Overworld self, Oui next);
}
