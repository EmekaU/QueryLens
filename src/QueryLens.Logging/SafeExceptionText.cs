using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;

namespace QueryLens.Logging;

/// <summary>
/// Describes an exception without query text or data. Database messages often repeat values,
/// so they are left out; other messages have their quoted parts hidden.
/// </summary>
public static partial class SafeExceptionText
{
    [GeneratedRegex("""'[^']*('|$)|"[^"]*("|$)""")]
    private static partial Regex Quoted();

    /// <param name="databaseDetails">Returns value-free details of a database error, such as its number.</param>
    public static string Describe(Exception exception, Func<DbException, string?>? databaseDetails = null)
    {
        var text = new StringBuilder();
        Append(text, exception, databaseDetails);
        return text.ToString();
    }

    private static void Append(
        StringBuilder text, Exception exception, Func<DbException, string?>? databaseDetails)
    {
        text.Append(exception.GetType().FullName).Append(": ");

        if (exception is DbException database)
            text.Append(databaseDetails?.Invoke(database));
        else
            text.Append(Quoted().Replace(exception.Message, "?"));

        text.AppendLine();
        if (exception.StackTrace is { } stack)
            text.AppendLine(stack);

        IEnumerable<Exception> inner = exception is AggregateException aggregate
            ? aggregate.InnerExceptions
            : exception.InnerException is { } single ? [single] : [];

        foreach (var child in inner)
        {
            text.Append("Caused by ");
            Append(text, child, databaseDetails);
        }
    }
}
