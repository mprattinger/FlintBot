using FlintBot.Core.Comon.Interfaces;
using System.ComponentModel;
using System.Text.Json;

namespace FlintBot.Core.Infrastructure.Tools;

public sealed class NoteTools(string filePath, IDateTimeProvider dateTimeProvider)
{
    public sealed record Note(int Id, string Text, DateTimeOffset CreatedAt);

    // NextId wird mitgespeichert: Eine gelöschte Nummer wird nie wieder vergeben.
    private sealed record NoteFile(int NextId, List<Note> Notes);

    [Description("Speichert eine neue Notiz für den Nutzer, z. B. eine Idee, eine Aufgabe oder etwas zum Merken. " +
                 "Liefert die Nummer der neuen Notiz.")]
    public string AddNote([Description("Der Text der Notiz, so wie der Nutzer ihn formuliert hat.")] string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "Fehler: Die Notiz ist leer.";

        NoteFile file = Load();
        file.Notes.Add(new Note(file.NextId, text.Trim(), dateTimeProvider.UtcDateTimeNow.ToLocalTime()));
        Save(file with { NextId = file.NextId + 1 });
        return $"Notiz #{file.NextId} gespeichert.";
    }

    [Description("Listet alle gespeicherten Notizen des Nutzers mit Nummer und Datum auf.")]
    public string ListNotes()
    {
        List<Note> notes = Load().Notes;
        return notes.Count == 0
            ? "Es gibt keine Notizen."
            : string.Join("\n", notes.Select(n => $"#{n.Id} ({n.CreatedAt:yyyy-MM-dd}): {n.Text}"));
    }

    [Description("Verändert ein Notiz und ersetzt den Text mit dem neuen vom Nutzer. Vorher mit list_notes die richtige Nummer ermitteln.")]
    public string EditNote([Description("Die Nummer der Notiz, z. B. 3 für #3.")] int id, [Description("Der Text der Notiz, so wie der Nutzer ihn formuliert hat.")] string text)
    {
        NoteFile file = Load();

        //Prüfen ob es die Nummer gibt
        if (!file.Notes.Any(x => x.Id == id))
        {
            return $"Fehler: Es gibt keine Notiz #{id}. Nutze list_notes, um die vorhandenen Nummern zu sehen.";
        }

        if (string.IsNullOrWhiteSpace(text))
            return "Fehler: Die Notiz ist leer.";

        Note note = file.Notes.First(x => x.Id == id);
        file.Notes.Remove(note);
        file.Notes.Add(note with { Text = text.Trim() });
        Save(file);
        return $"Notiz #{id} geändert.";
    }

    [Description("Löscht eine Notiz endgültig. Vorher mit list_notes die richtige Nummer ermitteln.")]
    public string DeleteNote([Description("Die Nummer der Notiz, z. B. 3 für #3.")] int id)
    {
        NoteFile file = Load();
        if (file.Notes.RemoveAll(n => n.Id == id) == 0)
            return $"Fehler: Es gibt keine Notiz #{id}. Nutze list_notes, um die vorhandenen Nummern zu sehen.";

        Save(file);
        return $"Notiz #{id} gelöscht.";
    }

    [Description("Gibt eine Notiz mit einer bestimmten Nummer zurück. Vorher mit list_notes die richtige Nummer ermitteln.")]
    public string GetNote([Description("Die Nummer der Notiz, z. B. 3 für #3.")] int id)
    {
        NoteFile file = Load();
        Note? note = file.Notes.FirstOrDefault(n => n.Id == id);
        return note is null
            ? $"Fehler: Es gibt keine Notiz #{id}. Nutze list_notes, um die vorhandenen Nummern zu sehen."
            : $"#{note.Id} ({note.CreatedAt:yyyy-MM-dd}): {note.Text}";
    }

    private NoteFile Load() =>
        File.Exists(filePath)
            ? JsonSerializer.Deserialize<NoteFile>(File.ReadAllText(filePath)) ?? new NoteFile(1, [])
            : new NoteFile(1, []);

    private void Save(NoteFile file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
        File.WriteAllText(filePath, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
    }
}
