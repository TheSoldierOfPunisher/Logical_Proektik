namespace Parking.Logic.Expert.Knowledge;

// Литерал логики предикатов с нечётким порогом срабатывания.
// Термины, начинающиеся с '?', — переменные правила; остальные — константы.
public sealed record Literal(string Predicate, IReadOnlyList<string> Terms, bool Negated = false,
    double Threshold = 0.05)
{
    public bool IsGround => Terms.All(t => !IsVariable(t));
    public static bool IsVariable(string term) => term.StartsWith('?');
    public static Literal Atom(string predicate, params string[] terms) => new(predicate, terms);
    public static Literal Not(string predicate, params string[] terms) => new(predicate, terms, true);

    public string Format(Func<string, string>? rename = null)
    {
        string Term(string t) => rename != null && IsVariable(t) ? rename(t) : t;
        var args = Terms.Count == 0 ? "" : string.Join(", ", Terms.Select(Term));
        string text = $"{Predicate}({args})";
        return Negated ? "НЕ " + text : text;
    }
}
