using Parking.Logic.Expert.Knowledge;

namespace Parking.Logic.Expert.Inference;

// Внутреннее представление факта в рабочей памяти с происхождением (ссылкой на правило).
public sealed class FactEntry
{
    public string Key { get; }
    public string Predicate { get; }
    public IReadOnlyList<string> Terms { get; }
    public double Degree { get; private set; }
    public bool IsGiven { get; }
    public string? RuleId { get; private set; }
    public string? RuleName { get; private set; }
    public IReadOnlyList<string> PremiseKeys { get; private set; }
    public int Priority { get; private set; }
    public int Sequence { get; }
    public string? Why { get; private set; }

    public string Display => Format(Predicate, Terms);
    public string Text => $"{Display}  μ={Degree:F2}";

    public FactEntry(string predicate, IReadOnlyList<string> terms, double degree, int sequence,
        bool given, string? ruleId = null, string? ruleName = null,
        IReadOnlyList<string>? premises = null, int priority = 0, string? why = null)
    {
        Predicate = predicate;
        Terms = terms.ToArray();
        Degree = Fuzzy.Clamp(degree);
        Sequence = sequence;
        IsGiven = given;
        RuleId = ruleId;
        RuleName = ruleName;
        PremiseKeys = premises?.ToArray() ?? [];
        Priority = priority;
        Why = why;
        Key = MakeKey(predicate, Terms);
    }

    public static string MakeKey(string predicate, IReadOnlyList<string> terms) =>
        $"{predicate}({string.Join(", ", terms)})";

    public static string Format(string predicate, IReadOnlyList<string> terms) =>
        $"{predicate}({string.Join(", ", terms)})";

    internal bool Improve(double degree, string? ruleId, string? ruleName,
        IReadOnlyList<string> premises, int priority, string? why)
    {
        if (Degree >= degree - 1e-12) return false;
        Degree = Fuzzy.Clamp(degree);
        RuleId = ruleId;
        RuleName = ruleName;
        PremiseKeys = premises.ToArray();
        Priority = priority;
        Why = why;
        return true;
    }

    internal FactInfo ToInfo() => new(Key, Predicate, Terms, Display, Degree, IsGiven, RuleId, RuleName,
        PremiseKeys, Priority, Sequence, Why);
}

public sealed record FactInfo(
    string Key,
    string Predicate,
    IReadOnlyList<string> Terms,
    string Display,
    double Degree,
    bool IsGiven,
    string? RuleId,
    string? RuleName,
    IReadOnlyList<string> PremiseKeys,
    int Priority,
    int Sequence,
    string? Why)
{
    public string Text => $"{Display}  μ={Degree:F2}";
}
