using Microsoft.Data.Sqlite;
using Xunit;

namespace PDM10.App.Tests;

public class SqliteNativeVersionTests
{
    [Fact]
    public void BundledSqliteVersionIncludesSecurityFix()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT sqlite_version();";

        var version = Version.Parse((string)command.ExecuteScalar()!);

        Assert.True(version >= new Version(3, 50, 2), $"SQLite version {version} is below the security fix.");
    }
}
