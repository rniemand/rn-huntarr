namespace RnHuntarr.Data;

/// <summary>PROB-08: something an admin, or whoever reported it, says about a <see cref="ProblemReport"/>.</summary>
public sealed class ProblemMessage
{
    public long Id { get; set; }
    public long ReportId { get; set; }
    public int UserId { get; set; } // who says it
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
