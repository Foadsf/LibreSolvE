using System.Globalization;
using LibreSolvE.Core.Ast;
using LibreSolvE.Core.Properties;
using T = LibreSolvE.Core.Parsing.EesLexer;

namespace LibreSolvE.Core.Parsing;

/// <summary>
/// Reads equations, CALLs, DUPLICATE blocks and directives straight into the syntax tree, many times faster than the parser that ANTLR makes
/// from EesLexer.g4 and EesParser.g4. Those two files define the language. This class only accepts what it is sure of, and then gives the
/// tree that they give; it leaves the rest to them: functions, procedures, subprograms and every text with a mistake.
/// </summary>
internal sealed class EquationReader
{
    private const int Unreadable = -2, EndOfText = -1, DeepestNesting = 200;

    private readonly string _text;
    private readonly SourceLines? _lines;
    private int[] _type, _start, _end, _line;
    private int _count, _at, _depth;
    private bool _fluidExpected;
    private readonly string?[] _names = new string?[4096];

    public EquationReader(string text, SourceLines? lines)
    {
        (_text, _lines) = (text, lines);
        int size = text.Length / 3 + 16;
        (_type, _start, _end, _line) = (new int[size], new int[size], new int[size], new int[size]);
        Scan();
    }

    public bool AtEnd => _type[_at] == EndOfText;

    /// <summary>Where the statement that comes next begins: the place in the text and its line.</summary>
    public (int Index, int Line) Place => (_start[_at], _line[_at]);

    public bool AtDefinition => _type[_at] is T.FUNCTION or T.PROCEDURE or T.SUBPROGRAM or T.MODULE;

    /// <summary>Goes on with the token at a place in the text. False when there is none.</summary>
    public bool ContinueAt(int index)
    {
        while (_type[_at] >= 0 && _start[_at] < index) _at++;
        return _start[_at] == index && _type[_at] != Unreadable;
    }

    /// <summary>The next statement of the main program; null, without going on, when the grammar has to look at it.</summary>
    public StatementNode? Next()
    {
        int start = _at;
        (_depth, _fluidExpected) = (0, false);
        if (Statement() is { } read) return read;
        _at = start;
        return null;
    }

    // --- Tokens: the rules of EesLexer.g4 ---

