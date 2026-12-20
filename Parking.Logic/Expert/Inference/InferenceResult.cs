namespace Parking.Logic.Expert.Inference;

public enum RuleApplicationStatus
{
    Fired,              // правило сработало, заключение принято
    Superseded,         // заключение вытеснено более сильным правилом
    RejectedByConflict  // конфликт исключающих заключений проигран по приоритету/степени
}

public sealed record PremiseTrace(string Literal, string FactKey, string FactText, double Degree);

public sealed record RuleApplication(
    string RuleId,
    string RuleName,
    string Category,
    string Formula,
    string Instantiation,
    string Explanation,
    double Degree,
    int Priority,
    IReadOnlyList<PremiseTrace> Premises,
    string ConclusionKey,
    string ConclusionText,
    RuleApplicationStatus Status,
    string? ConflictNote = null)
{
    public string StatusText => Status switch
    {
        RuleApplicationStatus.Fired => "сработало",
        RuleApplicationStatus.Superseded => "заменено более сильным выводом",
        RuleApplicationStatus.RejectedByConflict => "отклонено при разрешении конфликта",
        _ => Status.ToString()
    };

    public string Summary => $"{RuleId} {RuleName}: {Instantiation} ⇒ {ConclusionText}  [μ={Degree:F2}, {StatusText}]";
}

public sealed record ConflictDecision(string Predicate, string Winner, IReadOnlyList<string> Losers, string Reason);

public sealed record InferenceResult(
    IReadOnlyList<FactInfo> Facts,
    IReadOnlyList<RuleApplication> Applications,
    IReadOnlyList<ConflictDecision> Conflicts,
    int Iterations);

public static class ProofFormatter
{
    // Строит читаемую цепочку обоснования факта по происхождению.
    public static string Explain(InferenceResult result, string factKey, int depth = 0)
    {
        var map = result.Facts.ToDictionary(f => f.Key);
        var lines = new List<string>();
        var seen = new HashSet<string>();
        void Walk(string key, int level)
        {
            if (!map.TryGetValue(key, out var fact)) return;
            string pad = new(' ', level * 2);
            if (level > 0)
                lines.Add($"{pad}← {fact.RuleId} «{fact.RuleName}»: {fact.Display} (μ={fact.Degree:F2})");
            if (level > 4 || !seen.Add(key)) return;
            foreach (var premise in fact.PremiseKeys)
                Walk(premise, level + 1);
        }
        if (map.TryGetValue(factKey, out var root))
        {
            lines.Add($"{root.Display} (μ={root.Degree:F2})" +
                (root.IsGiven ? "  — факт наблюдения" : $"  — вывод правила {root.RuleId} «{root.RuleName}»"));
            seen.Add(root.Key);
            foreach (var premise in root.PremiseKeys) Walk(premise, 1);
        }
        return string.Join("\n", lines);
    }
}
