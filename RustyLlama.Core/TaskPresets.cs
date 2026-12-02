namespace RustyLlama;

public sealed record TaskPreset(string Id, string Label, string Instructions)
{
    public override string ToString() => Label;
}
public static class TaskPresets
{
    public static IReadOnlyList<TaskPreset> All { get; } = [
        new("balanced", "Balanced chat", "Be clear, concise and useful. Ask when essential information is missing."),
        new("coding", "Coding", "Prioritize correct, secure, stable and efficient code. Explain relevant tradeoffs and validation. Never invent test results."),
        new("reasoning", "Reasoning", "Check assumptions, evaluate alternatives, and give a concise justification and practical conclusion. State uncertainty.")
    ];
    public static TaskPreset Find(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All[0];
}
