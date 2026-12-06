namespace IPTalker.Models;

/// <summary>
/// Saved target group containing member device IDs.
/// </summary>
public sealed class TargetGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public List<Guid> MemberDeviceIds { get; set; } = new();
}
