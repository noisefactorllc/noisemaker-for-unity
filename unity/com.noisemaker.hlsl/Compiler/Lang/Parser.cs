// Parser.cs — recursive-descent parser, a 1:1 port of shaders/src/lang/parser.js
// (reference/01 §2-§7). Produces a ProgramNode AST.
//
// PARITY-CRITICAL behaviors replicated:
//  - Numeric +-*/ are CONSTANT-FOLDED at parse time in DOUBLE, left-to-right within a
//    precedence level; operands MUST be Number literals (else "Expected number")
//    (reference/01 §4.4). Math.PI = 3.141592653589793.
//  - HEX color parse: parseInt(pair,16)/255 in double; 3-digit char duplication; alpha
//    default 1.0; 8-digit alpha A/255 (reference/01 §5).
//  - Special-form transforms in order: from, osc (4-way heuristic), midi, audio, read,
//    read3d (reference/01 §4.2).
//  - memberTokenTypes / exprStartTokens / namespaceTokenTypes membership (reference/01 §2.1).
//  - `search` mandatory + position-restricted; `render` terminates the program;
//    duplicate render throws (reference/01 §3.1).
//  - Inline namespace `a.b()` forbidden; member-dot-then-call lookahead (reference/01 §4.2.2/§4.3).
//
// Pure C#, no UnityEngine. Throws DslSyntaxError. Namespace validity comes from the
// EffectRegistry (reference/01 §3.2: VALID_NAMESPACES is manifest-populated).

