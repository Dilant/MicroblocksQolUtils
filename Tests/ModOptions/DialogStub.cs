namespace Celeste {
    /// <summary>
    /// Test stand-in for Everest's patched <c>Dialog</c>: a missing key yields "<c>{key}</c>" from
    /// <c>Clean</c> and "<c>[key]</c>" from <c>Get</c>, which is what <c>UiText</c> has to fall back on.
    /// </summary>
    internal static class Dialog {
        internal static readonly Dictionary<string, string> Raw = new();
        internal static readonly Dictionary<string, string> Cleaned = new();

        public static bool Has(string key) => Raw.ContainsKey(key);

        public static string Get(string key) =>
            Raw.TryGetValue(key, out string? value) ? value : "[" + key + "]";

        public static string Clean(string key) =>
            Cleaned.TryGetValue(key, out string? value) ? value : "{" + key + "}";
    }
}
