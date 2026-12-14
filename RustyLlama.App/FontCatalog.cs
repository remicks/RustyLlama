namespace RustyLlama;

public static class FontCatalog
{
    public static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(new[] { "Barlow", "Rajdhani", "Atkinson Hyperlegible", "Lato", "Poppins", "Hind", "PT Sans", "Oxygen", "Outfit", "Sora", "IBM Plex Sans", "Source Sans 3", "Montserrat", "Space Grotesk", "Windows system" });
    public static IReadOnlyList<string> LicenseIds { get; } = Array.AsReadOnly(new[] { "barlow", "rajdhani", "atkinsonhyperlegible", "lato", "poppins", "hind", "ptsans", "oxygen", "outfit", "sora", "ibmplexsans", "sourcesans3", "montserrat", "spacegrotesk" });
    public static string Normalize(string? value) => Names.Contains(value, StringComparer.Ordinal) ? value! : "Barlow";
}