    private void Scan()
    {
        string s = _text;
        int i = 0, line = 1, last = -1, open = 0;
        bool afterLiteral = false;
        var literals = new Stack<bool>();
        while (i < s.Length)
        {
            char c = s[i];
            int from = i, type;
            if (c is ' ' or '\t' or '\u00A0') { i++; continue; }
            if (c == '\n' || c == '\r' && At(i + 1) == '\n')
            {
                int first = line;
                while (At(i) == '\n' || At(i) == '\r' && At(i + 1) == '\n') { i += s[i] == '\r' ? 2 : 1; line++; }
                if (open > 0 || last is not (T.ID or T.NUMBER or T.STRING_LITERAL or T.UNIT_ANNOTATION or T.RPAREN or T.RBRACK or T.RETURN or T.END or T.ENDIF or T.ENDCASE)) continue;
                Add(T.SEMI, from, i, first);
                continue;
            }
            if (c is '{' or '"' || c == '/' && At(i + 1) == '/')
            {
                int end = c == '{' ? EndOfBraces(i) : c == '"' ? EndOfQuotes(i) : EndOfLine(i);
                if (end < 0) break;
                line += Lines(i, end);
                i = end;
                continue;
            }
            if (c == '&')
            {
                int end = i + 1;
                while (At(end) is ' ' or '\t') end++;
                if (At(end) == '\r') end++;
                if (At(end) != '\n') break;
                (i, line) = (end + 1, line + 1);
                continue;
            }
            if (char.IsAsciiLetter(c)) { i = EndOfName(i); type = Word(s.AsSpan(from, i - from)); }
            else if (char.IsAsciiDigit(c) || c == '.' && char.IsAsciiDigit(At(i + 1))) { i = EndOfNumber(i); type = T.NUMBER; }
            else if (c == '\'')
            {
                int end = EndOfQuotes(i);
                if (end < 0) break;
                (i, type) = (end, T.STRING_LITERAL);
            }
            else if (c == '[' && (last is T.NUMBER or T.RPAREN || afterLiteral) && EndOfUnit(i) is > 0 and var close) (i, type) = (close, T.UNIT_ANNOTATION);
            else if (c == '$' && char.IsAsciiLetter(At(i + 1))) { i = EndOfLine(i); type = T.DIRECTIVE; }
            else
            {
                (type, int length) = (c, At(i + 1)) switch
                {
                    ('*', '*') => (T.POW, 2), (':', '=') => (T.ASSIGN, 2), (':', ':') => (T.DOUBLECOLON, 2), ('<', '=') => (T.LE, 2), ('>', '=') => (T.GE, 2),
                    ('<', '>') => (T.NEQ, 2), ('|', '|') => (T.CONCAT, 2), ('.', '.') => (T.DOTDOT, 2),
                    ('^', _) => (T.POW, 1), ('+', _) => (T.PLUS, 1), ('-', _) => (T.MINUS, 1), ('*', _) => (T.MUL, 1), ('/', _) => (T.DIV, 1), ('=', _) => (T.EQ, 1),
                    ('<', _) => (T.LT, 1), ('>', _) => (T.GT, 1), (':', _) => (T.COLON, 1), ('(', _) => (T.LPAREN, 1), (')', _) => (T.RPAREN, 1), ('[', _) => (T.LBRACK, 1),
                    (']', _) => (T.RBRACK, 1), (',', _) => (T.COMMA, 1), (';', _) => (T.SEMI, 1), ('%', _) => (T.PERCENT, 1), ('#', _) => (T.HASH, 1),
                    _ => (Unreadable, 0)
                };
                if (type == Unreadable) break;
                i += length;
            }
            Add(type, from, i, line);
            if (type == T.STRING_LITERAL) line += Lines(from, i);
        }
        Put(i < s.Length ? Unreadable : EndOfText, i, i, line);

        char At(int index) => index < s.Length ? s[index] : '\0';

        void Add(int type, int from, int to, int onLine)
        {
            Put(type, from, to, onLine);
            if (type is T.LPAREN or T.LBRACK) open++;
            else if (type is T.RPAREN or T.RBRACK && open > 0) open--;
            afterLiteral = false;
            if (type == T.LBRACK) literals.Push(last is not (T.ID or T.CASE or T.PRINT));
            else if (type == T.RBRACK && literals.Count > 0) afterLiteral = literals.Pop();
            last = type;
        }

        void Put(int type, int from, int to, int onLine)
        {
            if (_count == _type.Length)
            {
                int size = _count * 2;
                Array.Resize(ref _type, size); Array.Resize(ref _start, size); Array.Resize(ref _end, size); Array.Resize(ref _line, size);
            }
            (_type[_count], _start[_count], _end[_count], _line[_count]) = (type, from, to, onLine);
            _count++;
        }

        int Lines(int from, int to) => s.AsSpan(from, to - from).Count('\n');

        int EndOfLine(int index)
        {
            int length = s.AsSpan(index).IndexOfAny('\r', '\n');
            return length < 0 ? s.Length : index + length;
        }

        int EndOfBraces(int index)
        {
            for (int depth = 0; index < s.Length; index++)
                if (s[index] == '{') depth++;
                else if (s[index] == '}' && --depth == 0) return index + 1;
            return -1;
        }

        // A quote that is written twice belongs to the text. Without an end after such a pair, the grammar decides.
        int EndOfQuotes(int index)
        {
            char quote = s[index++];
            for (; index < s.Length; index++)
                if (s[index] == quote && At(++index) != quote) return index;
            return -1;
        }

        int EndOfUnit(int index)
        {
            int length = s.AsSpan(index).IndexOfAny(']', '\r', '\n');
            return length > 1 && s[index + length] == ']' ? index + length + 1 : -1;
        }

        int EndOfNumber(int index)
        {
            bool digits = char.IsAsciiDigit(s[index]);
            while (char.IsAsciiDigit(At(index))) index++;
            if (At(index) == '.' && (char.IsAsciiDigit(At(index + 1)) || digits && At(index + 1) != '.'))
                for (index++; char.IsAsciiDigit(At(index));) index++;
            if (At(index) is not ('e' or 'E')) return index;
            int power = At(index + 1) is '+' or '-' ? index + 2 : index + 1;
            if (!char.IsAsciiDigit(At(power))) return index;
            while (char.IsAsciiDigit(At(power))) power++;
            return power;
        }

        int EndOfName(int index)
        {
            for (index++; ; index++)
            {
                char c = At(index), next = At(index + 1);
                if (InName(c) || c is '\\' or '`' or '%') continue;
                if (c is '|' or '&' && InName(next) || c == '.' && (char.IsAsciiLetter(next) || next == '_')) { index++; continue; }
                if (c == '#') return next == '$' ? index + 2 : index + 1;
                if (c != '$') return index;
                for (index++; InName(At(index));) index++;
                return index;
            }
        }

        static bool InName(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
    }

    private static int Word(ReadOnlySpan<char> word)
    {
        if (word.Length is < 2 or > 10) return T.ID;
        foreach (var (name, type) in Words)
            if (word.Length == name.Length && word.Equals(name, StringComparison.OrdinalIgnoreCase)) return type;
        return T.ID;
    }

    private static readonly (string, int)[] Words =
    {
        ("FUNCTION", T.FUNCTION), ("PROCEDURE", T.PROCEDURE), ("SUBPROGRAM", T.SUBPROGRAM), ("MODULE", T.MODULE), ("DUPLICATE", T.DUPLICATE), ("CALL", T.CALL),
        ("ENDIF", T.ENDIF), ("ELSEIF", T.ELSEIF), ("ENDCASE", T.ENDCASE), ("END", T.END), ("CASE", T.CASE), ("PRINT", T.PRINT), ("IF", T.IF), ("THEN", T.THEN),
        ("ELSE", T.ELSE), ("REPEAT", T.REPEAT), ("UNTIL", T.UNTIL), ("GOTO", T.GOTO), ("RETURN", T.RETURN), ("AND", T.AND), ("OR", T.OR), ("NOT", T.NOT)
    };

    // --- Statements and expressions: the rules of EesParser.g4 and what AstBuilderVisitor makes of them. Null is "not sure". ---

    private int Type => _type[_at];

    private bool Take(int type)
    {
        if (_type[_at] != type) return false;
        _at++;
        return true;
    }

    private void SkipSemicolons() { while (_type[_at] == T.SEMI) _at++; }

    private int LineOf(int token) => _lines?.Own(_line[token]) ?? _line[token];

    private N On<N>(N node, int token) where N : AstNode
    {
        node.Line = LineOf(token);
        return node;
    }

    /// <summary>The text of a token. A name that comes again is the same string.</summary>
    private string Text(int token)
    {
        var span = _text.AsSpan(_start[token], _end[token] - _start[token]);
        uint hash = 2166136261;
        foreach (char c in span) hash = (hash ^ c) * 16777619;
        ref string? known = ref _names[(hash ^ hash >> 12) & 4095];
        return known != null && span.SequenceEqual(known) ? known : known = span.ToString();
    }

    private StatementNode? Statement()
    {
        int start = _at;
        switch (Type)
        {
            case T.SEMI:
                SkipSemicolons();
                return On(new DirectiveNode(""), start);
            case T.DIRECTIVE:
                _at++;
                return On(new DirectiveNode(Text(start)), start);
            case T.CALL:
                _at++;
                int name = _at;
                if (!Take(T.ID) || !Take(T.LPAREN) || Arguments() is not { } inputs) return null;
                var outputs = new List<ExpressionNode>();
                if (Take(T.COLON))
                {
                    if (Type == T.RPAREN || Arguments() is not { } given) return null;
                    outputs = given;
                }
                if (!Take(T.RPAREN)) return null;
                SkipSemicolons();
                return On(new CallStatementNode(Text(name), inputs, outputs), start);
            case T.DUPLICATE:
                _at++;
                int index = _at;
                if (++_depth > DeepestNesting || !Take(T.ID) || !Take(T.EQ) || Expression() is not { } first || !Take(T.COMMA) || Expression() is not { } final) return null;
                SkipSemicolons();
                var body = new List<StatementNode>();
                while (Type != T.END)
                {
                    if (Statement() is not { } inner) return null;
                    body.Add(inner);
                }
                _at++;
                _depth--;
                SkipSemicolons();
                return On(new DuplicateNode(Text(index), first, final, body), start);
            default:
                if (Expression() is not { } left || !Take(T.EQ) || Expression() is not { } right) return null;
                // Without a line end or ';' only the grammar knows whether the equation goes on.
                if (Type is not (T.SEMI or T.END or EndOfText)) return null;
                SkipSemicolons();
                return On(new EquationNode(left, right), start);
        }
    }

    private ExpressionNode? Expression()
    {
        if (++_depth > DeepestNesting) return null;
        int start = _at;
        var left = Sum();
        while (left != null && Take(T.CONCAT)) left = Sum() is { } right ? On(new BinaryOperationNode(left, BinaryOperator.Concat, right), start) : null;
        _depth--;
        return left;
    }

    private ExpressionNode? Sum()
    {
        var left = Product();
        while (left != null && Type is T.PLUS or T.MINUS)
        {
            int sign = _at++;
            left = Product() is { } right ? On(new BinaryOperationNode(left, _type[sign] == T.PLUS ? BinaryOperator.Add : BinaryOperator.Subtract, right), sign) : null;
        }
        return left;
    }

    private ExpressionNode? Product()
    {
        var left = Signed();
        while (left != null && (Type == T.MUL || Type == T.DIV))
        {
            int sign = _at++;
            left = Signed() is { } right ? On(new BinaryOperationNode(left, _type[sign] == T.MUL ? BinaryOperator.Multiply : BinaryOperator.Divide, right), sign) : null;
        }
        return left;
    }

    private ExpressionNode? Signed()
    {
        int start = _at;
        if (Type == T.PLUS || Type == T.MINUS)
        {
            _at++;
            if (++_depth > DeepestNesting || Signed() is not { } operand) return null;
            _depth--;
            return On(new UnaryOperationNode(_type[start] == T.MINUS ? UnaryOperator.Minus : UnaryOperator.Plus, operand), start);
        }
        if (Atom() is not { } based) return null;
        if (!Take(T.POW)) return based;
        if (++_depth > DeepestNesting || Signed() is not { } power) return null;
        _depth--;
        return On(new BinaryOperationNode(based, BinaryOperator.Power, power), start);
    }

    private ExpressionNode? Atom()
    {
        int start = _at++;
        switch (_type[start])
        {
            case T.NUMBER:
                if (!double.TryParse(_text.AsSpan(_start[start], _end[start] - _start[start]), NumberStyles.Any, CultureInfo.InvariantCulture, out double value)) return null;
                return On(new NumberNode(value, Unit()), start);
            case T.STRING_LITERAL:
                return On(new StringLiteralNode(Text(start)), start);
            case T.PERCENT:
                return On(new VariableNode("%"), start);
            case T.HASH:
                return Take(T.ID) ? On(new StringLiteralNode($"'{Text(start + 1)}'"), start) : null;
            case T.LPAREN:
                return Expression() is { } inner && Take(T.RPAREN) ? inner : null;
            case T.LBRACK:
                var elements = new List<ExpressionNode>();
                do
                {
                    if (Expression() is not { } element) return null;
                    elements.Add(element);
                } while (Take(T.COMMA));
                if (!Take(T.RBRACK)) return null;
                // A unit after the closing bracket applies to every bare number: [10, 20] [m]
                if (Unit() is { } unit) elements = elements.Select(e => e is NumberNode { UnitAnnotation: null } n ? new NumberNode(n.Value, unit) { Line = n.Line } : e).ToList();
                return On(new ArrayLiteralNode(elements), start);
            case T.ID or T.IF when Type == T.LPAREN:
                return Function(start);
            case T.ID or T.CASE or T.PRINT:
                return Type == T.LBRACK ? Element(start) : On(new VariableNode(Text(start)), start);
            default:
                return null;
        }
    }

    private string? Unit() => Take(T.UNIT_ANNOTATION) ? Text(_at - 1)[1..^1].Trim() : null;

    private ExpressionNode? Element(int start)
    {
        _at++;
        var indices = new List<(ExpressionNode From, ExpressionNode? To)>(1);
        do
        {
            if (Expression() is not { } from) return null;
            ExpressionNode? to = null;
            if (Take(T.DOTDOT) && (to = Expression()) == null) return null;
            indices.Add((from, to));
        } while (Take(T.COMMA));
        if (!Take(T.RBRACK)) return null;
        string name = Text(start);
        int range = indices.FindIndex(i => i.To != null);
        if (range < 0) return On(new ArrayAccessNode(name, indices.ConvertAll(i => i.From)), start);
        var (first, last) = indices[range];
        if (indices.Count == 1) return On(new ArrayRangeNode(name, first, last!), start);
        return On(new ArrayRangeNode(name, first, last!, indices.Take(range).Select(i => i.From).ToList(),
            indices.Skip(range + 1).Select(i => i.To == null ? i.From : new IndexRangeNode(i.From, i.To)).ToList()), start);
    }

    private ExpressionNode? Function(int start)
    {
        _at++;
        string name = Text(start);
        bool outer = _fluidExpected;
        _fluidExpected = ThermophysicalProperties.IsPropertyFunction(name);
        var arguments = Arguments();
        _fluidExpected = outer;
        if (arguments == null || !Take(T.RPAREN)) return null;
        AstBuilderVisitor.NameSubstances(name, arguments, LineOf(start));
        return On(new FunctionCallNode(name, arguments), start);
    }

    /// <summary>What stands between the brackets of a call, up to the ')' or ':'. Places may be empty: Convert( , %)</summary>
    private List<ExpressionNode>? Arguments()
    {
        var read = new List<ExpressionNode>();
        if (Type is T.RPAREN or T.COLON) return read;
        while (true)
        {
            bool empty = Type is T.COMMA or T.RPAREN or T.COLON;
            if (empty)
            {
                // One at the end does not count.
                if (Type == T.COMMA) read.Add(EmptyArgNode.Instance);
            }
            else if (Argument() is { } argument) read.Add(argument);
            else return null;
            if (!Take(T.COMMA)) return read;
        }
    }

    private ExpressionNode? Argument()
    {
        int start = _at;
        if (Type == T.ID && _type[_at + 1] == T.EQ)
        {
            _at += 2;
            return Expression() is { } value ? On(new NamedArgNode(Text(start), value), start) : null;
        }
        if (Expression() is not { } given) return null;
        int last = _at - 1;
        if (last > start && _end[last] - 1 - _start[start] < 24 && (_fluidExpected || _type[last] == T.RPAREN))
        {
            string text = string.Concat(Enumerable.Range(start, last - start + 1).Select(Text));
            if (RealFluidLibrary.IsCompoundName(text)) return On(new StringLiteralNode(text), start);
        }
        return given;
    }
}
