using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;

namespace Celeste.Mod.MicroblocksQolUtils;

internal static class OptionBindingRules {
    internal const BindingFlags AllInstanceFields =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly Dictionary<short, OpCode> ilOpCodeMap = BuildIlOpCodeMap();
    private static readonly object writtenFieldCacheLock = new();
    private static readonly Dictionary<(Module Module, int Token, Type ClosureType), List<FieldInfo>>
        writtenFieldCache = [];

    internal static string NormalizeModName(string value) {
        System.Text.StringBuilder builder = new(value.Length);
        foreach (char character in value) {
            if (!char.IsWhiteSpace(character))
                builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }

    internal static bool IsCompilerGenerated(Type type) =>
        type.IsDefined(typeof(CompilerGeneratedAttribute), false)
        || type.Name.Contains("<>", StringComparison.Ordinal);

    internal static bool LabelCarriesValue(string label, string value) {
        // An empty value matches only a bare "name:" prefix.
        if (value.Length == 0) {
            string trimmed = label.TrimEnd();
            return trimmed.EndsWith(':') || trimmed.EndsWith('：');
        }
        if (label.EndsWith(value, StringComparison.Ordinal)) return true;
        const int truncationLength = 24;
        if (value.Length <= truncationLength) return false;
        return label.EndsWith(value[..truncationLength] + "...", StringComparison.Ordinal);
    }

    internal static string ReadPropertyString(PropertyInfo property, object target) {
        try {
            return property.GetValue(target) as string ?? "";
        } catch {
            return "";
        }
    }

    internal static string ReadStringField(FieldInfo field, object target) {
        try {
            return field.GetValue(target) as string ?? "";
        } catch {
            return "";
        }
    }

    internal static bool TryFindPropertyBinding(object closure, out PropertyInfo? property,
        out object? target, ref int? maxLimit, ref int? minLimit) {
        HashSet<object> visited = [];
        return TryFindPropertyBinding(closure, 0, visited, out property, out target,
            ref maxLimit, ref minLimit);
    }

    private static bool TryFindPropertyBinding(object closure, int depth, HashSet<object> visited,
        out PropertyInfo? property, out object? target, ref int? maxLimit, ref int? minLimit) {
        property = null;
        target = null;
        if (depth > 4 || !visited.Add(closure)) return false;
        Type type = closure.GetType();
        if (!IsCompilerGenerated(type)) return false;
        PropertyInfo? found = null;
        foreach (FieldInfo field in type.GetFields(AllInstanceFields)) {
            object? value;
            try {
                value = field.GetValue(closure);
            } catch {
                continue;
            }
            if (value is int captured) {
                if (field.Name == "maxValueLength") maxLimit ??= captured;
                else if (field.Name == "minValueLength") minLimit ??= captured;
            } else if (value is PropertyInfo candidate
                && candidate.PropertyType == typeof(string)
                && candidate.CanRead && candidate.CanWrite
                && candidate.GetMethod is { IsStatic: false }
                && candidate.SetMethod is { IsStatic: false }
                && candidate.GetIndexParameters().Length == 0) {
                found ??= candidate;
            }
        }
        if (found is not null) {
            foreach (FieldInfo field in type.GetFields(AllInstanceFields)) {
                if (field.FieldType == typeof(PropertyInfo)) continue;
                object? value;
                try {
                    value = field.GetValue(closure);
                } catch {
                    continue;
                }
                if (value is not null && found.DeclaringType is { } declaring
                    && declaring.IsInstanceOfType(value)) {
                    property = found;
                    target = value;
                    return true;
                }
            }
            return false;
        }
        foreach (FieldInfo field in type.GetFields(AllInstanceFields)) {
            if (field.FieldType.IsPrimitive || field.FieldType.IsEnum
                || field.FieldType == typeof(string)
                || typeof(Delegate).IsAssignableFrom(field.FieldType)) continue;
            object? value;
            try {
                value = field.GetValue(closure);
            } catch {
                continue;
            }
            if (value is null || value is PropertyInfo || !IsCompilerGenerated(value.GetType()))
                continue;
            int? nestedMax = maxLimit;
            int? nestedMin = minLimit;
            if (TryFindPropertyBinding(value, depth + 1, visited, out property, out target,
                    ref nestedMax, ref nestedMin)) {
                maxLimit = nestedMax;
                minLimit = nestedMin;
                return true;
            }
        }
        return false;
    }

    internal static bool TryResolveCallbackBinding(object closure, string label,
        out MethodInfo? applyMethod, out FieldInfo? valueField, out MethodInfo? exitMethod,
        out int? maxLimit, out int? minLimit) {
        applyMethod = null;
        valueField = null;
        exitMethod = null;
        maxLimit = null;
        minLimit = null;
        Type type = closure.GetType();
        if (!IsCompilerGenerated(type)) return false;
        Action<string>? applyField = null;
        Action<bool>? exitField = null;
        foreach (FieldInfo field in type.GetFields(AllInstanceFields)) {
            object? value;
            try {
                value = field.GetValue(closure);
            } catch {
                continue;
            }
            if (value is Action<string> apply && applyField is null) applyField = apply;
            else if (value is Action<bool> exit && exitField is null) exitField = exit;
            else if (value is int captured) {
                if (field.Name == "maxValueLength") maxLimit ??= captured;
                else if (field.Name == "minValueLength") minLimit ??= captured;
            }
        }
        List<MethodInfo> applyMethods = [];
        List<MethodInfo> exitMethods = [];
        foreach (MethodInfo method in type.GetMethods(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.DeclaredOnly)) {
            if (method.IsGenericMethodDefinition || method.ReturnType != typeof(void)) continue;
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length != 1) continue;
            if (parameters[0].ParameterType == typeof(string)) applyMethods.Add(method);
            else if (parameters[0].ParameterType == typeof(bool)) exitMethods.Add(method);
        }
        if (applyMethods.Count == 0 || exitMethods.Count == 0) return false;
        List<(MethodInfo Method, FieldInfo Field)> matches = [];
        foreach (MethodInfo candidate in applyMethods) {
            foreach (FieldInfo field in FindWrittenStringFields(candidate, type)) {
                if (!LabelCarriesValue(label, ReadStringField(field, closure))) continue;
                matches.Add((candidate, field));
            }
        }
        if (matches.Count == 0) return false;
        (MethodInfo Method, FieldInfo Field) match;
        if (applyField is not null) {
            List<(MethodInfo Method, FieldInfo Field)> preferred = matches
                .Where(candidate => SameMethod(candidate.Method, applyField.Method)).ToList();
            if (preferred.Count == 1) match = preferred[0];
            else if (preferred.Count == 0 && matches.Count == 1) match = matches[0];
            else return false;
        } else if (matches.Count == 1) {
            match = matches[0];
        } else {
            return false;
        }
        MethodInfo? resolvedExit = null;
        if (exitField is not null) {
            foreach (MethodInfo candidate in exitMethods) {
                if (SameMethod(candidate, exitField.Method)) {
                    resolvedExit = candidate;
                    break;
                }
            }
        }
        if (resolvedExit is null) {
            if (exitMethods.Count != 1) return false;
            resolvedExit = exitMethods[0];
        }
        applyMethod = match.Method;
        valueField = match.Field;
        exitMethod = resolvedExit;
        return true;
    }

