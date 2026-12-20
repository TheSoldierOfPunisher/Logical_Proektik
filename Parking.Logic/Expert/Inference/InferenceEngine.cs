using Parking.Logic.Expert.Knowledge;

namespace Parking.Logic.Expert.Inference;

// Прямой нечёткий вывод (forward chaining) с разрешением конфликтов.
// Поддерживаются:
//  • продукционные правила с нечёткими посылками (AND = min, сила правила = множитель);
//  • отрицание как неудача (NAF) для немонотонных правил;
//  • правила выбора с конфликтом по (приоритет, степень принадлежности);
//  • исключающие предикаты (из нескольких выводов остаётся сильнейший).
public sealed class InferenceEngine(KnowledgeBase knowledgeBase)
{
    private const int MaxIterations = 40;
    private const double MinDegree = 0.05;
    private readonly KnowledgeBase kb = knowledgeBase;

    public InferenceResult Run(WorkingMemory wm)
    {
        var applications = new List<RuleApplication>();
        var conflicts = new List<ConflictDecision>();
        int iterations = 0;

        // Слой 1: оценка мест.
        RunForward(wm, applications, kb.ByCategory(ParkingKnowledgeBase.Evaluation).ToArray(), ref iterations);

        // Слой 2: правила выбора лучшего места.
        RunSelection(wm, applications, conflicts, ref iterations);

        // Слой 3: цели и манёвры (после появления факта «выбрано»).
        var decisionRules = kb.ByCategory(ParkingKnowledgeBase.Evaluation)
            .Concat(kb.ByCategory(ParkingKnowledgeBase.Goal))
            .Concat(kb.ByCategory(ParkingKnowledgeBase.Manoeuvre)).ToArray();
        RunForward(wm, applications, decisionRules, ref iterations);
        ResolveExclusive(wm, applications, conflicts, kb.ByCategory(ParkingKnowledgeBase.Goal), Predicates.Goal);
        ResolveExclusive(wm, applications, conflicts, kb.ByCategory(ParkingKnowledgeBase.Manoeuvre), Predicates.Manoeuvre);

        // Слой 4: формирование режима управления для физического модуля.
        RunForward(wm, applications, kb.ByCategory(ParkingKnowledgeBase.Command).ToArray(), ref iterations);
        ResolveExclusive(wm, applications, conflicts, kb.ByCategory(ParkingKnowledgeBase.Command), Predicates.ControlMode);

        return new InferenceResult(
            wm.Snapshot().Select(f => f.ToInfo()).ToArray(),
            applications.ToArray(),
            conflicts.ToArray(),
            iterations);
    }

    private void RunForward(WorkingMemory wm, List<RuleApplication> apps, Rule[] rules, ref int iterations)
    {
        if (rules.Length == 0) return;
        var positive = rules.Where(r => r.Premises.All(p => !p.Negated)).ToArray();
        var negative = rules.Where(r => r.Premises.Any(p => p.Negated)).ToArray();
        for (int round = 0; round < MaxIterations; round++)
        {
            if (++iterations > MaxIterations * 6) return;
            bool changed = false;
            // Сначала насыщаем немонотонную часть: правила без отрицаний.
            for (int pass = 0; pass < MaxIterations; pass++)
            {
                bool passChanged = false;
                foreach (var rule in positive)
                    foreach (var match in MatchRule(rule, wm))
                        if (Fire(wm, apps, rule, match)) passChanged = true;
                if (!passChanged) break;
            }
            // Отрицания как неудача проверяются по устойчивой рабочей памяти.
            foreach (var rule in negative)
                foreach (var match in MatchRule(rule, wm))
                    if (Fire(wm, apps, rule, match)) changed = true;
            if (!changed) break;
        }
    }

