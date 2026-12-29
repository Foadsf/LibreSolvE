namespace LibreSolvE.Core.Solver;

/// <summary>
/// Which equation can determine which variable, judged by the names in the equations alone. Works without recursion, because a chain of
/// equations can be as long as the model.
/// </summary>
public sealed class EquationStructure
{
    private readonly IReadOnlyList<List<int>> _variablesOf;
    /// <summary>The equation that determines a variable, or -1.</summary>
    public int[] EquationOf { get; }
    /// <summary>The variable that an equation determines, or -1.</summary>
    public int[] VariableOf { get; }
    public int Matched { get; private set; }

    /// <param name="variablesOf">For every equation the variables in it.</param>
    public EquationStructure(IReadOnlyList<List<int>> variablesOf, int variables)
    {
        _variablesOf = variablesOf;
        EquationOf = Enumerable.Repeat(-1, variables).ToArray();
        VariableOf = Enumerable.Repeat(-1, variablesOf.Count).ToArray();
        // Most equations have a free variable at hand; Hopcroft and Karp's phases then find paths for the rest.
        for (int e = 0; e < variablesOf.Count; e++)
            foreach (int v in variablesOf[e])
                if (EquationOf[v] < 0) { Join(e, v); break; }
        while (Phase()) { }
    }

    private void Join(int equation, int variable)
    {
        EquationOf[variable] = equation;
        VariableOf[equation] = variable;
        Matched++;
    }

    private bool Phase()
    {
        int count = _variablesOf.Count;
        var level = new int[count];
        Array.Fill(level, -1);
        var queue = new Queue<int>();
        for (int e = 0; e < count; e++) if (VariableOf[e] < 0) { level[e] = 0; queue.Enqueue(e); }
        bool open = false;
        while (queue.TryDequeue(out int e))
            foreach (int v in _variablesOf[e])
            {
                int next = EquationOf[v];
                if (next < 0) open = true;
                else if (level[next] < 0) { level[next] = level[e] + 1; queue.Enqueue(next); }
            }
        if (!open) return false;

        var at = new int[count];
        var path = new Stack<int>();
        int before = Matched;
        for (int start = 0; start < count; start++)
        {
            if (VariableOf[start] >= 0) continue;
            path.Clear();
            path.Push(start);
            while (path.TryPeek(out int e))
            {
                if (at[e] >= _variablesOf[e].Count) { level[e] = -1; path.Pop(); if (path.TryPeek(out int back)) at[back]++; continue; }
                int v = _variablesOf[e][at[e]], next = EquationOf[v];
                if (next >= 0)
                {
                    if (level[next] == level[e] + 1) path.Push(next); else at[e]++;
                    continue;
                }
                // A free variable: every equation on the path takes the one it stands at.
                foreach (int on in path) { int taken = _variablesOf[on][at[on]]; EquationOf[taken] = on; VariableOf[on] = taken; at[on]++; }
                Matched++;
                break;
            }
        }
        return Matched > before;
    }

    /// <summary>The variables that the equations leave open: each could be given a value.</summary>
    public List<int> Undetermined()
    {
        var having = new List<int>[EquationOf.Length];
        for (int e = 0; e < _variablesOf.Count; e++) foreach (int v in _variablesOf[e]) (having[v] ??= new()).Add(e);
        var seen = new bool[EquationOf.Length];
        var queue = new Queue<int>();
        for (int v = 0; v < seen.Length; v++) if (EquationOf[v] < 0) { seen[v] = true; queue.Enqueue(v); }
        while (queue.TryDequeue(out int v))
            foreach (int e in having[v] ?? new())
                if (VariableOf[e] is >= 0 and var other && !seen[other]) { seen[other] = true; queue.Enqueue(other); }
        return Enumerable.Range(0, seen.Length).Where(v => seen[v]).ToList();
    }

    /// <summary>The equations of which some are too many: they say more about their variables than there is to say.</summary>
    public List<int> Surplus()
    {
        var seen = new bool[_variablesOf.Count];
        var queue = new Queue<int>();
        for (int e = 0; e < seen.Length; e++) if (VariableOf[e] < 0) { seen[e] = true; queue.Enqueue(e); }
        while (queue.TryDequeue(out int e))
            foreach (int v in _variablesOf[e])
                if (EquationOf[v] is >= 0 and var other && !seen[other]) { seen[other] = true; queue.Enqueue(other); }
        return Enumerable.Range(0, seen.Length).Where(e => seen[e]).ToList();
    }

    /// <summary>Groups that depend on each other, those that others need first.</summary>
    /// <param name="needs">For every member the members it needs.</param>
    public static List<List<int>> Groups(IReadOnlyList<List<int>> needs)
    {
        int count = needs.Count, index = 0;
        var number = new int[count];
        Array.Fill(number, -1);
        var low = new int[count];
        var at = new int[count];
        var open = new bool[count];
        var members = new Stack<int>();
        var path = new Stack<int>();
        var groups = new List<List<int>>();
        for (int start = 0; start < count; start++)
        {
            if (number[start] >= 0) continue;
            Enter(start);
            while (path.TryPeek(out int v))
            {
                if (at[v] < needs[v].Count)
                {
                    int w = needs[v][at[v]++];
                    if (number[w] < 0) Enter(w);
                    else if (open[w]) low[v] = Math.Min(low[v], number[w]);
                    continue;
                }
                path.Pop();
                if (path.TryPeek(out int above)) low[above] = Math.Min(low[above], low[v]);
                if (low[v] != number[v]) continue;
                var group = new List<int>();
                int member;
                do { member = members.Pop(); open[member] = false; group.Add(member); } while (member != v);
                groups.Add(group);
            }
        }
        return groups;

        void Enter(int v)
        {
            number[v] = low[v] = index++;
            members.Push(v);
            open[v] = true;
            path.Push(v);
        }
    }
}