    private static bool SameMethod(MethodInfo left, MethodInfo right) =>
        left.Module == right.Module && left.MetadataToken == right.MetadataToken;

    internal static List<FieldInfo> FindWrittenStringFields(MethodInfo method, Type closureType) {
        if (method.IsGenericMethod) return ScanWrittenStringFields(method, closureType);
        int token;
        try {
            token = method.MetadataToken;
        } catch {
            return ScanWrittenStringFields(method, closureType);
        }
        (Module Module, int Token, Type ClosureType) key = (method.Module, token, closureType);
        lock (writtenFieldCacheLock) {
            if (writtenFieldCache.TryGetValue(key, out List<FieldInfo>? cached)) return cached;
        }
        List<FieldInfo> fields = ScanWrittenStringFields(method, closureType);
        lock (writtenFieldCacheLock) writtenFieldCache[key] = fields;
        return fields;
    }

    private static List<FieldInfo> ScanWrittenStringFields(MethodInfo method, Type closureType) {
        List<FieldInfo> fields = [];
        try {
            byte[]? il = method.GetMethodBody()?.GetILAsByteArray();
            if (il is null) return fields;
            Type[]? methodArgs = method.IsGenericMethod ? method.GetGenericArguments() : null;
            int offset = 0;
            while (offset < il.Length) {
                short code = il[offset++];
                if (code == 0xFE) {
                    if (offset >= il.Length) break;
                    code = (short)(0xFE << 8 | il[offset++]);
                }
                if (!ilOpCodeMap.TryGetValue(code, out OpCode opCode)) break;
                int operandOffset = offset;
                int operandSize;
                if (opCode.OperandType == OperandType.InlineSwitch) {
                    if (offset + 4 > il.Length) break;
                    int count = BitConverter.ToInt32(il, offset);
                    operandSize = 4 + count * 4;
                } else {
                    operandSize = opCode.OperandType switch {
                        OperandType.InlineNone => 0,
                        OperandType.ShortInlineI or OperandType.ShortInlineVar
                            or OperandType.ShortInlineBrTarget => 1,
                        OperandType.InlineVar => 2,
                        OperandType.InlineI or OperandType.InlineBrTarget or OperandType.InlineField
                            or OperandType.InlineMethod or OperandType.InlineSig
                            or OperandType.InlineString or OperandType.InlineTok
                            or OperandType.InlineType or OperandType.ShortInlineR => 4,
                        OperandType.InlineI8 or OperandType.InlineR => 8,
                        _ => -1
                    };
                }
                if (operandSize < 0 || offset + operandSize > il.Length) break;
                if (opCode == OpCodes.Stfld) {
                    int token = BitConverter.ToInt32(il, operandOffset);
                    try {
                        FieldInfo? field = method.Module.ResolveField(token,
                            method.DeclaringType?.GetGenericArguments(), methodArgs);
                        if (field is not null && field.FieldType == typeof(string)
                            && field.DeclaringType == closureType
                            && fields.All(existing => existing.Name != field.Name))
                            fields.Add(field);
                    } catch {
                        // Ignore unrelated tokens.
                    }
                }
                offset += operandSize;
            }
        } catch {
            // Fall back to the lazy OuiModOptionString capture.
        }
        return fields;
    }

    private static Dictionary<short, OpCode> BuildIlOpCodeMap() {
        Dictionary<short, OpCode> map = [];
        foreach (FieldInfo field in typeof(OpCodes).GetFields(
            BindingFlags.Public | BindingFlags.Static)) {
            if (field.GetValue(null) is OpCode opCode) map[opCode.Value] = opCode;
        }
        return map;
    }
}
