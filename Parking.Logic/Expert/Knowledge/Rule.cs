namespace Parking.Logic.Expert.Knowledge;

public enum RuleKind
{
    Forward,    // прямой вывод: посылки ⇒ заключение
    Selection   // выбор из конфликтующих кандидатов по (приоритет, степень)
}

// Продукционное правило базы знаний.
public sealed record Rule(
    string Id,
    string Name,
    string Category,
    IReadOnlyList<Literal> Premises,
    Literal Conclusion,
    int Priority = 0,
    double Strength = 1.0,
    RuleKind Kind = RuleKind.Forward,
    string Explanation = "")
{
    public string Formula(Func<string, string>? rename = null)
    {
        string left = string.Join(" ∧ ", Premises.Select(p => p.Format(rename) +
            (p.Threshold > 0.05 ? $" ≥ {p.Threshold:F2}" : "")));
        string right = Conclusion.Format(rename);
        return $"ЕСЛИ {left} ТО {right}";
    }
}
