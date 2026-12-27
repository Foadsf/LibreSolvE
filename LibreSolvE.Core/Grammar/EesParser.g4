// Grammar/EesParser.g4
// Canonical ANTLR4 Parser for LibreSolvE (strict superset of F-Chart EES)
// Specification: GRAMMAR.ebnf & COMPATIBILITY.md
parser grammar EesParser;

options { tokenVocab=EesLexer; }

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
    : FUNCTION name=ID LPAREN params=paramList? RPAREN SEMI* body+=procStatement* END SEMI*
    ;

procedureDef
    : PROCEDURE name=ID LPAREN inputs=paramList? COLON outputs=paramList RPAREN SEMI* body+=procStatement* END SEMI*
    ;

subprogramDef
    : kind=(SUBPROGRAM | MODULE) name=ID LPAREN inputs=paramList? (COLON outputs=paramList)? RPAREN SEMI* body+=statement* END SEMI*
    ;

paramList
    : ID (COMMA ID)*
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
    : target=lvalue ASSIGN rhs=expression SEMI*
    ;

equation
    : lhs=expression EQ rhs=expression SEMI*
    ;

// --- Procedural Statements (inside FUNCTION and PROCEDURE bodies) ---
procStatement
    : (label=NUMBER COLON)? procStmtBody
    ;

procStmtBody
    : ifStatement           # ProcIfStmt
    | repeatStatement       # ProcRepeatStmt
    | procDuplicate         # ProcDuplicateStmt
    | DIRECTIVE             # ProcDirectiveStmt
    | procSimpleStatement   # ProcSimpleStmt
    ;

procSimpleStatement
    : target=lvalue op=(ASSIGN | EQ) rhs=expression SEMI*   # ProcAssignStmt
    | callStatement                                         # ProcCallStmt
    | GOTO target=NUMBER SEMI*                              # ProcGotoStmt
    | RETURN SEMI*                                          # ProcReturnStmt
    ;

ifStatement
    : IF cond=condition THEN SEMI* thenBody+=procStatement* (ELSE SEMI* elseBody+=procStatement*)? ENDIF SEMI*     # MultiLineIfStmt
    | IF cond=condition THEN thenStmt=procSimpleStatement (ELSE elseStmt=procSimpleStatement)?                      # SingleLineIfStmt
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
    | functionCall                                          # FuncCallAtom
    | arrayRange                                            # ArrayRangeAtom
    | arrayAccess                                           # ArrayAccessAtom
    | ID                                                    # VariableAtom
    | LPAREN expression RPAREN UNIT_ANNOTATION?             # ParenExpr
    ;

lvalue
    : arrayAccess                                           # ArrayLValue
    | ID                                                    # VarLValue
    ;

arrayAccess
    : baseName=ID LBRACK indices+=expression (COMMA indices+=expression)* RBRACK
    ;

arrayRange
    : baseName=ID LBRACK startExpr=expression DOTDOT endExpr=expression RBRACK
    ;

// Function calls support:
//   - Built-in IF(a, b, x, y, z) or IF(cond, t, f) via (ID | IF)
//   - Positional args: SIN(x), Integral(dydt, t, 0, t_sim, Dt)
//   - Named keyword args: Enthalpy(Water, T=100, P=101.325)
//   - Series args: SUM(X[i]^2, i=1, N), PRODUCT(j, j=1, 4)
functionCall
    : fname=(ID | IF) LPAREN callArgList? RPAREN
    ;

callArgList
    : callArg (COMMA callArg)*
    ;

callArg
    : key=ID EQ val=expression                                       # NamedArg
    | expression                                                     # PositionalArg
    ;
