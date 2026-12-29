// Grammar/EesLexer.g4
// Canonical ANTLR4 Lexer for LibreSolvE (strict superset of F-Chart EES)
// Specification: GRAMMAR.ebnf & COMPATIBILITY.md
lexer grammar EesLexer;

@lexer::members {
    private int _lastNonHiddenType = -1;
    private int _parenDepth = 0;
    // One entry per open '[': true when it opens an array literal rather than a subscript.
    private readonly System.Collections.Generic.Stack<bool> _literalBrackets = new();
    private bool _afterArrayLiteral = false;

    private bool ShouldEmitImplicitSemi()
    {
        if (_parenDepth > 0) return false;
        return _lastNonHiddenType == ID
            || _lastNonHiddenType == NUMBER
            || _lastNonHiddenType == STRING_LITERAL
            || _lastNonHiddenType == UNIT_ANNOTATION
            || _lastNonHiddenType == RPAREN
            || _lastNonHiddenType == RBRACK
            || _lastNonHiddenType == RETURN
            || _lastNonHiddenType == END
            || _lastNonHiddenType == ENDIF
            || _lastNonHiddenType == ENDCASE;
    }

    public override Antlr4.Runtime.IToken Emit()
    {
        // The end of a line ends the equation. This is decided here, not by a condition in front of a rule: with one, ANTLR cannot
        // keep its start state and works out all rules again for every token, which made reading a text 20 times slower.
        if (Type == NEWLINE && ShouldEmitImplicitSemi())
        {
            Type = SEMI;
            Channel = Antlr4.Runtime.TokenConstants.DefaultChannel;
        }
        var token = base.Emit();
        if (token.Channel == Antlr4.Runtime.TokenConstants.DefaultChannel)
        {
            if (token.Type == LPAREN || token.Type == LBRACK) _parenDepth++;
            else if ((token.Type == RPAREN || token.Type == RBRACK) && _parenDepth > 0) _parenDepth--;
            _afterArrayLiteral = false;
            if (token.Type == LBRACK) _literalBrackets.Push(_lastNonHiddenType != ID && _lastNonHiddenType != CASE && _lastNonHiddenType != PRINT);
            else if (token.Type == RBRACK && _literalBrackets.Count > 0) _afterArrayLiteral = _literalBrackets.Pop();
            _lastNonHiddenType = token.Type;
        }
        return token;
    }
}

// --- Case-insensitive EES Reserved Keywords ---
FUNCTION   : F U N C T I O N ;
PROCEDURE  : P R O C E D U R E ;
SUBPROGRAM : S U B P R O G R A M ;
MODULE     : M O D U L E ;
DUPLICATE  : D U P L I C A T E ;
CALL       : C A L L ;
ENDIF      : E N D I F ;
ELSEIF     : E L S E I F ;
ENDCASE    : E N D C A S E ;
END        : E N D ;
CASE       : C A S E ;
PRINT      : P R I N T ;
IF         : I F ;
THEN       : T H E N ;
ELSE       : E L S E ;
REPEAT     : R E P E A T ;
UNTIL      : U N T I L ;
GOTO       : G O T O ;
RETURN     : R E T U R N ;
AND        : A N D ;
OR         : O R ;
NOT        : N O T ;

// --- Multi-char Operators (must precede single-char tokens) ---
POW        : '^' | '**' ;
ASSIGN     : ':=' ;
DOUBLECOLON: '::' ;
LE         : '<=' ;
GE         : '>=' ;
NEQ        : '<>' ;
CONCAT     : '||' ;
DOTDOT     : '..' ;

// --- Inline Units vs Array Subscripts ---
// Real EES inline units (`T = 50 [C]`, `U = 60 [W/m^2-K]`) follow a NUMBER
// literal (ignoring whitespace). Array subscripts (`X[5]`, `err[1..M]`)
// follow an ID. Tracking _lastNonHiddenType disambiguates both with zero
// conflict and delivers the unit string directly to NumberNode in the AST.
UNIT_ANNOTATION : '[' {_lastNonHiddenType == NUMBER || _lastNonHiddenType == RPAREN || _afterArrayLiteral}? ~[\r\n\]]+ ']' ;

