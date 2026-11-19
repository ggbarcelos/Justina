using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Justina.Api.Features.Leads;

namespace Justina.Api.Features.Documents;

public sealed class AttendanceChecklist
{
    [Key, ForeignKey(nameof(Attendance))]
    public Guid AttendanceId { get; init; }
    public AttendanceEntity Attendance { get; init; } = null!;
    public Guid TemplateId { get; init; }
    public ChecklistTemplate Template { get; init; } = null!;
    [ConcurrencyCheck]
    public long Version { get; set; } = 1;
    [ConcurrencyCheck]
    public DateTimeOffset? SentAt { get; set; }
    public string? SendKeyHash { get; set; }
    public List<AttendanceChecklistItem> Items { get; init; } = [];
}

public sealed class AttendanceChecklistItem
{
    public Guid Id { get; init; }
    public Guid AttendanceChecklistId { get; init; }
    public AttendanceChecklist AttendanceChecklist { get; init; } = null!;
    public required string Name { get; init; }
    public string? Adjustment { get; set; }
    public string? Reason { get; set; }
    public Guid? AdjustedBy { get; set; }
}
