using FlintBot.Core.Comon.Interfaces;

namespace FlintBot.Core.Infrastructure.Tools;

public static class FlintBotTools
{
    public static ToolRegistry CreateRegistry(IDateTimeProvider time, string dataDirectory)
    {
        var basic = new BasicTools(time, Random.Shared);
        var notes = new NoteTools(Path.Combine(dataDirectory, "notes.json"), time);

        return new ToolRegistry()
            .Add(basic.GetCurrentTime, "get_current_time", ToolRisk.ReadOnly)
            .Add(basic.RollDice, "roll_dice", ToolRisk.ReadOnly)
            .Add(notes.ListNotes, "list_notes", ToolRisk.ReadOnly)
            .Add(notes.AddNote, "add_note", ToolRisk.Write)
            .Add(notes.EditNote, "edit_note", ToolRisk.Write)
            .Add(notes.DeleteNote, "delete_note", ToolRisk.Destructive);
    }
}
