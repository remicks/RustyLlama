namespace RustyLlama;

public static class FontCatalog
{
    public static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(SuiteAppearance.SuiteAppearanceCatalog.BundledFonts.Concat(SuiteAppearance.SuiteAppearanceCatalog.WindowsFonts).ToArray());
    public static IReadOnlyList<string> LicenseIds { get; } = Array.AsReadOnly(new[] { "barlow", "rajdhani", "atkinsonhyperlegible", "lato", "poppins", "hind", "ptsans", "oxygen", "outfit", "sora", "ibmplexsans", "sourcesans3", "montserrat", "spacegrotesk", "inter", "bowlbyone", "bungee", "rubikmonoone", "chicle", "shrikhand" });
    public static bool IsWindowsFont(string name) => SuiteAppearance.SuiteAppearanceCatalog.WindowsFonts.Contains(name, StringComparer.Ordinal);
    public static string CssFamily(string? name) => Normalize(name) is "Windows system" ? "Segoe UI" : Normalize(name);
    public static string Normalize(string? value) => Names.Contains(value, StringComparer.Ordinal) ? value! : "Barlow";
}

