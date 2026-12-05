using System.Text;
using System.Text.RegularExpressions;
namespace RustyLlama;

/// <summary>A short report for bug reports. Never includes chats, prompts or keys; paths and the Windows user name are masked.</summary>
public static class Diagnostics
{
    private static readonly Regex Secrets = new(@"(sk-(?:ant-)?[A-Za-z0-9_\-]{8,})|(Bearer\s+)\S+|(--api-key[\s=]+)\S+|[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Problem = new(@"\b(error|errors|failed|failure|fail|exception|unable|cannot|can't|denied|timed out)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Masks keys, bearer tokens, e-mail addresses, the user profile folder and the Windows user name.</summary>
    public static string Redact(string text, string? userProfile = null, string? userName = null)
    {
        userProfile ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        userName ??= Environment.UserName;
        text = Secrets.Replace(text, m => m.Groups[2].Success ? m.Groups[2].Value + "[redacted]" : m.Groups[3].Success ? m.Groups[3].Value + "[redacted]" : m.Groups[1].Success ? "[key]" : "[email]");
        if (userProfile.Length > 3) text = text.Replace(userProfile.TrimEnd('\\'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (userName.Length >= 3) text = Regex.Replace(text, @"(?<![A-Za-z0-9])" + Regex.Escape(userName) + @"(?![A-Za-z0-9])", "<user>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return text;
    }

    /// <summary>The last lines that look like problems, newest last.</summary>
    public static IReadOnlyList<string> RecentProblems(IEnumerable<string> lines, int count = 25) =>
        lines.Where(l => Problem.IsMatch(l)).Select(l => l.Length > 400 ? l[..400] + " …" : l).TakeLast(count).ToList();

    public static string Build(IEnumerable<(string Name, string? Value)> facts, IEnumerable<string> problems, string? errorLogTail)
    {
        var text = new StringBuilder("RustyLlama diagnostics\n");
        foreach (var (name, value) in facts) text.Append(name).Append(": ").Append(string.IsNullOrWhiteSpace(value) ? "—" : value).Append('\n');
        var list = problems.ToList();
        text.Append("\nRecent problems in the log (").Append(list.Count).Append(")\n");
        foreach (var line in list) text.Append("  ").Append(line).Append('\n');
        if (!string.IsNullOrWhiteSpace(errorLogTail)) text.Append("\nEnd of rustyllama-errors.log\n").Append(errorLogTail.TrimEnd()).Append('\n');
        return Redact(text.ToString());
    }
}