    private bool Fire(WorkingMemory wm, List<RuleApplication> apps, Rule rule, Match match)
    {
        if (match.Degree < MinDegree) return false;
        string? conclusionKey = null;
        var conclusionTerms = InstantiateTerms(rule.Conclusion.Terms, match.Substitution);
        if (conclusionTerms == null) return false;
        conclusionKey = FactEntry.MakeKey(rule.Conclusion.Predicate, conclusionTerms);
        var groundConclusion = rule.Conclusion with { Terms = conclusionTerms };
        bool improved = wm.AssertDerived(groundConclusion, match.Degree, rule.Id, rule.Name,
            match.PremiseKeys, rule.Priority, rule.Explanation);
        if (!improved) return false;
        UpsertApplication(apps, CreateApplication(rule, match, conclusionKey, RuleApplicationStatus.Fired));
        return true;
    }

    private void RunSelection(WorkingMemory wm, List<RuleApplication> apps, List<ConflictDecision> conflicts,
        ref int iterations)
    {
        var rules = kb.Rules.Where(r => r.Kind == RuleKind.Selection).ToArray();
        if (rules.Length == 0) return;
        iterations++;
        var found = new List<(Rule Rule, Match Match, RuleApplication Application, string ConclusionKey, double Degree)>();

        foreach (var rule in rules)
            foreach (var match in MatchRule(rule, wm))
            {
                if (match.Degree < MinDegree) continue;
                var conclusionTerms = InstantiateTerms(rule.Conclusion.Terms, match.Substitution);
                if (conclusionTerms == null) continue;
                var key = FactEntry.MakeKey(rule.Conclusion.Predicate, conclusionTerms);
                var application = CreateApplication(rule, match, key, RuleApplicationStatus.Fired);
                found.Add((rule, match, application, key, match.Degree));
            }

        if (found.Count == 0) return;

        // Конфликт правил выбора: приоритет, затем степень принадлежности,
        // затем порядок появления кандидата (устойчивый выбор при равенстве).
        var ranked = found
            .OrderByDescending(f => f.Rule.Priority)
            .ThenByDescending(f => f.Degree)
            .ThenBy(f => f.Match.Order)
            .ToList();
        var winner = ranked[0];
        var losers = ranked.Skip(1).ToList();

        var winnerApplications = ranked.Where(f => f.ConclusionKey == winner.ConclusionKey).ToList();
        foreach (var item in winnerApplications)
        {
            if (ReferenceEquals(item.Application, winner.Application))
                apps.Add(item.Application);
            else
                apps.Add(item.Application with
                {
                    Status = RuleApplicationStatus.Superseded,
                    ConflictNote = $"Тот же кандидат уже выведен правилом {winner.Rule.Id}."
                });
        }

        foreach (var item in ranked.Where(f => f.ConclusionKey != winner.ConclusionKey))
        {
            bool sameRule = item.Rule.Id == winner.Rule.Id;
            apps.Add(item.Application with
            {
                Status = RuleApplicationStatus.RejectedByConflict,
                ConflictNote = sameRule
                    ? $"μ={item.Degree:F2} меньше, чем у победителя {winner.Application.ConclusionText}."
                    : $"Уступает правилу {winner.Rule.Id} (приоритет {winner.Rule.Priority} против {item.Rule.Priority})."
            });
        }

        var winnerTerms = InstantiateTerms(winner.Rule.Conclusion.Terms, winner.Match.Substitution)!;
        wm.AssertDerived(winner.Rule.Conclusion with { Terms = winnerTerms }, winner.Degree,
            winner.Rule.Id, winner.Rule.Name,
            winner.Match.PremiseKeys, winner.Rule.Priority, winner.Rule.Explanation);

        if (losers.Count > 0)
        {
            var parts = losers.Select(l => $"{FactEntry.Format(l.Rule.Conclusion.Predicate, InstantiateTerms(l.Rule.Conclusion.Terms, l.Match.Substitution)!)} " +
                $"(μ={l.Degree:F2}, {l.Rule.Id}, приоритет {l.Rule.Priority})");
            conflicts.Add(new ConflictDecision(Predicates.Chosen,
                winner.Application.ConclusionText + $" [{winner.Rule.Id}, приоритет {winner.Rule.Priority}]",
                parts.ToArray(),
                "Выбор максимальной степени принадлежности; при равной степени — более высокий приоритет (удержание прежней цели)."));
        }
    }

