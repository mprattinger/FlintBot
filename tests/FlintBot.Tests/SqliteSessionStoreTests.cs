using FlintBot.Core.Infrastructure.Persistence;
using FlintBot.Tests.Helpers;
using Microsoft.Data.Sqlite;

namespace FlintBot.Tests;

public sealed class SqliteSessionStoreTests : IDisposable
{
    private static readonly SessionScope Anna = new("discord", "anna");
    private static readonly SessionScope Ben = new("discord", "ben");

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flintbot-tests", Guid.NewGuid().ToString("N"));

    // Der Store "zu einer bestimmten Minute": Alle Instanzen benutzen dieselbe Datei.
    private SqliteSessionStore StoreAt(int minute) =>
        new(Path.Combine(_dir, "flintbot.db"),
            new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, minute, 0, TimeSpan.Zero)));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();   // sonst hält der Verbindungspool die Datei unter Windows offen
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Leerer_Store_hat_keine_letzte_Session() =>
        Assert.Null(StoreAt(0).FindLatest(Anna));

    [Fact]
    public void Gespeicherter_Zustand_kommt_unveraendert_zurueck()
    {
        long id = StoreAt(0).Insert(Anna, "Titel", """{"text":"Grüße 🎄 'x'"}""");

        Assert.Equal(new StoredSession(id, "Titel", """{"text":"Grüße 🎄 'x'"}"""), StoreAt(1).Find(Anna, id));
    }

    [Fact]
    public void Letzte_Session_ist_die_zuletzt_benutzte_nicht_die_neueste()
    {
        long first = StoreAt(0).Insert(Anna, "erste", "{}");
        StoreAt(1).Insert(Anna, "zweite", "{}");
        StoreAt(2).Update(Anna, first, "{}");

        Assert.Equal(first, StoreAt(3).FindLatest(Anna)!.Id);
        Assert.Equal(["erste", "zweite"], StoreAt(3).List(Anna).Select(s => s.Title));
    }

    [Fact]
    public void Fremde_Sessions_sind_unsichtbar_und_unveraenderbar()
    {
        SqliteSessionStore store = StoreAt(0);
        long id = store.Insert(Anna, "geheim", """{"von":"anna"}""");

        Assert.Null(store.Find(Ben, id));
        Assert.Null(store.FindLatest(Ben));
        Assert.Empty(store.List(Ben));
        Assert.False(store.Update(Ben, id, "{}"));
        Assert.Equal("""{"von":"anna"}""", store.Find(Anna, id)!.StateJson);
    }

    [Fact]
    public void Threads_desselben_Nutzers_sind_getrennt()
    {
        SqliteSessionStore store = StoreAt(0);
        store.Insert(Anna with { ThreadId = "t1" }, "Thread 1", "{}");

        Assert.Null(store.FindLatest(Anna with { ThreadId = "t2" }));
    }

    [Fact]
    public void Delete_entfernt_die_Session()
    {
        SqliteSessionStore store = StoreAt(0);
        long id = store.Insert(Anna, "Titel", "{}");
        Assert.True(store.Delete(Anna, id));
        Assert.Null(store.Find(Anna, id));
        Assert.Null(store.FindLatest(Anna));
        Assert.Empty(store.List(Anna));
    }

    [Fact]
    public void Delete_fremder_Session_macht_nichts()
    {
        SqliteSessionStore store = StoreAt(0);
        long id = store.Insert(Anna, "Titel", "{}");
        Assert.False(store.Delete(Ben, id));
        Assert.NotNull(store.Find(Anna, id));
    }
}
