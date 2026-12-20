using Parking.Logic.Expert.Knowledge;

namespace Parking.Logic.Expert.Inference;

// Рабочая память: множество фактов с нечёткими степенями истинности.
// Каждый цикл вывода пересобирает её из фактов-наблюдений (немонотонность:
// при исчезновении посылок прежние выводы отзываются).
public sealed class WorkingMemory
{
    private readonly Dictionary<string, FactEntry> facts = new();
    private int sequence;

    public IEnumerable<FactEntry> Entries => facts.Values.OrderBy(f => f.Sequence).ThenBy(f => f.Key);
    public int Count => facts.Count;

    public FactEntry? Find(string predicate, IReadOnlyList<string> terms) =>
        facts.TryGetValue(FactEntry.MakeKey(predicate, terms), out var entry) ? entry : null;

    public bool Find(string predicate, IReadOnlyList<string> terms, out FactEntry entry)
    {
        if (facts.TryGetValue(FactEntry.MakeKey(predicate, terms), out var found))
        {
            entry = found;
            return true;
        }
        entry = null!;
        return false;
    }

    public FactEntry AssertGiven(string predicate, IReadOnlyList<string> terms, double degree, string? why = null)
    {
        if (!double.IsFinite(degree) || degree <= 0) degree = 0;
        var key = FactEntry.MakeKey(predicate, terms);
        if (facts.TryGetValue(key, out var existing))
        {
            if (degree > existing.Degree + 1e-12)
                existing.Improve(degree, existing.RuleId, existing.RuleName, existing.PremiseKeys,
                    existing.Priority, why ?? existing.Why);
            return existing;
        }
        var entry = new FactEntry(predicate, terms, degree, sequence++, true, why: why);
        facts[key] = entry;
        return entry;
    }

    public bool AssertDerived(Literal conclusion, double degree, string ruleId, string ruleName,
        IReadOnlyList<string> premises, int priority, string? why)
    {
        if (!conclusion.IsGround) return false;
        var key = FactEntry.MakeKey(conclusion.Predicate, conclusion.Terms);
        if (facts.TryGetValue(key, out var existing))
        {
            // Факт-наблюдение сильнее или равен выводу — вывод его не перекрывает.
            if (existing.IsGiven && existing.Degree >= degree - 1e-12) return false;
            return existing.Improve(degree, ruleId, ruleName, premises, priority, why);
        }
        facts[key] = new FactEntry(conclusion.Predicate, conclusion.Terms, degree, sequence++,
            false, ruleId, ruleName, premises, priority, why);
        return true;
    }

    internal FactEntry Remove(string key)
    {
        facts.Remove(key, out var removed);
        return removed!;
    }

    public IReadOnlyList<FactEntry> Snapshot() => facts.Values
        .OrderBy(f => f.Sequence).ThenBy(f => f.Key).ToArray();

    // Совпадение факта с константным/связанным шаблоном (без переменных).
    public IEnumerable<(FactEntry Fact, double Degree)> MatchGround(string predicate,
        IReadOnlyList<string> terms, double threshold)
    {
        var key = FactEntry.MakeKey(predicate, terms);
        if (facts.TryGetValue(key, out var exact))
        {
            if (exact.Degree >= threshold) yield return (exact, exact.Degree);
            yield break;
        }
        foreach (var fact in facts.Values)
        {
            if (fact.Predicate != predicate || fact.Degree < threshold) continue;
            if (fact.Terms.Count != terms.Count) continue;
            bool ok = true;
            for (int i = 0; i < terms.Count; i++)
                if (!Literal.IsVariable(terms[i]) && fact.Terms[i] != terms[i]) { ok = false; break; }
            if (ok) yield return (fact, fact.Degree);
        }
    }
}