using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Noisemaker.Hlsl.Compiler
{
    public sealed class ParserOptions
    {
        public string SubchainArguments { get; set; }
    }

    public sealed class Parser
    {
        private readonly List<Token> _tokens;
        private int _current;
        private readonly EffectRegistry _registry;
        private readonly ParserOptions _options;
        private readonly bool _strictSubchainArguments;

        private List<string> _programSearchOrder; // null until `search` parsed
        private readonly NamespaceMeta _programNamespace = new NamespaceMeta();
        private ShadersDirective _programShaders;
        private MigrationDirective _programMigration;
        private SeedDirective _programSeed;
        private bool _parsingElementSeed;
        private static readonly Regex ShadersVersionRe = new Regex(@"^(0|[1-9][0-9]*)(?:\.(0|[1-9][0-9]*)){0,2}$", RegexOptions.Compiled);
        private static readonly Regex Shaders1xRe = new Regex(@"^1(?:\.(0|[1-9][0-9]*)){0,2}$", RegexOptions.Compiled);

        private static readonly HashSet<TokenType> ExprStart = new HashSet<TokenType>
        {
            TokenType.PLUS, TokenType.MINUS, TokenType.NUMBER, TokenType.HEX, TokenType.FUNC,
            TokenType.STRING, TokenType.IDENT, TokenType.OUTPUT_REF, TokenType.SOURCE_REF,
            TokenType.VOL_REF, TokenType.GEO_REF, TokenType.MESH_REF, TokenType.XYZ_REF,
            TokenType.VEL_REF, TokenType.RGBA_REF, TokenType.LPAREN, TokenType.LBRACKET,
            TokenType.TRUE, TokenType.FALSE
        };

        private static readonly HashSet<TokenType> MemberTokens = new HashSet<TokenType>
        {
            TokenType.IDENT, TokenType.SOURCE_REF, TokenType.OUTPUT_REF, TokenType.VOL_REF,
            TokenType.GEO_REF, TokenType.MESH_REF, TokenType.XYZ_REF, TokenType.VEL_REF,
            TokenType.RGBA_REF, TokenType.LET, TokenType.RENDER, TokenType.TRUE,
            TokenType.FALSE, TokenType.IF, TokenType.ELIF, TokenType.ELSE, TokenType.BREAK,
            TokenType.CONTINUE, TokenType.RETURN, TokenType.WRITE, TokenType.WRITE3D,
            TokenType.SUBCHAIN
        };

        private static readonly HashSet<TokenType> NamespaceTokens = new HashSet<TokenType>
        {
            TokenType.IDENT, TokenType.RENDER, TokenType.WRITE, TokenType.WRITE3D,
            TokenType.TRUE, TokenType.FALSE, TokenType.IF, TokenType.ELIF, TokenType.ELSE,
            TokenType.BREAK, TokenType.CONTINUE, TokenType.RETURN
        };

        private Parser(List<Token> tokens, EffectRegistry registry, ParserOptions options = null)
        {
            _tokens = tokens;
            _registry = registry;
            _options = options;
            _strictSubchainArguments = options != null && string.Equals(options.SubchainArguments, "strict", System.StringComparison.OrdinalIgnoreCase);
            _current = 0;
        }

        public static ProgramNode Parse(List<Token> tokens, EffectRegistry registry = null, ParserOptions options = null)
        {
            return new Parser(tokens, registry ?? new EffectRegistry(), options).ParseProgram();
        }

        // --- cursor helpers -------------------------------------------------

        private Token Peek() { return _tokens[_current]; }
        private Token TokenAt(int idx) { return (idx >= 0 && idx < _tokens.Count) ? _tokens[idx] : null; }
        private Token Advance() { return _tokens[_current++]; }
        private DslSyntaxError ParserError(string code, string message, Token token = null, int? explicitLine = null, int? explicitCol = null, DiagnosticSeverity? severityOverride = null)
        {
            object lineObj = token != null ? token.RawLine : (object)explicitLine;
            object colObj = token != null ? token.RawCol : (object)explicitCol;
            int line = token != null ? token.Line : (explicitLine ?? -1);
            int col = token != null ? token.Col : (explicitCol ?? -1);

            bool hasLocation = line > 0 && col > 0
                && !(lineObj is double dl && double.IsNaN(dl))
                && !(colObj is double dc && double.IsNaN(dc))
                && !(lineObj is float fl && float.IsNaN(fl))
                && !(colObj is float fc && float.IsNaN(fc));

            var diag = new Diagnostic
            {
                Code = code,
                Stage = DiagnosticTable.Stage(code),
                Severity = severityOverride ?? DiagnosticTable.Severity(code),
                Message = message,
                Location = hasLocation ? new DiagnosticLocation { Line = line, Column = col } : null,
                Span = null,
                Line = hasLocation ? (int?)line : null,
                Column = hasLocation ? (int?)col : null,
            };
            return new DslSyntaxError(message, diag);
        }

        private DslSyntaxError ParserErrorAt(string code, string core, Token token, string suffix = "", DiagnosticSeverity? severityOverride = null)
        {
            object lineObj = token != null ? token.RawLine : null;
            object colObj = token != null ? token.RawCol : null;
            string lineStr = DslSyntaxError.CoordStr(lineObj);
            string colStr = DslSyntaxError.CoordStr(colObj);
            string message = $"{core} at line {lineStr} col {colStr}{suffix}";
            return ParserError(code, message, token, severityOverride: severityOverride);
        }

        private Token Expect(TokenType type, string msg)
        {
            Token t = Peek();
            if (t.Type == type) return Advance();
            string code = type == TokenType.RPAREN ? "P002" : "P001";
            throw ParserErrorAt(code, msg, t);
        }

        private List<string> CollectComments()
        {
            var comments = new List<string>();
            while (Peek() != null && Peek().Type == TokenType.COMMENT)
                comments.Add(Advance().Lexeme);
            return comments;
        }

        // --- program (reference/01 §3.1) ------------------------------------

        private ProgramNode ParseProgram()
        {
            var plans = new List<Node>();
            var vars = new List<VarAssignNode>();
            OutputRefNode render = null;
            var trailingComments = new List<string>();

            while (Peek().Type != TokenType.EOF)
            {
                if (Peek().Type == TokenType.SEMICOLON) { Advance(); continue; }
                List<string> leadingComments = CollectComments();
                if (Peek().Type == TokenType.EOF)
                {
                    if (leadingComments.Count > 0) trailingComments.AddRange(leadingComments);
                    break;
                }
                if (Peek().Type == TokenType.SEARCH)
                {
                    if (plans.Count > 0 || vars.Count > 0 || render != null)
                    {
                        Token t = Peek();
                        throw ParserErrorAt("P004", "'search' directive must appear before other statements", t);
                    }
                    ParseSearchDirective();
                    continue;
                }
                if (IsSeedDirectiveStart())
                {
                    ParseSeedDirective(plans, vars, render);
                    continue;
                }
                if (IsShadersDirectiveStart())
                {
                    ParseShadersDirective(plans, vars, render);
                    continue;
                }
                if (IsMigrationDirectiveStart()) {
                    ParseMigrationDirective(plans, vars, render);
                    continue;
                }
                if (Peek().Type == TokenType.RENDER)
                {
                    if (render != null)
                    {
                        Token t = Peek();
                        throw ParserErrorAt("P005", "Duplicate render() directive", t);
                    }
                    render = ParseRenderDirective();
                    while (Peek().Type == TokenType.SEMICOLON) Advance();
                    if (leadingComments.Count > 0 && render != null)
                        render.LeadingComments = leadingComments;
                    List<string> trailing = CollectComments();
                    if (trailing.Count > 0) trailingComments.AddRange(trailing);
                    break; // render TERMINATES program parse (reference/01 §3.1d)
                }
                Node stmt = ParseStatement();
                if (leadingComments.Count > 0 && stmt != null) stmt.LeadingComments = leadingComments;
                if (stmt is VarAssignNode va)
                {
                    // Statement order: the number of plans written before this let
                    // (upstream parser.js planIndex, reference/01 §6.2).
                    va.PlanIndex = plans.Count;
                    vars.Add(va);
                }
                else if (stmt != null) plans.Add(stmt);
                while (Peek().Type == TokenType.SEMICOLON) Advance();
            }

            Expect(TokenType.EOF, "Expected end of input");
            if (_programSearchOrder == null || _programSearchOrder.Count == 0)
            {
                Token last = _tokens.Count > 0 ? _tokens[_tokens.Count - 1] : null;
                throw ParserError("P004", "Missing required 'search' directive. Every program must start with 'search <namespace>, ...' to specify namespace search order.", last);
            }

            var program = new ProgramNode
            {
                Plans = plans,
                Render = render,
                Vars = vars.Count > 0 ? vars : null,
                TrailingComments = trailingComments.Count > 0 ? trailingComments : null,
                Shaders = _programShaders,
                Migration = _programMigration,
                Seed = _programSeed
            };

            // namespace meta (deep copy, reference/01 §6.1).
            var meta = new NamespaceMeta { SearchOrder = new List<string>(_programSearchOrder) };
            foreach (var imp in _programNamespace.Imports)
                meta.Imports.Add(new NamespaceImport { Name = imp.Name, Source = imp.Source, Explicit = imp.Explicit });
            if (_programNamespace.Default != null)
                meta.Default = new NamespaceImport
                {
                    Name = _programNamespace.Default.Name,
                    Source = _programNamespace.Default.Source,
                    Explicit = _programNamespace.Default.Explicit
                };
            program.Namespace = meta;
            return program;
        }

        // `seed` begins the seed directive only where a statement could not begin:
        // a call (`seed(`) or a chain (`seed.`) is not a directive (parser.js
        // isSeedDirectiveStart).
        private bool IsSeedDirectiveStart()
        {
            Token t = Peek();
            if (t.Type != TokenType.IDENT || t.Lexeme != "seed") return false;
            Token nxt = TokenAt(_current + 1);
            return nxt != null && nxt.Type != TokenType.LPAREN && nxt.Type != TokenType.DOT;
        }

        // Parse the seed directive: seed <uint32> (parser.js parseSeedDirective).
        private void ParseSeedDirective(List<Node> plans, List<VarAssignNode> vars, OutputRefNode render)
        {
            Token t = Advance(); // consume 'seed'
            if (_programSeed != null)
                throw ParserErrorAt("P011", "Only one seed directive is allowed per program", t);
            if (plans.Count > 0 || vars.Count > 0 || render != null)
                throw ParserErrorAt("P011", "'seed' directive must appear before other statements", t);
            if (_programSearchOrder == null)
                throw ParserErrorAt("P011", "'seed' directive must follow the search directive", t);
            Token valueToken = Peek();
            if (valueToken.Type != TokenType.NUMBER || !Regex.IsMatch(valueToken.Lexeme, "^[0-9]+$") ||
                !double.TryParse(valueToken.Lexeme, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out double value) ||
                value > 4294967295.0)
                throw ParserErrorAt("P011", "The seed must be a whole number from 0 to 4294967295", valueToken);
            Advance();
            _programSeed = new SeedDirective { Value = value, LocLine = t.Line, LocCol = t.Col };
            while (Peek().Type == TokenType.SEMICOLON) Advance();
        }

        private bool IsMigrationDirectiveStart()
        {
            Token t = Peek();
            if (t.Type != TokenType.IDENT || t.Lexeme != "migration") return false;
            Token nxt = TokenAt(_current + 1);
            return nxt != null && nxt.Type != TokenType.LPAREN && nxt.Type != TokenType.DOT;
        }

        private void ParseMigrationDirective(List<Node> plans, List<VarAssignNode> vars, OutputRefNode render)
        {
            Token t = Advance();
            if (_programMigration != null) throw ParserErrorAt("P013", "Only one migration directive is allowed per program", t);
            if (plans.Count > 0 || vars.Count > 0 || render != null) throw ParserErrorAt("P013", "'migration' directive must appear before other statements", t);
            if (_programSearchOrder == null) throw ParserErrorAt("P013", "'migration' directive must follow the search directive", t);
            Token valueToken = Peek();
            if (valueToken.Type != TokenType.NUMBER || !Regex.IsMatch(valueToken.Lexeme, "^[0-9]+$") ||
                !double.TryParse(valueToken.Lexeme, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out double revision) || revision < 1 || revision > 4294967295.0)
                throw ParserErrorAt("P013", "The migration revision must be a whole number from 1 to 4294967295", valueToken);
            Advance();
            _programMigration = new MigrationDirective { Value = revision, LocLine = t.Line, LocCol = t.Col };
            while (Peek().Type == TokenType.SEMICOLON) Advance();
        }

        internal static bool IsProgramCameraStatement(ChainStatementNode stmt)
        {
            return stmt.Chain.Count == 1 && stmt.Chain[0] is CallNode c && c.Name == "camera" && stmt.Write == null && stmt.Write3d == null;
        }

        private bool IsShadersDirectiveStart()
        {
            Token t = Peek();
            if (t.Type != TokenType.IDENT || t.Lexeme != "shaders") return false;
            Token nxt = TokenAt(_current + 1);
            if (nxt == null || nxt.Type == TokenType.EOF || nxt.Type == TokenType.LPAREN ||
                nxt.Type == TokenType.DOT || nxt.Type == TokenType.EQUAL || nxt.Type == TokenType.COLON)
                return false;
            return true;
        }

        private void ParseShadersDirective(List<Node> plans, List<VarAssignNode> vars, OutputRefNode render)
        {
            Token t = Advance(); // consume 'shaders'
            if (_programShaders != null)
                throw ParserErrorAt("P014", "Only one shaders directive is allowed per program", t);
            if (plans.Count > 0 || vars.Count > 0 || render != null)
                throw ParserErrorAt("P014", "'shaders' directive must appear before other statements", t);
            if (_programSearchOrder == null)
                throw ParserErrorAt("P014", "'shaders' directive must follow the search directive", t);
            Token first = Peek();
            if (first.Type != TokenType.NUMBER || first.Line != t.Line)
                throw ParserErrorAt("P014", "Expected a 1.x version (1, 1.0, or 1.0.353) after shaders", first);
            string version = Advance().Lexeme;
            Token prev = first;
            while (Peek().Type == TokenType.NUMBER && Peek().Lexeme.StartsWith(".", System.StringComparison.Ordinal) &&
                   Peek().Line == prev.Line && Peek().Col == prev.Col + prev.Lexeme.Length)
            {
                prev = Advance();
                version += prev.Lexeme;
            }
            Token trailing = Peek();
            if (trailing.Type != TokenType.EOF && trailing.Type != TokenType.SEMICOLON &&
                trailing.Type != TokenType.COMMENT && trailing.Line == prev.Line)
                throw ParserErrorAt("P014", "Unexpected token after shaders version", trailing);
            if (!ShadersVersionRe.IsMatch(version) || !Shaders1xRe.IsMatch(version))
                throw ParserErrorAt("P014", "The shaders version '" + version + "' must be a 1.x version (1, 1.0, or 1.0.353)", first);
            _programShaders = new ShadersDirective { Value = version, LocLine = t.Line, LocCol = t.Col };
            while (Peek().Type == TokenType.SEMICOLON) Advance();
        }

        private void ParseSearchDirective()
        {
            if (_programSearchOrder != null)
            {
                Token t = Peek();
                throw ParserErrorAt("P004", "Only one search directive is allowed per program", t);
            }
            Advance(); // consume 'search'
            var namespaces = new List<string>();

            Token first = Peek();
            if (!NamespaceTokens.Contains(first.Type))
                throw ParserErrorAt("P004", "Expected namespace identifier after search", first);
            Advance();
            ValidateNamespace(first);
            namespaces.Add(first.Lexeme);

            while (Peek().Type == TokenType.COMMA)
            {
                Advance();
                Token nsTok = Peek();
                if (!NamespaceTokens.Contains(nsTok.Type))
                    throw ParserErrorAt("P004", "Expected namespace identifier after comma", nsTok);
                Advance();
                ValidateNamespace(nsTok);
                namespaces.Add(nsTok.Lexeme);
            }

            _programSearchOrder = namespaces;
            _programNamespace.Imports = new List<NamespaceImport>();
            foreach (string nm in namespaces)
                _programNamespace.Imports.Add(new NamespaceImport { Name = nm, Source = "search", Explicit = true });
            _programNamespace.Default = new NamespaceImport { Name = namespaces[0], Source = "search", Explicit = true };

            while (Peek().Type == TokenType.SEMICOLON) Advance();
        }

        private void ValidateNamespace(Token token)
        {
            string ns = token.Lexeme;
            if (_registry == null || !_registry.IsValidNamespace(ns))
            {
                string valid = "";
                if (_registry != null) valid = string.Join(", ", _registry.Namespaces);
                throw ParserErrorAt("P004", "Invalid namespace '" + ns + "'", token, suffix: ". Valid namespaces: " + valid);
            }
        }

        private OutputRefNode ParseRenderDirective()
        {
            Advance(); // consume 'render'
            Expect(TokenType.LPAREN, "Expect '('");
            if (Peek().Type != TokenType.OUTPUT_REF)
                throw ParserError("P005", "Expected output reference in render()", Peek());
            var outRef = new OutputRefNode { Name = Advance().Lexeme };
            Expect(TokenType.RPAREN, "Expect ')'");
            return outRef;
        }

        // --- statements (reference/01 §3.3) ---------------------------------

        private List<Node> ParseBlock()
        {
            Expect(TokenType.LBRACE, "Expect '{'");
            var body = new List<Node>();
            while (Peek().Type != TokenType.RBRACE)
            {
                body.Add(ParseStatement());
                while (Peek().Type == TokenType.SEMICOLON) Advance();
            }
            Expect(TokenType.RBRACE, "Expect '}'");
            return body;
        }

        private Node ParseStatement()
        {
            if (Peek().Type == TokenType.SEARCH)
            {
                Token t = Peek();
                throw ParserErrorAt("P004", "'search' directive is only allowed at the start of the program", t);
            }
            if (Peek().Type == TokenType.LET)
            {
                Advance();
                string name = Expect(TokenType.IDENT, "Expected identifier").Lexeme;
                Expect(TokenType.EQUAL, "Expect '='");
                if (!ExprStart.Contains(Peek().Type))
                {
                    Token t = Peek();
                    throw ParserErrorAt("P001", "Expected expression after '='", t);
                }
                Node expr = ParseAdditive();
                return new VarAssignNode { Name = name, Expr = expr };
            }

            switch (Peek().Type)
            {
                case TokenType.IF:
                {
                    Advance();
                    Expect(TokenType.LPAREN, "Expect '('");
                    Node condition = ParseAdditive();
                    Expect(TokenType.RPAREN, "Expect ')'");
                    List<Node> then = ParseBlock();
                    var elif = new List<ElifClause>();
                    while (Peek().Type == TokenType.ELIF)
                    {
                        Advance();
                        Expect(TokenType.LPAREN, "Expect '('");
                        Node ec = ParseAdditive();
                        Expect(TokenType.RPAREN, "Expect ')'");
                        List<Node> body = ParseBlock();
                        elif.Add(new ElifClause { Condition = ec, Then = body });
                    }
                    List<Node> elseBranch = null;
                    if (Peek().Type == TokenType.ELSE)
                    {
                        Advance();
                        elseBranch = ParseBlock();
                    }
                    return new IfStmtNode { Condition = condition, Then = then, Elif = elif, Else = elseBranch };
                }
                case TokenType.BREAK: Advance(); return new BreakNode();
                case TokenType.CONTINUE: Advance(); return new ContinueNode();
                case TokenType.RETURN:
                {
                    Advance();
                    if (ExprStart.Contains(Peek().Type))
                        return new ReturnNode { Value = ParseAdditive() };
                    return new ReturnNode();
                }
            }

            List<Node> chain = ParseChain("statement");
            Node write = null;
            Write3DTarget write3d = null;
            if (chain.Count > 0)
            {
                Node last = chain[chain.Count - 1];
                if (last is WriteNode wn) write = wn.Surface;
                else if (last is Write3DNode w3 ) write3d = new Write3DTarget { Tex3d = w3.Tex3d, Geo = w3.Geo };
            }
            return new ChainStatementNode { Chain = chain, Write = write, Write3d = write3d };
        }

        // --- chains (reference/01 §4.1) -------------------------------------

        private List<Node> ParseChain(string context)
        {
            Node firstCall = ParseCall();
            var calls = new List<Node> { firstCall };
            while (true)
            {
                int savedPos = _current;
                List<string> leadingComments = CollectComments();
                if (Peek().Type != TokenType.DOT)
                {
                    _current = savedPos; // comments belong to next statement
                    break;
                }
                Advance(); // consume '.'
                List<string> postDot = CollectComments();
                var allComments = new List<string>(leadingComments);
                allComments.AddRange(postDot);

                TokenType nextType = Peek().Type;
                if (nextType == TokenType.WRITE || nextType == TokenType.WRITE3D)
                {
                    if (context == "expression")
                    {
                        Token t = Peek();
                        throw ParserErrorAt("P005", "'.write()' is only allowed in statement context", t);
                    }
                    Node writeNode = ParseWriteCall();
                    if (allComments.Count > 0) writeNode.LeadingComments = allComments;
                    calls.Add(writeNode);
                    continue;
                }
                if (nextType == TokenType.SUBCHAIN)
                {
                    Node subchainNode = ParseSubchainCall();
                    if (allComments.Count > 0) subchainNode.LeadingComments = allComments;
                    calls.Add(subchainNode);
                    continue;
                }
                Node call = ParseCall();
                if (allComments.Count > 0) call.LeadingComments = allComments;
                calls.Add(call);
            }
            return calls;
        }

        private Node ParseOptionalWriteId()
        {
            Token t1 = TokenAt(_current + 1);
            Token t2 = TokenAt(_current + 2);
            if (Peek().Type == TokenType.COMMA &&
                t1 != null && t1.Type == TokenType.IDENT && t1.Lexeme == "_id" &&
                t2 != null && t2.Type == TokenType.COLON)
            {
                Advance(); // ','
                Advance(); // '_id'
                Advance(); // ':'
                return ParseArg();
            }
            return null;
        }

        private Node ParseWriteCall()
        {
            TokenType tokenType = Peek().Type;
            int tokenLine = Peek().Line;
            int tokenCol = Peek().Col;

            if (tokenType == TokenType.WRITE)
            {
                Advance();
                Expect(TokenType.LPAREN, "Expect '('");
                Node surface;
                switch (Peek().Type)
                {
                    case TokenType.OUTPUT_REF: surface = new OutputRefNode { Name = Advance().Lexeme }; break;
                    case TokenType.XYZ_REF: surface = new SurfaceRefNode(NodeKind.XyzRef) { Name = Advance().Lexeme }; break;
                    case TokenType.VEL_REF: surface = new SurfaceRefNode(NodeKind.VelRef) { Name = Advance().Lexeme }; break;
                    case TokenType.RGBA_REF: surface = new SurfaceRefNode(NodeKind.RgbaRef) { Name = Advance().Lexeme }; break;
                    case TokenType.MESH_REF: surface = new SurfaceRefNode(NodeKind.MeshRef) { Name = Advance().Lexeme }; break;
                    default:
                        if (Peek().Type == TokenType.IDENT && Peek().Lexeme == "none")
                            surface = new OutputRefNode { Name = Advance().Lexeme };
                        else
                            throw ParserErrorAt("P005", "write() requires an explicit surface reference (e.g., o0, o1, xyz0, vel0, rgba0, mesh0, none)", Peek());
                        break;
                }
                Node elemId = ParseOptionalWriteId();
                Expect(TokenType.RPAREN, "Expect ')'");
                return new WriteNode { Surface = surface, ElementId = elemId, LocLine = tokenLine, LocCol = tokenCol };
            }
            // WRITE3D
            Advance();
            Expect(TokenType.LPAREN, "Expect '('");
            Node tex3d;
            if (Peek().Type == TokenType.OUTPUT_REF) tex3d = new OutputRefNode { Name = Advance().Lexeme };
            else if (Peek().Type == TokenType.VOL_REF) tex3d = new SurfaceRefNode(NodeKind.VolRef) { Name = Advance().Lexeme };
            else if (Peek().Type == TokenType.IDENT) tex3d = new IdentNode { Name = Advance().Lexeme };
            else throw ParserErrorAt("P005", "Expected tex3d reference in write3d()", Peek());
            Expect(TokenType.COMMA, "Expect ',' between tex3d and geo in write3d()");
            Node geo;
            if (Peek().Type == TokenType.OUTPUT_REF) geo = new OutputRefNode { Name = Advance().Lexeme };
            else if (Peek().Type == TokenType.GEO_REF) geo = new SurfaceRefNode(NodeKind.GeoRef) { Name = Advance().Lexeme };
            else if (Peek().Type == TokenType.IDENT) geo = new IdentNode { Name = Advance().Lexeme };
            else throw ParserErrorAt("P005", "Expected geo reference in write3d()", Peek());
            Node elemId3 = ParseOptionalWriteId();
            Expect(TokenType.RPAREN, "Expect ')'");
            return new Write3DNode { Tex3d = tex3d, Geo = geo, ElementId = elemId3, LocLine = tokenLine, LocCol = tokenCol };
        }

        private Node ParseSubchainCall()
        {
            Token subchainToken = Peek();
            int tokenLine = subchainToken.Line;
            int tokenCol = subchainToken.Col;
            Advance(); // consume 'subchain'
            Expect(TokenType.LPAREN, "Expect '(' after subchain");

            var argDiagnostics = new List<Diagnostic>();

            void ReportArgIssue(string code, string message, Token token)
            {
                if (_strictSubchainArguments)
                {
                    throw ParserError(code, message, token, severityOverride: DiagnosticSeverity.Error);
                }

                object lineObj = token != null ? token.RawLine : null;
                object colObj = token != null ? token.RawCol : null;
                int line = token != null ? token.Line : -1;
                int col = token != null ? token.Col : -1;

                bool hasLocation = line > 0 && col > 0
                    && !(lineObj is double dl && double.IsNaN(dl))
                    && !(colObj is double dc && double.IsNaN(dc))
                    && !(lineObj is float fl && float.IsNaN(fl))
                    && !(colObj is float fc && float.IsNaN(fc));

                argDiagnostics.Add(new Diagnostic
                {
                    Code = code,
                    Stage = DiagnosticTable.Stage(code),
                    Severity = DiagnosticTable.Severity(code),
                    Message = message,
                    Location = hasLocation ? new DiagnosticLocation { Line = line, Column = col } : null,
                    Span = null,
                    Line = hasLocation ? (int?)line : null,
                    Column = hasLocation ? (int?)col : null,
                });
            }

            string nameVal = null;
            string idVal = null;
            int? iterationsVal = null;
            var kwargs = new HashSet<string>();

            if (Peek().Type != TokenType.RPAREN)
            {
                if (Peek().Type == TokenType.STRING)
                {
                    nameVal = Advance().Lexeme; // positional name
                    kwargs.Add("name");
                }
                else if (Peek().Type == TokenType.IDENT && TokenAt(_current + 1)?.Type == TokenType.COLON)
                {
                    while (Peek().Type == TokenType.IDENT && TokenAt(_current + 1)?.Type == TokenType.COLON)
                    {
                        Token keyToken = Advance();
                        string key = keyToken.Lexeme;
                        Advance(); // consume ':'
                        // DSL LOOPS: `iterations:` takes a NUMBER; name/id remain STRING
                        // (reference subchain only had name/id strings — this is additive
                        // and does not alter the string-arg path).
                        if (key == "iterations")
                        {
                            if (Peek().Type != TokenType.NUMBER)
                                throw ParserErrorAt("P006", "Expected number value for subchain iterations", Peek());
                            double n = double.Parse(Advance().Lexeme, System.Globalization.CultureInfo.InvariantCulture);
                            iterationsVal = (int)System.Math.Floor(n);
                            if (iterationsVal < 1) iterationsVal = 1;
                        }
                        else
                        {
                            if (Peek().Type != TokenType.STRING)
                                throw ParserErrorAt("P006", "Expected string value for subchain " + key, Peek());
                            string val = Advance().Lexeme;
                            string keyLineStr = DslSyntaxError.CoordStr(keyToken.RawLine);
                            string keyColStr = DslSyntaxError.CoordStr(keyToken.RawCol);

                            if (key != "name" && key != "id")
                            {
                                ReportArgIssue(
                                    "P008",
                                    $"Unknown subchain argument '{key}' at line {keyLineStr} col {keyColStr}. Valid keys: name, id. The value is discarded.",
                                    keyToken
                                );
                            }
                            else if (kwargs.Contains(key))
                            {
                                ReportArgIssue(
                                    "P009",
                                    $"Duplicate subchain argument '{key}' at line {keyLineStr} col {keyColStr}. The last value wins.",
                                    keyToken
                                );
                            }

                            kwargs.Add(key);
                            if (key == "name") nameVal = val;
                            else if (key == "id") idVal = val;
                        }

                        if (Peek().Type == TokenType.COMMA)
                        {
                            Advance();
                        }
                        else if (Peek().Type == TokenType.IDENT && TokenAt(_current + 1)?.Type == TokenType.COLON)
                        {
                            Token nextTok = Peek();
                            string nextLineStr = DslSyntaxError.CoordStr(nextTok.RawLine);
                            string nextColStr = DslSyntaxError.CoordStr(nextTok.RawCol);
                            ReportArgIssue(
                                "P010",
                                $"Missing ',' between subchain arguments at line {nextLineStr} col {nextColStr}",
                                nextTok
                            );
                        }
                    }
                }
            }
            Expect(TokenType.RPAREN, "Expect ')' after subchain arguments");
            Expect(TokenType.LBRACE, "Expect '{' to start subchain body");

            var body = new List<Node>();
            while (Peek().Type != TokenType.RBRACE)
            {
                List<string> leadingComments = CollectComments();
                if (Peek().Type == TokenType.RBRACE) break;
                if (Peek().Type != TokenType.DOT)
                    throw ParserErrorAt("P006", "Expected '.' before chain element in subchain body", Peek());
                Advance(); // consume '.'
                List<string> postDot = CollectComments();
                var allComments = new List<string>(leadingComments);
                allComments.AddRange(postDot);
                Node call = ParseCall();
                if (allComments.Count > 0) call.LeadingComments = allComments;
                body.Add(call);
            }
            Expect(TokenType.RBRACE, "Expect '}' to end subchain body");
            if (body.Count == 0)
                throw ParserErrorAt("P006", "Subchain body cannot be empty", subchainToken);

            return new SubchainNode
            {
                Name = nameVal,
                Id = idVal,
                Iterations = iterationsVal,
                Body = body,
                LocLine = tokenLine,
                LocCol = tokenCol,
                SubchainArgumentDiagnostics = argDiagnostics.Count > 0 ? argDiagnostics : null
            };
        }

        // --- calls (reference/01 §4.2) --------------------------------------

        private Node ParseCall()
        {
            Token nameToken = Expect(TokenType.IDENT, "Expected identifier");
            // Inline namespace `a.b()` forbidden (reference/01 §4.2.2).
            if (Peek().Type == TokenType.DOT)
            {
                Token next = TokenAt(_current + 1);
                if (next != null && next.Type == TokenType.IDENT)
                {
                    Token after = TokenAt(_current + 2);
                    if (after != null && after.Type == TokenType.LPAREN)
                        throw ParserErrorAt(
                            "P007",
                            "Inline namespace syntax '" + nameToken.Lexeme + "." + next.Lexeme +
                            "()' is not allowed. Use 'search " + nameToken.Lexeme +
                            "' at the start of the program instead,", nameToken);
                }
            }
            Expect(TokenType.LPAREN, "Expect '('");
            var args = new List<Node>();
            OrderedKwargs kwargs = null;
            bool keyword = false;
            bool positional = false;
            bool allowMixed = nameToken.Lexeme == "midi" || nameToken.Lexeme == "audio" ||
                              nameToken.Lexeme == "read" || nameToken.Lexeme == "read3d";
            if (Peek().Type != TokenType.RPAREN)
            {
                while (true)
                {
                    if (Peek().Type == TokenType.IDENT && TokenAt(_current + 1)?.Type == TokenType.COLON)
                    {
                        if (positional && !allowMixed)
                        {
                            Token t = Peek();
                            throw ParserErrorAt("P007", "Cannot mix positional and keyword arguments", t);
                        }
                        keyword = true;
                        if (kwargs == null) kwargs = new OrderedKwargs();
                        ParseKwarg(kwargs);
                    }
                    else
                    {
                        if (keyword && !allowMixed)
                        {
                            Token t = Peek();
                            throw ParserErrorAt("P007", "Cannot mix positional and keyword arguments", t);
                        }
                        positional = true;
                        args.Add(ParseArg());
                    }
                    if (Peek().Type != TokenType.COMMA) break;
                    Advance();
                    if (Peek().Type == TokenType.RPAREN) break;
                }
            }
            Expect(TokenType.RPAREN, "Expect ')'");

            var call = new CallNode { Name = nameToken.Lexeme, Args = args };
            if (keyword) call.Kwargs = kwargs;
            if (kwargs != null && kwargs.Has("_seed"))
            {
                call.LocLine = nameToken.Line;
                call.LocCol = nameToken.Col;
            }

            // Special-form transforms (reference/01 §4.2, in this order).
            if (nameToken.Lexeme == "from") return TransformFrom(call, nameToken);
            if (nameToken.Lexeme == "osc")
            {
                bool hasTypeKwarg = kwargs != null && kwargs.Has("type");
                bool firstArgIsOscKind = args.Count > 0 && (
                    (args[0] is MemberNode m && m.Path.Count > 0 && m.Path[0] == "oscKind") ||
                    (args[0] is IdentNode id && OscKindNames.Contains(id.Name)));
                bool isBareOsc = args.Count == 0 && (kwargs == null || kwargs.Count == 0);
                bool hasOnlyOscKwargs = kwargs != null && kwargs.Count > 0 && AllOscKwargs(kwargs);
                if (hasTypeKwarg || firstArgIsOscKind || isBareOsc || hasOnlyOscKwargs)
                    return TransformOsc(call, nameToken);
                // else fall through: synth.osc generator effect
            }
            if (nameToken.Lexeme == "midi") return TransformMidi(call, nameToken);
            if (nameToken.Lexeme == "audio") return TransformAudio(call, nameToken);
            if (nameToken.Lexeme == "read")
            {
                Node surface = args.Count > 0 ? args[0]
                    : (kwargs != null ? (kwargs.Get("tex") ?? kwargs.Get("surface")) : null);
                var node = new ReadNode
                {
                    Surface = surface,
                    ElementId = kwargs?.Get("_id"),
                    LocLine = nameToken.Line,
                    LocCol = nameToken.Col
                };
                Node skip = kwargs?.Get("_skip");
                if (skip is BooleanNode sb && sb.Value) node.Skip = true;
                return node;
            }
            if (nameToken.Lexeme == "read3d")
            {
                Node tex3d = args.Count > 0 ? args[0] : (kwargs != null ? kwargs.Get("tex3d") : null);
                Node geo = args.Count > 1 ? args[1] : (kwargs != null ? kwargs.Get("geo") : null);
                var node = new Read3DNode
                {
                    Tex3d = tex3d,
                    Geo = geo,
                    ElementId = kwargs?.Get("_id"),
                    LocLine = nameToken.Line,
                    LocCol = nameToken.Col
                };
                Node skip = kwargs?.Get("_skip");
                if (skip is BooleanNode sb && sb.Value) node.Skip = true;
                return node;
            }
            return call;
        }

        private static readonly HashSet<string> OscKwargKeys =
            new HashSet<string> { "type", "min", "max", "speed", "offset", "seed" };

        private static readonly HashSet<string> OscKindNames =
            new HashSet<string> { "sine", "tri", "saw", "sawInv", "square", "noise", "noise1d", "noise2d" };

        private static bool AllOscKwargs(OrderedKwargs kw)
        {
            foreach (string k in kw.Keys) if (!OscKwargKeys.Contains(k)) return false;
            return true;
        }

        private Node ParseArg() { return ParseAdditive(); }

        private void ParseKwarg(OrderedKwargs obj)
        {
            string key = Expect(TokenType.IDENT, "Expected identifier").Lexeme;
            Expect(TokenType.COLON, "Expect ':'");
            if (!ExprStart.Contains(Peek().Type))
            {
                Token t = Peek();
                throw ParserErrorAt("P001", "Expected expression after '='", t);
            }
            if (key != "_seed")
            {
                obj.Set(key, ParseArg());
                return;
            }
            bool outer = _parsingElementSeed;
            _parsingElementSeed = true;
            try
            {
                int start = _current;
                Node seed = ParseArg();
                if (seed is NumberNode || seed is StringNode || seed is BooleanNode)
                {
                    while (start < _current - 1 && (_tokens[start].Type == TokenType.MINUS ||
                        _tokens[start].Type == TokenType.PLUS || _tokens[start].Type == TokenType.LPAREN)) start++;
                    seed.LocLine = _tokens[start].Line;
                    seed.LocCol = _tokens[start].Col;
                }
                obj.Set(key, seed);
            }
            finally { _parsingElementSeed = outer; }
        }

        // --- special-form transforms (reference/01 §4.6 / §7) ---------------

        private Node TransformFrom(CallNode call, Token nameToken)
        {
            void Fail(string message) { throw ParserErrorAt("P007", message, nameToken); }
            if (call.Kwargs != null && call.Kwargs.Count > 0) Fail("'from' does not support named arguments");
            if (call.Args.Count != 2) Fail("'from' requires exactly two arguments (namespace, call)");

            Node namespaceArg = call.Args[0];
            Node targetArg = call.Args[1];
            string namespaceName = null;
            if (namespaceArg is IdentNode idn) namespaceName = idn.Name;
            else if (namespaceArg is MemberNode mn) namespaceName = string.Join(".", mn.Path);
            else Fail("'from' namespace argument must be an identifier");
            if (string.IsNullOrEmpty(namespaceName)) Fail("'from' namespace argument must be non-empty");

            CallNode targetCall = null;
            if (targetArg is CallNode tc) targetCall = tc;
            else if (targetArg is ChainNode chn && chn.Chain.Count == 1 && chn.Chain[0] is CallNode hc) targetCall = hc;
            if (targetCall == null) Fail("'from' second argument must be a call expression");

            var replacement = new CallNode
            {
                Name = targetCall.Name,
                Args = new List<Node>(targetCall.Args)
            };
            if (targetCall.Kwargs != null)
            {
                var kw = new OrderedKwargs();
                foreach (string k in targetCall.Kwargs.Keys) kw.Set(k, targetCall.Kwargs.Get(k));
                replacement.Kwargs = kw;
            }
            replacement.Namespace = new NamespaceOverride
            {
                Name = namespaceName,
                Path = new List<string> { namespaceName },
                Explicit = true,
                Source = "from",
                Resolved = namespaceName,
                SearchOrder = new List<string> { namespaceName },
                FromOverride = true
            };
            return replacement;
        }

        private Node TransformOsc(CallNode call, Token nameToken)
        {
            string[] order = { "type", "min", "max", "speed", "offset", "seed" };
            if (call.Kwargs != null)
                foreach (string key in call.Kwargs.Keys)
                    if (!OscKwargKeys.Contains(key))
                        throw ParserErrorAt("P003", "osc() unknown parameter '" + key + "'", nameToken, suffix: ". Valid: type, min, max, speed, offset, seed");

            Node Resolve(int i, Node dflt) { return ResolveParam(call, order[i], i, dflt); }
            Node typeNode = Resolve(0, MemberOf("oscKind", "sine"));
            return new OscillatorNode
            {
                OscType = typeNode,
                Min = Resolve(1, Num(0)),
                Max = Resolve(2, Num(1)),
                Speed = Resolve(3, Num(1)),
                Offset = Resolve(4, Num(0)),
                Seed = Resolve(5, Num(1)),
                LocLine = nameToken.Line, LocCol = nameToken.Col
            };
        }

        private Node TransformMidi(CallNode call, Token nameToken)
        {
            string[] order = { "channel", "mode", "min", "max", "sensitivity" };
            string[] keywordOnly = { "name", "id" };
            string[] valid = { "channel", "mode", "min", "max", "sensitivity", "name", "id", "cc", "nrpn", "zone", "members" };
            if (call.Args.Count > order.Length)
                throw ParserErrorAt("P003", "midi() name, id, cc, nrpn, zone and members are keyword-only", nameToken);
            if (call.Kwargs != null)
                foreach (string key in call.Kwargs.Keys)
                {
                    bool known = false;
                    foreach (string candidate in valid)
                        if (candidate == key) { known = true; break; }
                    if (!known)
                        throw ParserErrorAt("P003", "midi() unknown parameter '" + key + "'", nameToken, suffix: ". Valid: " + string.Join(", ", valid));
                }

            int posCursor = 0;
            Node Resolve(string name, Node dflt)
            {
                if (call.Kwargs != null && call.Kwargs.Has(name)) return call.Kwargs.Get(name);
                if (posCursor < call.Args.Count) return call.Args[posCursor++];
                return dflt;
            }
            Node channel = Resolve(order[0], null);
            Node mode = Resolve(order[1], MemberOf("midiMode", "velocity"));
            Node min = Resolve(order[2], Num(0));
            Node max = Resolve(order[3], Num(1));
            Node sensitivity = Resolve(order[4], Num(1));
            if (posCursor < call.Args.Count)
                throw ParserErrorAt("P003", "midi() has an excess positional argument", nameToken);
            if (channel == null && !(call.Kwargs?.Has("zone") ?? false))
                throw ParserErrorAt("P003", "midi() requires 'channel' or 'zone' argument", nameToken);
            if (channel != null && (call.Kwargs?.Has("zone") ?? false))
                throw ParserErrorAt("P003", "midi() 'channel' and 'zone' are mutually exclusive", nameToken);
            if ((call.Kwargs?.Has("members") ?? false) && !call.Kwargs.Has("zone"))
                throw ParserErrorAt("P003", "midi() 'members' requires 'zone'", nameToken);
            if (call.Kwargs != null && call.Kwargs.Has("id") && !call.Kwargs.Has("name"))
                throw ParserErrorAt("P003", "midi() 'id' requires readable 'name'", nameToken);
            if (call.Kwargs != null)
                foreach (string paramName in keywordOnly)
                {
                    if (!call.Kwargs.Has(paramName)) continue;
                    if (!(call.Kwargs.Get(paramName) is StringNode value))
                        throw ParserErrorAt("P003", "midi() '" + paramName + "' requires a quoted string", nameToken);
                    if (value.Value == null || value.Value.Length == 0)
                        throw ParserErrorAt("P003", "midi() '" + paramName + "' must not be empty", nameToken);
                }
            return new MidiNode
            {
                Channel = channel,
                Mode = mode,
                Min = min,
                Max = max,
                Sensitivity = sensitivity,
                Name = call.Kwargs?.Get("name"),
                Id = call.Kwargs?.Get("id"),
                Cc = call.Kwargs?.Get("cc"),
                Nrpn = call.Kwargs?.Get("nrpn"),
                Zone = call.Kwargs?.Get("zone"),
                Members = call.Kwargs?.Get("members"),

                LocLine = nameToken.Line, LocCol = nameToken.Col
            };
        }

        private Node TransformAudio(CallNode call, Token nameToken)
        {
            string[] order = { "band", "min", "max" };
            string[] valid = { "band", "min", "max", "channel", "name", "id" };
            if (call.Args.Count > order.Length)
                throw ParserErrorAt("P003", "audio() channel, name and id are keyword-only", nameToken);
            if (call.Kwargs != null)
                foreach (string key in call.Kwargs.Keys)
                {
                    bool known = false;
                    foreach (string candidate in valid)
                        if (candidate == key) { known = true; break; }
                    if (!known)
                        throw ParserErrorAt("P003", "audio() unknown parameter '" + key + "'", nameToken, suffix: ". Valid: " + string.Join(", ", valid));
                }

            int posCursor = 0;
            Node Resolve(string name, Node dflt)
            {
                if (call.Kwargs != null && call.Kwargs.Has(name)) return call.Kwargs.Get(name);
                if (posCursor < call.Args.Count) return call.Args[posCursor++];
                return dflt;
            }
            Node band = Resolve(order[0], null);
            Node min = Resolve(order[1], Num(0));
            Node max = Resolve(order[2], Num(1));
            if (posCursor < call.Args.Count)
                throw ParserErrorAt("P003", "audio() has an excess positional argument", nameToken);
            if (band == null)
                throw ParserErrorAt("P003", "audio() requires 'band' argument", nameToken);
            if (call.Kwargs != null && call.Kwargs.Has("id") && !call.Kwargs.Has("name"))
                throw ParserErrorAt("P003", "audio() 'id' requires readable 'name'", nameToken);
            if (call.Kwargs != null && call.Kwargs.Has("name") && !call.Kwargs.Has("channel"))
                throw ParserErrorAt("P003", "audio() selected device requires both 'name' and 'channel'", nameToken);
            if (call.Kwargs != null)
                foreach (string paramName in new[] { "name", "id" })
                {
                    if (!call.Kwargs.Has(paramName)) continue;
                    if (!(call.Kwargs.Get(paramName) is StringNode value))
                        throw ParserErrorAt("P003", "audio() '" + paramName + "' requires a quoted string", nameToken);
                    if (value.Value == null || value.Value.Length == 0)
                        throw ParserErrorAt("P003", "audio() '" + paramName + "' must not be empty", nameToken);
                }
            return new AudioNode
            {
                Band = band,
                Min = min,
                Max = max,
                Channel = call.Kwargs?.Get("channel"),
                Name = call.Kwargs?.Get("name"),
                Id = call.Kwargs?.Get("id"),
                LocLine = nameToken.Line, LocCol = nameToken.Col
            };
        }

        // kwarg if present, else positional by index, else default (reference/01 §7).
        private static Node ResolveParam(CallNode call, string name, int index, Node dflt)
        {
            if (call.Kwargs != null && call.Kwargs.Has(name)) return call.Kwargs.Get(name);
            if (index < call.Args.Count) return call.Args[index];
            return dflt;
        }

        private static NumberNode Num(double v) { return new NumberNode { Value = v }; }
        private static MemberNode MemberOf(string a, string b)
        {
            return new MemberNode { Path = new List<string> { a, b } };
        }

        // --- expressions (reference/01 §4.4/§4.5) ---------------------------

        private Node ParseAdditive()
        {
            Node node = ParseMultiplicative();
            while (Peek().Type == TokenType.PLUS || Peek().Type == TokenType.MINUS)
            {
                TokenType op = Advance().Type;
                Node right = ParseMultiplicative();
                if (_parsingElementSeed && IsRandomCall(node)) continue;
                if (_parsingElementSeed && IsRandomCall(right)) { node = right; continue; }
                double l = ToNumber(node);
                double r = ToNumber(right);
                node = new NumberNode { Value = op == TokenType.PLUS ? l + r : l - r };
            }
            return node;
        }

        private Node ParseMultiplicative()
        {
            Node node = ParseUnary();
            while (Peek().Type == TokenType.STAR || Peek().Type == TokenType.SLASH)
            {
                TokenType op = Advance().Type;
                Node right = ParseUnary();
                if (_parsingElementSeed && IsRandomCall(node)) continue;
                if (_parsingElementSeed && IsRandomCall(right)) { node = right; continue; }
                double l = ToNumber(node);
                double r = ToNumber(right);
                node = new NumberNode { Value = op == TokenType.STAR ? l * r : l / r };
            }
            return node;
        }

        private Node ParseUnary()
        {
            if (Peek().Type == TokenType.PLUS) { Advance(); return ParseUnary(); }
            if (Peek().Type == TokenType.MINUS)
            {
                Advance();
                Node val = ParseUnary();
                if (_parsingElementSeed && IsRandomCall(val)) return val;
                return new NumberNode { Value = -ToNumber(val) };
            }
            return ParsePrimary();
        }

        // Keep the offending call until validation can issue S013 on the element.
        internal static bool IsRandomCall(Node node) => node is CallNode call &&
            (call.Name == "rand" || call.Name == "randInt" || call.Name == "pick" ||
             call.Name == "chance" || call.Name == "randColor" || call.Name == "choices");

        private double ToNumber(Node node)
        {
            if (node is NumberNode nn) return nn.Value;
            if (node != null && node.LocLine.HasValue && node.LocCol.HasValue)
            {
                throw ParserError("P001", "Expected number", explicitLine: node.LocLine, explicitCol: node.LocCol);
            }
            throw ParserError("P001", "Expected number");
        }

        private Node ParsePrimary()
        {
            Token token = Peek();
            switch (token.Type)
            {
                case TokenType.NUMBER:
                    Advance();
                    return new NumberNode { Value = ParseFloatJs(token.Lexeme) };
                case TokenType.STRING:
                    Advance();
                    return new StringNode { Value = token.Lexeme, LocLine = token.Line, LocCol = token.Col };
                case TokenType.HEX:
                    Advance();
                    return ParseHex(token.Lexeme);
                case TokenType.LBRACKET:
                {
                    int sl = token.Line, sc = token.Col;
                    Advance();
                    var elements = new List<Node>();
                    if (Peek().Type != TokenType.RBRACKET)
                    {
                        elements.Add(ParseArg());
                        while (Peek().Type == TokenType.COMMA) { Advance(); elements.Add(ParseArg()); }
                    }
                    if (Peek().Type != TokenType.RBRACKET)
                    {
                        Token t = Peek();
                        throw ParserErrorAt("P001", "Expected ']'", t);
                    }
                    Advance();
                    return new ArrayLiteralNode { Elements = elements, LocLine = sl, LocCol = sc };
                }
                case TokenType.FUNC:
                    Advance();
                    return new FuncNode { Src = token.Lexeme };
                case TokenType.TRUE:
                    Advance();
                    return new BooleanNode { Value = true };
                case TokenType.FALSE:
                    Advance();
                    return new BooleanNode { Value = false };
                case TokenType.IDENT:
                {
                    // Math.PI
                    if (token.Lexeme == "Math" && TokenAt(_current + 1)?.Type == TokenType.DOT &&
                        TokenAt(_current + 2)?.Type == TokenType.IDENT && TokenAt(_current + 2).Lexeme == "PI")
                    {
                        Advance(); Advance(); Advance();
                        return new NumberNode { Value = 3.141592653589793 };
                    }
                    // member-then-call OR direct call -> parse as chain (expression context)
                    if (TokenAt(_current + 1)?.Type == TokenType.LPAREN || HasCallAfterDot(_current))
                    {
                        List<Node> chain = ParseChain("expression");
                        return chain.Count == 1 ? chain[0] : new ChainNode { Chain = chain };
                    }
                    // dotted member path
                    Advance();
                    var path = new List<string> { token.Lexeme };
                    while (Peek().Type == TokenType.DOT)
                    {
                        Token next = TokenAt(_current + 1);
                        if (next == null) break;
                        if (TokenAt(_current + 2)?.Type == TokenType.LPAREN) break; // dot begins a call
                        if (!MemberTokens.Contains(next.Type))
                            throw ParserErrorAt("P001", "Expected identifier after '.'", next);
                        Advance(); // consume '.'
                        Advance(); // consume segment
                        path.Add(next.Lexeme);
                    }
                    if (path.Count > 1) return new MemberNode { Path = path };
                    // Private source position for structured diagnostics (upstream
                    // parser.js attaches a non-enumerable position on primary Idents);
                    // the public AST shape is unchanged.
                    return new IdentNode { Name = path[0], SourceLine = token.Line, SourceCol = token.Col };
                }
                case TokenType.OUTPUT_REF: Advance(); return new OutputRefNode { Name = token.Lexeme };
                case TokenType.SOURCE_REF: Advance(); return new SurfaceRefNode(NodeKind.SourceRef) { Name = token.Lexeme };
                case TokenType.VOL_REF: Advance(); return new SurfaceRefNode(NodeKind.VolRef) { Name = token.Lexeme };
                case TokenType.GEO_REF: Advance(); return new SurfaceRefNode(NodeKind.GeoRef) { Name = token.Lexeme };
                case TokenType.XYZ_REF: Advance(); return new SurfaceRefNode(NodeKind.XyzRef) { Name = token.Lexeme };
                case TokenType.VEL_REF: Advance(); return new SurfaceRefNode(NodeKind.VelRef) { Name = token.Lexeme };
                case TokenType.RGBA_REF: Advance(); return new SurfaceRefNode(NodeKind.RgbaRef) { Name = token.Lexeme };
                case TokenType.MESH_REF: Advance(); return new SurfaceRefNode(NodeKind.MeshRef) { Name = token.Lexeme };
                case TokenType.LPAREN:
                {
                    Advance();
                    Node expr = ParseAdditive();
                    Expect(TokenType.RPAREN, "Expect ')'");
                    return expr;
                }
                default:
                    throw ParserErrorAt("P001", "Unexpected token " + token.Type, token);
            }
        }

        private bool HasCallAfterDot(int index)
        {
            int i = index + 1;
            if (TokenAt(i)?.Type != TokenType.DOT) return false;
            while (TokenAt(i)?.Type == TokenType.DOT)
            {
                Token segToken = TokenAt(i + 1);
                if (segToken == null || !MemberTokens.Contains(segToken.Type)) return false;
                i += 2;
            }
            return TokenAt(i)?.Type == TokenType.LPAREN;
        }

        // HEX -> Color (reference/01 §5). parseInt(pair,16)/255 in double.
        private static ColorNode ParseHex(string lexeme)
        {
            string hex = lexeme.Substring(1);
            double r, g, b, a = 1.0;
            if (hex.Length == 3)
            {
                r = HexPair("" + hex[0] + hex[0]);
                g = HexPair("" + hex[1] + hex[1]);
                b = HexPair("" + hex[2] + hex[2]);
            }
            else if (hex.Length == 6)
            {
                r = HexPair(hex.Substring(0, 2));
                g = HexPair(hex.Substring(2, 2));
                b = HexPair(hex.Substring(4, 2));
            }
            else // length 8
            {
                r = HexPair(hex.Substring(0, 2));
                g = HexPair(hex.Substring(2, 2));
                b = HexPair(hex.Substring(4, 2));
                a = HexPair(hex.Substring(6, 2)) / 255.0;
            }
            return new ColorNode { Value = new[] { r / 255.0, g / 255.0, b / 255.0, a } };
        }

        private static int HexPair(string pair)
        {
            return System.Convert.ToInt32(pair, 16);
        }

        // JS parseFloat on a lexeme that has no sign/exponent. Numbers parse with the
        // invariant culture so a comma-decimal locale cannot corrupt them.
        private static double ParseFloatJs(string lexeme)
        {
            return double.Parse(lexeme,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
