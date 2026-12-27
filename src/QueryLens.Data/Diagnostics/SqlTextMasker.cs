using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace QueryLens.Data.Diagnostics;

/// <summary>
/// Hides the values in T-SQL text: literals become ? and comments are removed.
/// Text that cannot be read safely is hidden entirely, never returned as it was.
/// </summary>
public static class SqlTextMasker
{
    public const string Hidden = "[SQL hidden: it could not be read safely]";

    public static string? Mask(string? sql)
    {
        if (string.IsNullOrEmpty(sql))
            return sql;

        // Only the lexer is used, so incomplete statements can still be masked.
        var parser = new TSql170Parser(initialQuotedIdentifiers: false);
        using var reader = new StringReader(sql);
        var tokens = parser.GetTokenStream(reader, out var errors);
        if (errors.Count > 0)
            return Hidden;

        var masked = new StringBuilder(sql.Length);
        foreach (var token in tokens)
        {
            masked.Append(token.TokenType switch
            {
                TSqlTokenType.AsciiStringLiteral or
                TSqlTokenType.UnicodeStringLiteral or
                TSqlTokenType.Integer or
                TSqlTokenType.Numeric or
                TSqlTokenType.Real or
                TSqlTokenType.Money or
                TSqlTokenType.HexLiteral => "?",
                // Double quotes can hold a value or a name; hide them in case it is a value.
                TSqlTokenType.AsciiStringOrQuotedIdentifier => "?",
                TSqlTokenType.QuotedIdentifier when token.Text.StartsWith('"') => "?",
                TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment => " ",
                _ => token.Text
            });
        }

        return masked.ToString();
    }
}