// --- Single-char Operators & Delimiters ---
PLUS       : '+' ;
MINUS      : '-' ;
MUL        : '*' ;
DIV        : '/' ;
EQ         : '=' ;
LT         : '<' ;
GT         : '>' ;
COLON      : ':' ;
LPAREN     : '(' ;
RPAREN     : ')' ;
LBRACK     : '[' ;
RBRACK     : ']' ;
COMMA      : ',' ;
SEMI       : ';' ;
PERCENT    : '%' ;
HASH       : '#' ;

// --- Literals ---
// Require digits after '.' in FLOAT so `1..M` lexes cleanly as NUMBER DOTDOT ID.
NUMBER         : FLOAT | INT ;
STRING_LITERAL : '\'' ( '\'\'' | ~'\'' )* '\'' ;

// --- Directives ($UnitSystem, $IntegralTable, $IntegralAutoStep, $Include, ...) ---
DIRECTIVE : '$' [a-zA-Z] [a-zA-Z0-9_]* (~[\r\n])* ;

// --- Identifiers ---
// Standard EES variable names: start with letter, followed by letters, digits,
// underscores, backslash (`dy\dx`), prime ticks (`w``), bar-superscript (`g|o`),
// dot-property (`Flywheel.angle`), percent (`Excess%`), inline ampersand (`h&g`), and optional trailing '$', '#' or '#$'.
ID : [a-zA-Z] ( [a-zA-Z0-9_\\`%] | '|' [a-zA-Z0-9_] | '.' [a-zA-Z_] | '&' [a-zA-Z0-9_] )* ('$' [a-zA-Z0-9_]* | '#' '$'?)? ;   // Lookup$Row

// --- Comments (EES-manual.pdf Ch. 1 Rule 3: ONLY { } and " ") ---
// Brace comments support arbitrary nesting: { outer { inner } }.
// '//' to the end of the line is a comment too: EES's own component library uses it. '/* */' is not one.
COMMENT_BRACE : '{' BRACE_CONTENT* '}' -> channel(HIDDEN) ;
COMMENT_QUOTE : '"' ( '""' | ~'"' )* '"' -> channel(HIDDEN) ;

// --- Line Continuation & Newline Statement Termination (canonical EES) ---
// EES equations end at newline (unless inside parens/brackets, after '&', or
// after a binary operator) so a following line starting with `-x + y = 0` or
// `-LAP(u) = f` is NEVER concatenated onto the previous equation's RHS.
// Horizontal whitespace (WS) is kept separate from NEWLINE so trailing spaces
// before '\n' never suppress the end of the equation. Emit() turns NEWLINE into SEMI.
LINE_CONT : '&' [ \t]* '\r'? '\n' -> channel(HIDDEN) ;
NEWLINE   : ('\r'? '\n')+ -> channel(HIDDEN) ;

// --- Horizontal Whitespace (including CP1252 non-breaking space U+00A0) ---
COMMENT_LINE : '//' ~[\r\n]* -> channel(HIDDEN) ;
WS : [ \t\u00A0]+ -> channel(HIDDEN) ;

// --- Fragments ---
fragment BRACE_CONTENT : ~[{}] | '{' BRACE_CONTENT* '}' ;
fragment INT           : [0-9]+ ;
fragment FLOAT         : INT '.' [0-9]+ EXP? | INT '.' {InputStream.LA(1) != '.'}? EXP? | '.' [0-9]+ EXP? | INT EXP ;
fragment EXP           : [eE] [+\-]? INT ;

fragment A : [aA] ; fragment B : [bB] ; fragment C : [cC] ; fragment D : [dD] ;
fragment E : [eE] ; fragment F : [fF] ; fragment G : [gG] ; fragment H : [hH] ;
fragment I : [iI] ; fragment J : [jJ] ; fragment K : [kK] ; fragment L : [lL] ;
fragment M : [mM] ; fragment N : [nN] ; fragment O : [oO] ; fragment P : [pP] ;
fragment Q : [qQ] ; fragment R : [rR] ; fragment S : [sS] ; fragment T : [tT] ;
fragment U : [uU] ; fragment V : [vV] ; fragment W : [wW] ; fragment X : [xX] ;
fragment Y : [yY] ; fragment Z : [zZ] ;
