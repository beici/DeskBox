namespace DeskBox.Models;

public sealed class TodoWidgetData
{
    public const int CurrentVersion = 5;

    public int Version { get; set; } = CurrentVersion;

    public List<TodoItem> Items { get; set; } = [];

    public TodoWidgetQuickAddDraft QuickAddDraft { get; set; } = new();
}

public sealed class TodoWidgetQuickAddDraft
{
    public string Text { get; set; } = string.Empty;

    public bool IsImportant { get; set; }

    public DateTimeOffset? DueDate { get; set; }

    public bool HasDueTime { get; set; }

    public string RecurrenceMode { get; set; } = "none";

    public bool UserManuallyOverrodeDue { get; set; }

    public bool UserManuallyOverrodeRecurrence { get; set; }
}
