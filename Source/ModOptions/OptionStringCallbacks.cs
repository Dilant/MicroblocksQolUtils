using System.Reflection;

namespace Celeste.Mod.MicroblocksQolUtils;

internal static class OptionStringCallbacks {
    internal static Action<bool>? UnwrapExit(Action<bool>? exit, Type optionStringType) {
        if (exit is null) return null;
        // The default Init<T> overload stores a navigation delegate that leaves for T.
        if (exit.Method.DeclaringType == optionStringType) return null;
        object? target = exit.Target;
        if (target is null || target.GetType().DeclaringType != optionStringType)
            return exit;
        foreach (FieldInfo field in target.GetType().GetFields(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) {
            if (field.FieldType == typeof(Action<bool>)
                && field.GetValue(target) is Action<bool> callback) return callback;
        }
        return null;
    }
}
