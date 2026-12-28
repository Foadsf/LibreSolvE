// Grammar/EesParser.g4
// Canonical ANTLR4 Parser for LibreSolvE (strict superset of F-Chart EES)
// Specification: GRAMMAR.ebnf & COMPATIBILITY.md
parser grammar EesParser;

options { tokenVocab=EesLexer; }

@parser::members {
    /// <summary>
    /// Two equations on one line need a ';' between them, as in EES. Without this check `y = 7x` would
    /// quietly become `y = 7` followed by an equation starting with x. A comment also separates.
    /// </summary>
    private void RequireSeparator()
    {
        var next = TokenStream.LT(1);
        var last = TokenStream.LT(-1);
        if (next.Line != last.Line) return;
        if (next.Type is not (ID or NUMBER or STRING_LITERAL or LPAREN or CALL or DUPLICATE)) return;
        for (int i = last.TokenIndex + 1; i < next.TokenIndex; i++)
            if (!string.IsNullOrWhiteSpace(TokenStream.Get(i).Text)) return;
        // The fast first pass reports nothing: hand the text to the second one.
        if (ErrorHandler is BailErrorStrategy) throw new Antlr4.Runtime.Misc.ParseCanceledException();
        NotifyErrorListeners(next, $"an operator, a ';' or a new line is missing before '{next.Text}'", null);
    }
}

// --- Entry Rule ---
eesFile : topLevelItem* EOF ;

topLevelItem
    : functionDef           # FunctionDefItem
    | procedureDef          # ProcedureDefItem
    | subprogramDef         # SubprogramDefItem
    | statement             # MainStatementItem
    ;

// --- Subroutine Definitions ---
functionDef
    : FUNCTION name=ID LPAREN params=paramList? RPAREN SEMI* body+=procStatement* END ID? SEMI*
    ;

procedureDef
    : PROCEDURE name=ID LPAREN inputs=paramList? COLON outputs=paramList RPAREN SEMI* body+=procStatement* END ID? SEMI*
    ;

subprogramDef
    : kind=(SUBPROGRAM | MODULE) name=ID LPAREN inputs=paramList? (COLON outputs=paramList)? RPAREN SEMI* body+=statement* END ID? SEMI*
    ;

paramList
    : paramDecl (COMMA paramDecl)*
    ;

paramDecl
    : name=(ID | CASE | PRINT) (LBRACK indexSpec (COMMA indexSpec)* RBRACK)?
    ;

// --- Main-Scope & Subprogram/Module Statements ---
statement
    : duplicateStatement    # DuplicateStmt
    | callStatement         # CallStmt
    | DIRECTIVE             # DirectiveStatement
    | explicitAssignment    # ExplicitAssignStatement   // Rejected at main scope by AstBuilderVisitor
    | equation              # EquationStatement
    | SEMI+                 # EmptyStmt
    ;

duplicateStatement
    : DUPLICATE indexVar=ID EQ startExpr=expression COMMA endExpr=expression SEMI* body+=statement* END SEMI*
    ;

callStatement
    : CALL name=ID LPAREN inputs=callArgList? (COLON outputs=callArgList)? RPAREN SEMI*
    ;

// Explicit assignment (`:=`) at main scope: parsed so AstBuilderVisitor can
// report a precise, EES-faithful diagnostic error (COMPATIBILITY.md Rule 3).
explicitAssignment
    : target=lvalue ASSIGN rhs=expression {RequireSeparator();} SEMI*
    ;

equation
    : lhs=expression EQ rhs=expression {RequireSeparator();} SEMI*
    ;

// --- Procedural Statements (inside FUNCTION and PROCEDURE bodies) ---
procStatement
    : (label=NUMBER COLON)? procStmtBody
    | label=NUMBER COLON SEMI*
    ;

procStmtBody
    : ifStatement           # ProcIfStmt
    | caseStatement         # ProcCaseStmt
    | repeatStatement       # ProcRepeatStmt
    | procDuplicate         # ProcDuplicateStmt
    | DIRECTIVE             # ProcDirectiveStmt
    | procSimpleStatement   # ProcSimpleStmt
    ;

procSimpleStatement
    : target=lvalue op=(ASSIGN | EQ) rhs=expression {RequireSeparator();} SEMI*           # ProcAssignStmt
    | targetCall=functionCall op=(ASSIGN | EQ) rhs=expression {RequireSeparator();} SEMI* # ProcLookupAssignStmt
    | PRINT target=STRING_LITERAL? exprs=callArgList? SEMI*         # ProcPrintStmt
    | callStatement                                                 # ProcCallStmt
    | GOTO target=NUMBER SEMI*                                      # ProcGotoStmt
    | RETURN SEMI*                                                  # ProcReturnStmt
    ;

