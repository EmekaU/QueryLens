using System.Security.Cryptography;
using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using QueryLens.Data.Models;

namespace QueryLens.Data.Diagnostics;

/// <summary>Reads the calls of a trace into the form N+1 is looked for in.</summary>
public static class NPlusOneDetector
{
    /// <summary>What a shape is saved and matched by.</summary>
    public static string Key(string shape) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(shape)));

    /// <summary>
    /// The statement without its values, spacing or comments, so runs of the same query compare equal.
    /// Null when it can't be read.
    /// </summary>
    public static string? Shape(string sql)
    {
        // Already masked text holds question marks, which the reader rejects outside a string.
        using var reader = new StringReader(sql.Replace('?', '0'));
        var tokens = new TSql170Parser(initialQuotedIdentifiers: false).GetTokenStream(reader, out var errors);
        if (errors.Count > 0) return null;
        var words = tokens.Where(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment
                or TSqlTokenType.MultilineComment or TSqlTokenType.Semicolon or TSqlTokenType.EndOfFile))
            .Select(t => t.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral
                or TSqlTokenType.Integer or TSqlTokenType.Numeric or TSqlTokenType.Real or TSqlTokenType.Money
                or TSqlTokenType.HexLiteral or TSqlTokenType.AsciiStringOrQuotedIdentifier ? "?" : t.Text.ToUpperInvariant());
        var shape = string.Join(' ', words);
        return shape.Length == 0 ? null : shape;
    }

    /// <summary>The statement inside sp_executesql or sp_prepexec, which is how drivers send parameters.</summary>
    public static string Unwrap(string sql)
    {
        using var reader = new StringReader(sql);
        var tree = new TSql170Parser(initialQuotedIdentifiers: false).Parse(reader, out var errors);
        if (errors.Count > 0 || tree is not TSqlScript script) return sql;
        foreach (var statement in script.Batches.SelectMany(b => b.Statements))
        {
            if (statement is not ExecuteStatement { ExecuteSpecification.ExecutableEntity: ExecutableProcedureReference call }) continue;
            var position = call.ProcedureReference?.ProcedureReference?.Name.BaseIdentifier.Value.ToLowerInvariant() switch
            {
                "sp_executesql" => 0,
                "sp_prepexec" => 2,
                _ => -1
            };
            if (position >= 0 && call.Parameters.Count > position && call.Parameters[position].ParameterValue is StringLiteral inner)
                return inner.Value;
        }
        return sql;
    }

    /// <summary>A call as it is kept, or null for one that says nothing about the application's queries.</summary>
    public static TracedCall? Read(int session, long sequence, DateTime at, long rows, string text, bool mask)
    {
        var sql = Unwrap(text);
        var shape = Shape(sql);
        if (shape is null || shape.StartsWith("SET ", StringComparison.Ordinal) || shape.Contains("SP_RESET_CONNECTION")
            || shape.Contains("SP_UNPREPARE")) return null;
        // Prepared statements run by number, which is the only thing telling them apart.
        if (shape.StartsWith("EXEC SP_EXECUTE ", StringComparison.Ordinal))
            shape = text.Split(',')[0].Trim().ToUpperInvariant();
        return new(session, sequence, at, rows, shape, mask ? SqlTextMasker.Mask(sql)! : text == sql ? sql : text);
    }
}
