using FlintBot.Core.Infrastructure.Tools;
using FlintBot.Tests.Helpers;

namespace FlintBot.Tests;

public sealed class NoteToolsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "flintbot-tests", Guid.NewGuid().ToString("N"));
    private readonly NoteTools _notes;

    public NoteToolsTests() => _notes = new NoteTools(Path.Combine(_dir, "notes.json"), new FakeDateTimeProvider(new DateTimeOffset(2026, 12, 24, 18, 30, 0, TimeSpan.Zero)));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Ohne_Notizen_gibt_es_eine_klare_Meldung() =>
        Assert.Equal("Es gibt keine Notizen.", _notes.ListNotes());

    [Fact]
    public void Notizen_werden_nummeriert_gespeichert_und_gelistet()
    {
        Assert.Equal("Notiz #1 gespeichert.", _notes.AddNote("Milch kaufen"));
        Assert.Equal("Notiz #2 gespeichert.", _notes.AddNote("  Reifen wechseln  "));

        string list = _notes.ListNotes();
        Assert.Contains("#1", list);
        Assert.Contains("Reifen wechseln", list);
    }

    [Fact]
    public void Geloeschte_Nummern_werden_nicht_wiederverwendet()
    {
        _notes.AddNote("a");
        _notes.AddNote("b");
        _notes.DeleteNote(2);

        Assert.Equal("Notiz #3 gespeichert.", _notes.AddNote("c"));
    }

    [Fact]
    public void Unbekannte_Nummer_loeschen_liefert_hilfreichen_Fehler()
    {
        string result = _notes.DeleteNote(42);

        Assert.StartsWith("Fehler:", result);
        Assert.Contains("list_notes", result);   // sagt dem Modell, wie es weitergeht
    }

    [Fact]
    public void Leere_Notiz_wird_abgelehnt() =>
        Assert.StartsWith("Fehler:", _notes.AddNote("   "));

    [Fact]
    public void Notiz_bearbeiten()
    {
        _notes.AddNote("alte Notiz");
        string result = _notes.EditNote(1, "neue Notiz");
        Assert.Equal("Notiz #1 geändert.", result);
        Assert.Contains("neue Notiz", _notes.ListNotes());
    }

    [Fact]
    public void Notiz_bearbeiten_mit_unbekannter_Nummer_liefert_hilfreichen_Fehler()
    {
        string result = _notes.EditNote(99, "neuer Text");
        Assert.StartsWith("Fehler:", result);
        Assert.Contains("list_notes", result);   // sagt dem Modell, wie es weitergeht
    }
}