using Microsoft.Extensions.Logging;
using QueryLens.Logging;
using Xunit;

namespace QueryLens.Data.Tests;

public class LoggingTests
{
    [Fact]
    public void Quoted_values_are_hidden_including_inner_exceptions()
    {
        var exception = new InvalidOperationException(
            "Bad value 'secret1'", new FormatException("Input \"secret2\" and 'secret3"));

        var text = SafeExceptionText.Describe(exception);

        Assert.DoesNotContain("secret", text);
        Assert.Contains(nameof(FormatException), text);
    }

    [Fact]
    public void Errors_are_written_to_a_file()
    {
        var directory = Directory.CreateTempSubdirectory("querylens-log-").FullName;
        try
        {
            new QueryLensLogger(directory).LogError(new TimeoutException("too slow"), "{Operation} failed", "Query X");

            var written = File.ReadAllText(Assert.Single(Directory.GetFiles(directory)));
            Assert.Contains("Query X failed", written);
            Assert.Contains("too slow", written);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