ifStatement
    : IF cond=condition THEN SEMI* thenBody+=procStatement*
      (ELSEIF elseIfConds+=condition THEN SEMI* elseIfBodies+=procStmtList)*
      (ELSE SEMI* elseBody+=procStatement*)? ENDIF SEMI*                                        # MultiLineIfStmt
    | IF cond=condition THEN thenStmt=procSimpleStatement (ELSE elseStmt=procSimpleStatement)?  # SingleLineIfStmt
    ;

procStmtList
    : procStatement*
    ;

caseStatement
    : CASE selector=expression SEMI* branches+=caseBranch* (ELSE DOUBLECOLON SEMI* elseBody+=procStatement*)? (ENDCASE | END)? SEMI*
    ;

caseBranch
    : matchVal=expression DOUBLECOLON SEMI* body+=procStatement*
    ;

repeatStatement
    : REPEAT SEMI* body+=procStatement* UNTIL cond=condition SEMI*
    ;

procDuplicate
    : DUPLICATE indexVar=ID EQ startExpr=expression COMMA endExpr=expression SEMI* body+=procStatement* END SEMI*
    ;

// --- Boolean Conditions (IF / UNTIL) ---
condition
    : left=condition OR right=condition                     # OrCond
    | left=condition AND right=condition                    # AndCond
    | NOT operand=condition                                 # NotCond
    | LPAREN condition RPAREN                               # ParenCond
    | left=expression op=(EQ | NEQ | LT | GT | LE | GE) right=expression # RelCond
    | expression                                            # ValueCond   // `If (useQuality) Then`: true when not zero
    ;

// --- Expressions (canonical EES precedence) ---
// Lowest -> Highest: || -> +/- -> */ -> unary +/- -> ^ (right-assoc) -> atom
expression
    : addExpr (CONCAT addExpr)*                             # ConcatExpr
    ;

addExpr
    : mulExpr (op+=(PLUS | MINUS) mulExpr)*                 # AddSubExpr
    ;

mulExpr
    : unaryExpr (op+=(MUL | DIV) unaryExpr)*                # MulDivExpr
    ;

unaryExpr
    : op=(PLUS | MINUS) unaryExpr                           # UnaryOpExpr
    | powerExpr                                             # PassPowerExpr
    ;

// Right-associative power binding tighter than unary minus:
// `-2^2` => `-(2^2) = -4`, `2^-3` => `2^(-3) = 0.125`, `2^3^2` => `2^(3^2) = 512`.
powerExpr
    : atom (POW unaryExpr)?                                 # PowExpr
    ;

// --- Atoms ---
atom
    : NUMBER UNIT_ANNOTATION?                               # NumberAtom
    | STRING_LITERAL                                        # StringAtom
    | PERCENT                                               # PercentAtom
    | HASH ID                                               # HashColAtom
    | LBRACK elems+=expression (COMMA elems+=expression)* RBRACK UNIT_ANNOTATION? # ArrayLiteralAtom
    | functionCall                                          # FuncCallAtom
    | arrayAccess                                           # ArrayAccessAtom
    | (ID | CASE | PRINT)                                   # VariableAtom
    | LPAREN expression RPAREN                              # ParenExpr
    ;

lvalue
    : arrayAccess                                           # ArrayLValue
    | (ID | CASE | PRINT)                                   # VarLValue
    ;

arrayAccess
    : baseName=(ID | CASE | PRINT) LBRACK indices+=indexSpec (COMMA indices+=indexSpec)* RBRACK
    ;

indexSpec
    : startExpr=expression (DOTDOT endExpr=expression)?
    ;

// Function calls support:
//   - Built-in IF(a, b, x, y, z) or IF(cond, t, f) via (ID | IF)
//   - Positional args: SIN(x), Integral(dydt, t, 0, t_sim, Dt)
//   - Named keyword args: Enthalpy(Water, T=100, P=101.325)
//   - Series args: SUM(X[i]^2, i=1, N), PRODUCT(j, j=1, 4)
//   - Optional omitted slots: Convert( , %), CALL Comp(a, b: x, )
functionCall
    : fname=(ID | IF) LPAREN callArgList? RPAREN
    ;

callArgList
    : callArg (COMMA callArgSlot)*
    | COMMA callArgSlot (COMMA callArgSlot)*
    ;

callArgSlot
    : callArg                                                        # PresentArgSlot
    |                                                                # EmptyArgSlot
    ;

callArg
    : key=ID EQ val=expression                                       # NamedArg
    | expression                                                     # PositionalArg
    ;
