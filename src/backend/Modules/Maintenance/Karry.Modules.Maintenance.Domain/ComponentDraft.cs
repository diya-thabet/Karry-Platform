namespace Karry.Modules.Maintenance.Domain;

/// <summary>A part to add to the company's list: its sheet, and the library part it is taken from (null: described by the company).</summary>
public sealed record ComponentDraft(ComponentSheet Sheet, string? LibraryKey = null);
