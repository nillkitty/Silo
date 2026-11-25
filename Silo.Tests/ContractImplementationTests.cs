using System.IO;
using Silo.Connectors;
using Silo.Connectors.Sql;
using Silo.Connectors.Tables;
using Silo.Contracts;
using Silo.Contracts.ConnectorServices;
using Silo.DbModel.Worlds;
using Silo.Providers.Data.Source;
using Silo.Providers.Format.Tables;
using Silo.Sync;

namespace Silo.Tests;

/// <summary>The SQL Server connector, sync job actions, the default state manager, and table files as a tree that tells when it changes.</summary>
public class ContractImplementationTests
{
    private string _dir = null!;

    [SetUp]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "silo-contracts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
            // still open: left for the temp cleaner
        }
    }

    // ---- SQL Server ------------------------------------------------------------------------------------------

    [TestCase("dbserver", "sqlserver://dbserver/")]
    [TestCase(@"dbserver\SQLEXPRESS", "sqlserver://dbserver/?instance=SQLEXPRESS")]
    [TestCase("dbserver,14330/Sales", "sqlserver://dbserver:14330/Sales")]
    [TestCase("(local)", "sqlserver://localhost/")]
    [TestCase("mssql://h/db", "mssql://h/db")]
    public void ServersAreWrittenAsUris(string typed, string expected)
    {
        Assert.That(SqlConnector.Normalize(typed), Is.EqualTo(expected));
    }

    [Test]
    public void TheConnectorTakesSqlServerUrisOnly()
    {
        var connector = new SqlConnector();
        Assert.Multiple(() =>
                        {
                            Assert.That(connector.Validate(new Uri("sqlserver://dbserver/Sales")), Is.Null);
                            Assert.That(connector.Validate(new Uri("sqlserver://dbserver/?winauth=first")), Is.Null);
                            Assert.That(connector.Validate(new Uri("sqlserver://dbserver/?winauth=sometimes")), Does.Contain("winauth"));
                            Assert.That(connector.Validate(new Uri("ldap://dbserver")), Is.Not.Null);
                            Assert.That(connector, Is.InstanceOf<IWindowsAuthenticatable>().And.InstanceOf<IAuthenticatable>());
                        });
    }

    [Test]
    public void TheUriSaysWhenToSignInAsTheWindowsUser()
    {
        var plain = new Uri("sqlserver://dbserver/Sales?encrypt=true");
        var never = SqlSettings.WithWinAuth(plain, "never");
        Assert.Multiple(() =>
                        {
                            Assert.That(SqlSettings.WinAuthFromUri(plain), Is.Null);
                            Assert.That(SqlSettings.WinAuthFromUri(never), Is.EqualTo(WinAuthFlags.None));
                            Assert.That(never.Query, Does.Contain("encrypt=true"));
                            // the first choice is what no parameter means: setting it takes the parameter away
                            Assert.That(SqlSettings.WithWinAuth(never, "fallback").Query, Does.Not.Contain("winauth"));
                            Assert.That(SqlSettings.WinAuthFromUri(SqlSettings.WithWinAuth(plain, "first")),
                                        Is.EqualTo(WinAuthFlags.WinAuthThenCreds | WinAuthFlags.WinAuthWhenNoCreds));
                            // "never" with no credential leaves no way to sign in
                            Assert.Throws<InvalidOperationException>(() => SqlSettings.AuthOrder(false, ConnectorAuthFlags.None, WinAuthFlags.None));
                        });
    }

    [Test]
    public void ASqlStateIsAConnectionState()
    {
        Assert.Multiple(() =>
                        {
                            Assert.That(((IConnectionState)new Failed(new Exception("x"))).IsFailed, Is.True);
                            Assert.That(((IConnectionState)new Connected(new Uri("sqlserver://h/"))).IsConnected, Is.True);
                            Assert.That(((IConnectionState)new Disconnected()).IsConnected, Is.False);
                        });
    }

    // ---- state manager, job actions ----------------------------------------------------------------------------

    [Test]
    public void TheDefaultStateManagerReadsTheConnectionsOwnState()
    {
        var connection = new TableFileConnection(new TableFileConnector(), Path.Combine(_dir, "none.parquet"), null);
        Assert.That(new ConnectionStateManager<TableFileConnection, ConnectionlessState>().GetState(connection), Is.Null);
    }

    [Test]
    public void EveryDataMovementHasAnAction()
    {
        var labels = Enum.GetValues<DataMovementKind>().Select(SyncJobRunner.Label).ToList();
        Assert.That(labels, Is.EquivalentTo(new[] { "Delta Import", "Delta Sync", "Export", "Full Import", "Full Sync" }));
    }

    // ---- table files ---------------------------------------------------------------------------------------------

    private string Database(params string[] schemas)
    {
        string path = Path.Combine(_dir, "test.duckdb");
        using var conn = DuckDb.Open(path);
        foreach (string schema in schemas)
        {
            if (schema != "main") DuckDb.Execute(conn, $"CREATE SCHEMA {schema}");
            DuckDb.Execute(conn, $"CREATE TABLE {schema}.items AS SELECT 1 AS id");
        }

        return path;
    }

    [Test]
    public void ADatabaseOfSeveralSchemasIsATreeOfThem()
    {
        var file = new TableFileConnection(new TableFileConnector(), Database("main", "sales"), null);
        IHierarchicalDataProvider tree = file;

        var schemas = tree.GetChildren().ToList();
        Assert.Multiple(() =>
                        {
                            Assert.That(schemas.Select(s => s.ProviderName), Is.EquivalentTo(new[] { "main", "sales" }));
                            Assert.That(schemas.All(s => s.GetDataSources().Count() == 1), Is.True);
                            Assert.That(tree.GetDataSources(), Is.Empty);
                            // flat, it is still every table
                            Assert.That(file.GetDataSources().Count(), Is.EqualTo(2));
                        });
    }

    [Test]
    public void ADatabaseOfOneSchemaHasItsTablesRightUnderIt()
    {
        IHierarchicalDataProvider tree = new TableFileConnection(new TableFileConnector(), Database("main"), null);
        Assert.Multiple(() =>
                        {
                            Assert.That(tree.GetChildren(), Is.Empty);
                            Assert.That(tree.GetDataSources().Count(), Is.EqualTo(1));
                        });
    }

    [Test]
    public void ATableTellsWhenItsFileChanges()
    {
        string path  = Path.Combine(_dir, "rows.csv");
        File.WriteAllText(path, "a\n1\n");
        var table = TextTableFormat.Csv.OpenTables(path).OfType<DuckDbTable>().Single();
        Assert.That(table.ColumnNames, Is.EqualTo(new[] { "a" }));

        using var told = new ManualResetEventSlim();
        System.Action changed = told.Set;
        table.Changed += changed;
        try
        {
            File.WriteAllText(path, "b\n2\n");
            Assert.That(told.Wait(TimeSpan.FromSeconds(5)), Is.True, "no change was told");
            // and the columns are read again
            Assert.That(table.ColumnNames, Is.EqualTo(new[] { "b" }));
        }
        finally
        {
            table.Changed -= changed;
        }
    }
}
