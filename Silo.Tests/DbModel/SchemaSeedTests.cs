using Microsoft.Data.Sqlite;
using Silo.DbModel.Meta;
using Silo.DbModel.Sqlite;
using Silo.Providers.Definitions;

namespace Silo.Tests.DbModel;

/// <summary>
///     What <c>EntitySchema.EnsureFixedSchemas</c> does for the enum and syntax tables: creates them empty. Predefined
///     syntaxes are not copied in up front (see <c>SyntaxOfferTests</c>).
/// </summary>
public class SchemaSeedTests
{
    private static readonly string           SyntaxTable = SiloLayout.Simple.Table(EntitySchema.MetaverseAlias, nameof(MvSyntax));
    private                 SqliteConnection _conn       = null!;

    [SetUp]
    public void SetUp()
    {
        _conn = new SqliteConnection("Data Source=:memory:"); // one database: the simple layout keeps every table in it
        _conn.Open();
    }

    [TearDown]
    public void TearDown()
    {
        _conn.Dispose();
    }

    private long Count(string table)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM " + table;
        return (long)cmd.ExecuteScalar()!;
    }

    private void Exec(string sql)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    [Test]
    public void The_enum_and_syntax_entities_are_registered_in_the_metaverse_database()
    {
        foreach (var type in new[] { typeof(MvEnum), typeof(MvEnumValue), typeof(MvSyntax) })
        {
            var info = EntitySchema.Get(type);
            Assert.That(info,             Is.Not.Null,                             type.Name);
            Assert.That(info!.SchemaKind, Is.EqualTo(SchemaKind.Fixed),            type.Name);
            Assert.That(info.FixedAlias,  Is.EqualTo(EntitySchema.MetaverseAlias), type.Name);
        }
    }

    [Test]
    public void An_enums_values_are_rows_of_their_own_table_not_a_column_of_the_enum()
    {
        var columns = EntitySchema.Get(typeof(MvEnum))!.Columns.Select(c => c.ColumnName).ToList();
        Assert.That(columns, Does.Not.Contain("Items"));
        Assert.That(columns, Does.Contain("Name"));
        Assert.That(columns, Does.Contain("Type"));
        Assert.That(columns, Does.Contain("Flags"));

        var valueColumns = EntitySchema.Get(typeof(MvEnumValue))!.Columns.Select(c => c.ColumnName).ToList();
        Assert.That(valueColumns, Does.Contain("EnumId")); // the owning enum, as a reference
        Assert.That(valueColumns, Does.Contain("Value"));
    }

    [Test]
    public void A_new_silo_gets_empty_syntax_and_enum_tables()
    {
        EntitySchema.EnsureFixedSchemas(_conn, SiloLayout.Simple);

        Assert.That(Count(SyntaxTable), Is.EqualTo(0));
        Assert.That(Count(SiloLayout.Simple.Table(EntitySchema.MetaverseAlias, nameof(MvEnum))), Is.EqualTo(0));
        Assert.That(Count(SiloLayout.Simple.Table(EntitySchema.MetaverseAlias, nameof(MvEnumValue))), Is.EqualTo(0));
    }

    [Test]
    public void A_silo_made_before_syntaxes_existed_gets_an_empty_table_when_it_is_opened()
    {
        EntitySchema.EnsureFixedSchemas(_conn, SiloLayout.Simple);
        Exec($"DROP TABLE {SyntaxTable}"); // what an older build's file looks like

        EntitySchema.EnsureFixedSchemas(_conn, SiloLayout.Simple);
        Assert.That(Count(SyntaxTable), Is.EqualTo(0));
    }
}