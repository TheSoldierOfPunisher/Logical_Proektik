using Parking.Contracts;
using Parking.Logic.Expert.Planning;

namespace Parking.Logic.Expert;

// Отражение по оси X: x' = L - x, курс' = 180° - курс, руль меняет знак.
internal static class Mirror
{
    public static ExpertInput Input(ExpertInput input)
    {
        double length = input.RoadLength;
        Area A(Area a) => Flip(a, length);
        ParkingCandidate C(ParkingCandidate c) => c with { Gap = A(c.Gap) };
        var report = new RoadReport(
            input.Report.Rows.Select(r => new EnvironmentReport(
                r.Gaps.Select(A).OrderBy(a => a.X).ToArray(), r.Candidates.Select(C).ToArray(),
                r.Blocked.Select(A).ToArray(), r.LastObservedFree.Select(A).ToArray())).ToArray(),
            input.Report.Candidates.Select(c => c with { Candidate = C(c.Candidate) }).ToArray());
        var check = input.CheckSpot;
        return input with
        {
            Report = report,
            Obstacles = input.Obstacles.Select(o => o with { Bounds = A(o.Bounds), VelocityX = -o.VelocityX }).ToArray(),
            Pose = Pose(input.Pose, length),
            Settings = input.Settings with { X = length - input.Settings.X, Direction = Heading.East },
            CheckSpot = check == null ? null : t => check(t with { Bounds = A(t.Bounds) })
        };
    }

    public static ExpertOutcome Back(ExpertOutcome outcome, ExpertInput original)
    {
        double length = original.RoadLength;
        return outcome with
        {
            Pose = original.Pose,
            Target = outcome.Target is { } t ? t with { Bounds = Flip(t.Bounds, length) } : null,
            Command = outcome.Command with { SteeringDegrees = -outcome.Command.SteeringDegrees },
            Trajectory = outcome.Trajectory is { } plan ? Trajectory(plan, length) : null,
            Assessments = outcome.Assessments.Select(a => a.BlockedApproach is { } gap
                ? a with { BlockedApproach = Flip(gap, length) } : a).ToArray()
        };
    }

    private static Area Flip(Area a, double length) => a with { X = length - a.X - a.Width };

    private static VehiclePose Pose(VehiclePose p, double length) => p with
    {
        X = length - p.X,
        HeadingDegrees = Geometry.NormalizeDegrees(180 - p.HeadingDegrees),
        SteeringDegrees = -p.SteeringDegrees
    };

    private static PathPoint Point(PathPoint p, double length) => p with
    {
        X = length - p.X,
        HeadingDegrees = Geometry.NormalizeDegrees(180 - p.HeadingDegrees),
        SteeringDegrees = -p.SteeringDegrees
    };

    private static PlannedTrajectory Trajectory(PlannedTrajectory plan, double length) => plan with
    {
        Points = plan.Points.Select(p => Point(p, length)).ToArray(),
        Segments = plan.Segments.Select(s => s with
        {
            SteeringDegrees = -s.SteeringDegrees,
            Points = s.Points.Select(p => Point(p, length)).ToArray()
        }).ToArray(),
        StartPose = plan.StartPose with { X = length - plan.StartPose.X },
        FinishPose = Pose(plan.FinishPose, length)
    };
}
