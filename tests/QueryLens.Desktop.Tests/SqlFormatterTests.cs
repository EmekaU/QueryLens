using QueryLens.Desktop.Services;
using Xunit;

namespace QueryLens.Desktop.Tests;

public sealed class SqlFormatterTests
{
    [Fact]
    public void A_masked_query_is_laid_out_one_clause_per_line() => Assert.Equal("""
        SELECT TOP (?) p.Name,
            SUM(l.Quantity * l.UnitPrice) AS Total
        FROM dbo.Products p
        INNER JOIN dbo.OrderLines l
            ON l.ProductId = p.ProductId
        WHERE p.CategoryId = ?
            AND l.Quantity BETWEEN ? AND ?
        GROUP BY p.Name
        ORDER BY Total DESC
        OPTION (MAXDOP ?)
        """.ReplaceLineEndings("\n"),
        SqlFormatter.Format("SELECT TOP (?) p.Name, SUM(l.Quantity * l.UnitPrice) AS Total FROM dbo.Products p INNER JOIN dbo.OrderLines l ON l.ProductId = p.ProductId WHERE p.CategoryId = ? AND l.Quantity BETWEEN ? AND ? GROUP BY p.Name ORDER BY Total DESC OPTION (MAXDOP ?)"));

    [Fact]
    public void Subqueries_are_indented() => Assert.Equal("""
        SELECT MAX(rn)
        FROM (
            SELECT ROW_NUMBER() OVER (ORDER BY Details) rn
            FROM dbo.OrderEvents WITH (NOLOCK)
        ) s
        """.ReplaceLineEndings("\n"),
        SqlFormatter.Format("SELECT MAX(rn) FROM (SELECT ROW_NUMBER() OVER (ORDER BY Details) rn FROM dbo.OrderEvents WITH (NOLOCK)) s"));

    [Theory]
    [InlineData("-- Client call\nEXEC dbo.Get @id = ?\n\n-- Executing batch\nUPDATE dbo.Orders SET Total = Total + ?, Status = ? WHERE OrderId = ?;")]
    [InlineData("(@x bigint)SELECT @x=COUNT_BIG(*) FROM dbo.OrderEvents WHERE Details LIKE ?")]
    [InlineData("SELECT CASE WHEN a = ? AND b = ? THEN ? ELSE ? END, 'unfinished")]
    public void Only_whitespace_changes(string sql)
    {
        static string Bare(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        Assert.Equal(Bare(sql), Bare(SqlFormatter.Format(sql)));
    }
}