    private static void ResolveExclusive(WorkingMemory wm, List<RuleApplication> apps,
        List<ConflictDecision> conflicts, IEnumerable<Rule> rules, string predicate)
    {
        var entries = wm.Entries.Where(f => f.Predicate == predicate).ToList();
        if (entries.Count <= 1) return;
        var winner = entries.OrderByDescending(f => f.Priority).ThenByDescending(f => f.Degree)
            .ThenBy(f => f.Sequence).First();
        var losers = entries.Where(f => f.Key != winner.Key).ToList();
        foreach (var loser in losers)
        {
            wm.Remove(loser.Key);
            for (int i = 0; i < apps.Count; i++)
            {
                var app = apps[i];
                if (app.ConclusionKey != loser.Key || app.Status != RuleApplicationStatus.Fired) continue;
                apps[i] = app with
                {
                    Status = RuleApplicationStatus.RejectedByConflict,
                    ConflictNote = $"Вытеснено выводом {winner.Key} (приоритет {winner.Priority}, μ={winner.Degree:F2})."
                };
            }
        }
        conflicts.Add(new ConflictDecision(predicate, winner.Text,
            losers.Select(l => $"{l.Display} (μ={l.Degree:F2}, приоритет {l.Priority})").ToArray(),
            "Исключающий предикат: оставлен вывод с наибольшим приоритетом, затем степенью принадлежности."));
    }

    private static RuleApplication CreateApplication(Rule rule, Match match, string conclusionKey,
        RuleApplicationStatus status)
    {
        var instantiated = rule.Formula(v => match.Substitution.TryGetValue(v, out var value) ? value : v);
        var premises = match.PremiseTraces;
        var conclusionTerms = InstantiateTerms(rule.Conclusion.Terms, match.Substitution)!;
        var conclusionText = $"{FactEntry.Format(rule.Conclusion.Predicate, conclusionTerms)} (μ={match.Degree:F2})";
        return new RuleApplication(rule.Id, rule.Name, rule.Category, rule.Formula(), instantiated,
            rule.Explanation, match.Degree, rule.Priority, premises, conclusionKey, conclusionText,
            status);
    }

    private static void UpsertApplication(List<RuleApplication> apps, RuleApplication app)
    {
        // Если тот же факт перевыведен другим правилом/подстановкой, прежнее срабатывание помечаем вытесненным.
        for (int i = 0; i < apps.Count; i++)
        {
            var existing = apps[i];
            if (existing.ConclusionKey == app.ConclusionKey && existing.Status == RuleApplicationStatus.Fired &&
                (existing.RuleId != app.RuleId || existing.Instantiation != app.Instantiation))
                apps[i] = existing with
                {
                    Status = RuleApplicationStatus.Superseded,
                    ConflictNote = $"Перевыведено правилом {app.RuleId} (μ={app.Degree:F2})."
                };
        }
        int same = apps.FindIndex(a => a.RuleId == app.RuleId && a.Instantiation == app.Instantiation &&
            a.ConclusionKey == app.ConclusionKey);
        if (same >= 0) apps[same] = app;
        else apps.Add(app);
    }

    private static string[]? InstantiateTerms(IReadOnlyList<string> terms, Dictionary<string, string> subst)
    {
        var result = new string[terms.Count];
        for (int i = 0; i < terms.Count; i++)
        {
            var term = terms[i];
            if (Literal.IsVariable(term))
            {
                if (!subst.TryGetValue(term, out var value)) return null;
                result[i] = value;
            }
            else result[i] = term;
        }
        return result;
    }

