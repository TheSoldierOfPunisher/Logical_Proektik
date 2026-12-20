using Parking.Contracts;
using Parking.Logic.Expert.Control;
using Parking.Logic.Expert.Inference;
using Parking.Logic.Expert.Planning;

namespace Parking.Logic.Expert;

public sealed record ExpertObstacle(string Id, Area Bounds, bool Moving = false, double VelocityX = 0);

public sealed record ExpertInput(
    RoadReport Report,
    IReadOnlyList<ExpertObstacle> Obstacles,
    VehiclePose Pose,
    VehicleSettings Settings,
    double RoadLength,
    double RoadWidth,
    double LaneWidth,
    int Rows,
    Func<SpotTarget, SpotCheck>? CheckSpot = null,
    IReadOnlyList<string>? Notes = null,
    bool ContinuousSearch = false);

public sealed record MembershipValue(string Name, double Degree, string Meaning);

public sealed record SpotAssessment(
    string Id,
    int Row,
    Area Gap,
    double Free,
    double Access,
    double Fit,
    double Room,
    double Suitability,
    double Preference,
    bool Chosen,
    bool PreviouslyChosen,
    string Reason,
    Area? BlockedApproach = null);

public sealed record ExpertOutcome(
    VehiclePose Pose,
    string GoalCode,
    string Goal,
    string PhaseCode,
    string Phase,
    string ManoeuvreCode,
    SpotTarget? Target,
    string? TargetId,
    string? TargetLabel,
    string Reason,
    IReadOnlyList<FactInfo> Facts,
    IReadOnlyList<RuleApplication> Applications,
    IReadOnlyList<ConflictDecision> Conflicts,
    IReadOnlyList<MembershipValue> Membership,
    string InferenceText,
    IReadOnlyList<string> ManoeuvreSequence,
    string ManeuverText,
    ControlCommand Command,
    PlannedTrajectory? Trajectory,
    double Progress,
    IReadOnlyList<SpotAssessment> Assessments,
    string Stop,
    string Replan,
    string Change,
    string Result,
    bool Completed,
    string? ObstacleNote,
    string? Event)
{
    public string FactsText => Facts.Count == 0 ? "—" : string.Join("\n", Facts.Select(f =>
        $"{(f.IsGiven ? "•" : "⇒")} {f.Display}  μ={f.Degree:F2}" +
        (f.RuleId == null ? "" : $"  [{f.RuleId}]")));

    public string RulesText => Applications.Count == 0 ? "—" : string.Join("\n", Applications
        .Where(a => a.Status == RuleApplicationStatus.Fired || a.Status == RuleApplicationStatus.RejectedByConflict)
        .Select(a => $"{a.RuleId} {a.RuleName} [{a.StatusText}]: {a.Instantiation}  μ={a.Degree:F2}"));

    public string MembershipText => Membership.Count == 0 ? "—" : string.Join("\n", Membership.Select(m =>
        $"{m.Name}   {m.Degree:F3}   {m.Meaning}"));

    public string CommandsText => Command.Text;

    public string ManeuverTextFull => ManeuverText;

    public string FactsOnlyText => string.Join("\n", Facts.Select(f => $"{f.Display}  μ={f.Degree:F2}"));
}

public static class ExpertLabels
{
    public static string SpotLabel(string id, SpotTarget? target) =>
        target == null ? id : $"{id} (ряд {target.Row}, X {target.Bounds.X:F1}, ширина {target.Bounds.Width:F1} м)";
}
