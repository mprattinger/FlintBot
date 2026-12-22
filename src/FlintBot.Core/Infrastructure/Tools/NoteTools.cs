using System;
using System.ComponentModel;
using System.Text.Json;
using FlintBot.Core.Comon.Interfaces;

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

    [Description("Löscht eine Notiz endgültig. Vorher mit list_notes die richtige Nummer ermitteln.")]
    public string DeleteNote([Description("Die Nummer der Notiz, z. B. 3 für #3.")] int id)
    {
        NoteFile file = Load();
        if (file.Notes.RemoveAll(n => n.Id == id) == 0)
            return $"Fehler: Es gibt keine Notiz #{id}. Nutze list_notes, um die vorhandenen Nummern zu sehen.";

        Save(file);
        return $"Notiz #{id} gelöscht.";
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
