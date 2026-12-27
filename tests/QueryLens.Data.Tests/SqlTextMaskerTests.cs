using QueryLens.Data.Diagnostics;
using Xunit;

namespace QueryLens.Data.Tests;

public class SqlTextMaskerTests
{
    [Theory]
    [InlineData("WHERE email = 'ann@example.com' AND age > 30", "WHERE email = ? AND age > ?")]
    [InlineData("SET name = N'O''Brien', pay = $12.50, key = 0xAF12", "SET name = ?, pay = ?, key = ?")]
    [InlineData("WHERE x = -1.5 OR y = 2e10", "WHERE x = -? OR y = ?")]
    [InlineData("WHERE name = \"Ann\"", "WHERE name = ?")]
    [InlineData("EXEC dbo.GetUser @id = 42, @name = 'Ann'", "EXEC dbo.GetUser @id = ?, @name = ?")]
    [InlineData("SELECT [2024 Sales] FROM t1 WHERE id = @p1", "SELECT [2024 Sales] FROM t1 WHERE id = @p1")]
    public void Values_are_hidden_and_names_are_kept(string sql, string expected) =>
        Assert.Equal(expected, SqlTextMasker.Mask(sql));

    [Fact]
    public void Comments_are_removed() =>
        Assert.DoesNotContain("secret", SqlTextMasker.Mask("SELECT 1 -- secret\n/* secret */")!);

    [Theory]
    [InlineData("WHERE name = 'secret")]
    [InlineData("SELECT 1 /* secret")]
    public void Unreadable_text_is_hidden_entirely(string sql) =>
        Assert.Equal(SqlTextMasker.Hidden, SqlTextMasker.Mask(sql));
}
