using Microsoft.Data.Sqlite;

// The previous desktop provider is kept here to check on-disk interoperability.
internal static class LegacySqliteFixture
{
    static LegacySqliteFixture() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    internal static SqliteConnection Open(string path, bool readOnly)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false, DefaultTimeout = 5
        }.ToString());
        db.Open();
        return db;
    }
}
