using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace QueryLens.Desktop.Services;

/// <summary>
/// Lays SQL out one clause per line. Only the whitespace between tokens changes, so it also works on masked
/// or cut-off statements that would not parse.
/// </summary>
public static class SqlFormatter
{
    private sealed class Frame(bool isQuery, int indent)
    {
        public bool IsQuery => isQuery;
        public int Indent => indent;
        public string Clause = "";
        public bool Between;
        public int Case;
    }

    public static string Format(string sql)
    {
        // The lexer rejects the "?" that masking leaves behind, so it reads a same-length stand-in. What gets
        // written out is always cut from the original text.
        using var reader = new StringReader(sql.Replace('?', '0'));
        var stream = new TSql170Parser(initialQuotedIdentifiers: false).GetTokenStream(reader, out var errors);
        // Text the lexer can't read is left exactly as it was.
        if (errors.Count > 0) return sql;

        var tokens = new List<(string Text, TSqlTokenType Type, bool Spaced, bool OwnLine)>();
        bool spaced = false, ownLine = false;
        foreach (var token in stream)
        {
            if (token.TokenType == TSqlTokenType.EndOfFile) break;
            if (token.TokenType == TSqlTokenType.WhiteSpace)
            {
                spaced = true;
                ownLine |= token.Text.Contains('\n');
                continue;
            }
            tokens.Add((sql.Substring(token.Offset, token.Text.Length), token.TokenType, spaced, ownLine));
            spaced = ownLine = false;
        }

        var output = new StringBuilder();
        var frames = new Stack<Frame>();
        frames.Push(new Frame(true, 0));
        int? breakNext = null;

        string Word(int i) => i >= 0 && i < tokens.Count ? tokens[i].Text.ToUpperInvariant() : "";

        for (var i = 0; i < tokens.Count; i++)
        {
            var (text, type, hadSpace, startedLine) = tokens[i];
            var word = Word(i);
            var frame = frames.Peek();
            var line = breakNext;
            breakNext = null;

            if (type is TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)
            {
                if (startedLine) line ??= frame.Indent;
                if (type == TSqlTokenType.SingleLineComment) breakNext = frame.Indent;
            }
            else if (word == ")" && frames.Count > 1)
            {
                var closed = frames.Pop();
                if (closed.IsQuery) line = frames.Peek().Indent;
            }
            else if (word == "(")
            {
                var query = Word(i + 1) is "SELECT" or "WITH";
                frames.Push(new Frame(query, query ? frame.Indent + 1 : frame.Indent));
                if (query) breakNext = frame.Indent + 1;
            }
            else if (word == ";")
            {
                frame.Clause = "";
                breakNext = frame.Indent;
            }
            else if (word == "CASE") frame.Case++;
            else if (word == "END" && frame.Case > 0) frame.Case--;
            else if (word == "BETWEEN") frame.Between = true;
            else if (word is "AND" or "OR")
            {
                if (word == "AND" && frame.Between) frame.Between = false;
                else if (frame.Case == 0 && frame.Clause is "WHERE" or "HAVING" or "ON") line = frame.Indent + 1;
            }
            else if (word == "," && frame.IsQuery)
            {
                if (frame.Clause is "SELECT" or "SET" or "GROUP" or "ORDER") breakNext = frame.Indent + 1;
            }
            else if (frame.IsQuery && StartsClause(i, word))
            {
                line = frame.Indent;
                frame.Clause = word;
                frame.Between = false;
            }
            else if (frame.IsQuery && word == "ON" && frame.Clause is "JOIN" or "INNER" or "LEFT" or "RIGHT" or "FULL")
            {
                line = frame.Indent + 1;
                frame.Clause = "ON";
            }

            if (output.Length > 0)
            {
                if (line is { } indent) output.Append('\n').Append(' ', indent * 4);
                else if (hadSpace) output.Append(' ');
            }
            output.Append(text);
        }
        return output.ToString();

        bool StartsClause(int i, string word)
        {
            var previous = Word(i - 1);
            var next = Word(i + 1);
            return word switch
            {
                "SELECT" or "WHERE" or "HAVING" or "SET" or "VALUES" or "UNION" or "EXCEPT" or "INTERSECT"
                    or "DECLARE" or "BEGIN" or "COMMIT" or "ROLLBACK" or "EXEC" or "EXECUTE" or "OPTION" or "INSERT" => true,
                "UPDATE" or "DELETE" => previous is not ("ON" or "FOR" or "THEN"),
                "FROM" => previous != "DELETE",
                "GROUP" or "ORDER" => next == "BY",
                // "WITH (NOLOCK)" is a hint on the same line; "WITH name AS" opens a statement.
                "WITH" => next != "(",
                "INNER" or "CROSS" => next is "JOIN" or "APPLY",
                "LEFT" or "RIGHT" or "FULL" => next is "JOIN" or "OUTER",
                "OUTER" => next == "APPLY" && previous is not ("LEFT" or "RIGHT" or "FULL"),
                "JOIN" => previous is not ("INNER" or "CROSS" or "LEFT" or "RIGHT" or "FULL" or "OUTER"),
                _ => false
            };
        }
    }
}