    private sealed record Match(
        Dictionary<string, string> Substitution,
        List<(FactEntry Fact, Literal Literal)> Positive,
        List<(Literal Literal, double Degree)> Negative,
        List<string> PremiseKeys,
        List<PremiseTrace> PremiseTraces,
        double Degree,
        int Order);

    private static IEnumerable<Match> MatchRule(Rule rule, WorkingMemory wm)
    {
        var positives = rule.Premises.Where(p => !p.Negated).ToArray();
        var negatives = rule.Premises.Where(p => p.Negated).ToArray();
        var facts = wm.Entries.ToArray();
        var results = new List<Match>();
        var chosen = new List<(FactEntry Fact, Literal Literal)>();
        var subst = new Dictionary<string, string>();

        void Recurse(int index)
        {
            if (index == positives.Length)
            {
                var negTraces = new List<(Literal, double)>();
                foreach (var neg in negatives)
                {
                    if (ExistsMatch(facts, neg, subst)) return;
                    negTraces.Add((neg, 1.0));
                }
                double degree = chosen.Count == 0 ? 1.0 : chosen.Min(c => c.Fact.Degree);
                degree = Fuzzy.Scale(degree, rule.Strength);
                if (degree < MinDegree) return;
                var copy = new Dictionary<string, string>(subst);
                var positiveCopy = chosen.ToList();
                var keys = chosen.Select(c => c.Fact.Key).Distinct().ToList();
                var traces = chosen.Select(c => new PremiseTrace(
                    c.Literal.Format(v => copy.TryGetValue(v, out var val) ? val : v),
                    c.Fact.Key, c.Fact.Text, c.Fact.Degree)).ToList();
                foreach (var (lit, d) in negTraces)
                    traces.Add(new PremiseTrace(
                        lit.Format(v => copy.TryGetValue(v, out var val) ? val : v),
                        "-", "отсутствует (отрицание как неудача)", 1));
                int order = positiveCopy.Count == 0 ? int.MaxValue : positiveCopy.Min(c => c.Fact.Sequence);
                results.Add(new Match(copy, positiveCopy, negTraces, keys, traces, degree, order));
                return;
            }

            var literal = positives[index];
            foreach (var fact in facts)
            {
                if (fact.Predicate != literal.Predicate || fact.Degree < literal.Threshold) continue;
                if (fact.Terms.Count != literal.Terms.Count) continue;
                var next = new Dictionary<string, string>(subst);
                if (!Unify(literal.Terms, fact.Terms, next)) continue;
                var previous = subst;
                subst = next;
                chosen.Add((fact, literal));
                Recurse(index + 1);
                chosen.RemoveAt(chosen.Count - 1);
                subst = previous;
            }
        }

        Recurse(0);
        return results;
    }

    private static bool Unify(IReadOnlyList<string> pattern, IReadOnlyList<string> terms,
        Dictionary<string, string> subst)
    {
        for (int i = 0; i < pattern.Count; i++)
        {
            var p = pattern[i];
            if (Literal.IsVariable(p))
            {
                if (subst.TryGetValue(p, out var bound))
                {
                    if (bound != terms[i]) return false;
                }
                else subst[p] = terms[i];
            }
            else if (p != terms[i]) return false;
        }
        return true;
    }

    private static bool ExistsMatch(FactEntry[] facts, Literal negative, Dictionary<string, string> subst)
    {
        foreach (var fact in facts)
        {
            if (fact.Predicate != negative.Predicate || fact.Degree < negative.Threshold) continue;
            if (fact.Terms.Count != negative.Terms.Count) continue;
            bool ok = true;
            for (int i = 0; i < negative.Terms.Count && ok; i++)
            {
                var term = negative.Terms[i];
                if (Literal.IsVariable(term))
                {
                    if (subst.TryGetValue(term, out var bound) && bound != fact.Terms[i]) ok = false;
                }
                else if (term != fact.Terms[i]) ok = false;
            }
            if (ok) return true;
        }
        return false;
    }
}
