// Token.cs — DSL token kinds + the token record produced by the Lexer.
//
// reference/01 §1.1: every token is { type, lexeme, line, col }.
//   - Type   : the token kind (see TokenType).
//   - Lexeme : the matched source substring; for STRING/FUNC it is the *content*
//              without delimiters / arrow head (the lexer strips those).
//   - Line   : 1-based line at token start.
//   - Col    : 1-based column at token start (per-UTF-16-code-unit; tabs = 1).
//
// Pure C#, no UnityEngine. TokenType mirrors the uppercase string token kinds the
// reference lexer emits (reference/01 §1.4).

namespace Noisemaker.Hlsl.Compiler
{
    public enum TokenType
    {
        // literals / identifiers
        NUMBER,
        STRING,
        HEX,
        FUNC,
        IDENT,

        // surface refs
        OUTPUT_REF,
        SOURCE_REF,
        VOL_REF,
        GEO_REF,
        XYZ_REF,
        VEL_REF,
        RGBA_REF,
        MESH_REF,

        // punctuation
        DOT,
        LPAREN,
        RPAREN,
        LBRACE,
        RBRACE,
        LBRACKET,
        RBRACKET,
        COMMA,
        COLON,
        EQUAL,
        SEMICOLON,
        PLUS,
        MINUS,
        STAR,
        SLASH,

        // keywords (RESERVED_KEYWORDS — reference/01 §1.3)
        LET,
        RENDER,
        WRITE,
        WRITE3D,
        TRUE,
        FALSE,
        IF,
        ELIF,
        ELSE,
        BREAK,
        CONTINUE,
        RETURN,
        SEARCH,
        SUBCHAIN,

        // trivia / end
        COMMENT,
        EOF
    }

    // Source coordinates of the consumed text: a token's lexeme can omit
    // delimiters or whitespace, so these are tracked separately from Line/Col.
    public sealed class TokenPosition
    {
        public int Line { get; set; }
        public int Column { get; set; }
        public int Start { get; set; }
        public int End { get; set; }
    }

    public sealed class Token
    {
        public TokenType Type { get; }
        public string Lexeme { get; }
        public int Line { get; }
        public int Col { get; }
        public object RawLine { get; }
        public object RawCol { get; }
        public TokenPosition Position { get; }

        public Token(TokenType type, string lexeme, int line, int col)
        {
            Type = type;
            Lexeme = lexeme;
            Line = line;
            Col = col;
            RawLine = line;
            RawCol = col;
        }

        public Token(TokenType type, string lexeme, int line, int col, TokenPosition position)
        {
            Type = type;
            Lexeme = lexeme;
            Line = line;
            Col = col;
            RawLine = line;
            RawCol = col;
            Position = position;
        }

        public Token(TokenType type, string lexeme, object rawLine, object rawCol)
        {
            Type = type;
            Lexeme = lexeme;
            RawLine = rawLine;
            RawCol = rawCol;
            Line = rawLine is int l ? l : (rawLine is double dl && !double.IsNaN(dl) ? (int)dl : 0);
            Col = rawCol is int c ? c : (rawCol is double dc && !double.IsNaN(dc) ? (int)dc : 0);
        }

        public Token(TokenType type, string lexeme) : this(type, lexeme, null, null)
        {
        }

        public override string ToString()
        {
            return Type + "('" + Lexeme + "' @" + Line + ":" + Col + ")";
        }
    }
}
