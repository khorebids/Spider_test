using UnityEngine;

public sealed partial class MechanicalSpiderLocomotion
{
    private float cornerRetryTime;

    private bool ReadClimbFoot(SurfaceFoot foot, Vector3 point, Vector3 normal, out Surface face, out Vector3 anchor)
    {
        if (foot.hold.collider != null && Vector3.Dot(foot.hold.normal, normal) < .95f &&
            ReadFootFace(point, foot.hold.normal, out face, out anchor) && SharesClimbFrame(face))
            return true;

        return ReadFootFace(point, normal, out face, out anchor);
    }

    private bool ReadFootFace(Vector3 point, Vector3 normal, out Surface face, out Vector3 anchor)
    {
        bool contact = SurfaceRay(point + normal * .17f, -normal, .37f, normal, .65f, out face);
        anchor = contact ? face.point + face.normal * FootClearance : point;
        return contact;
    }

    private bool SharesClimbFrame(Surface face)
        => gripSurface.collider != null && face.collider != null &&
            gripSurface.collider.attachedRigidbody == face.collider.attachedRigidbody;

    private bool TryPlanClimbFoot(Leg leg, Vector3 desired, Vector3 hip, Vector3 normal, out Surface face, out Vector3 anchor)
    {
        if (SurfaceRay(desired + normal * .80f, -normal, 1.80f, normal, .65f, out face) &&
            TryLandOnFace(leg, hip, face, out anchor))
            return true;

        if (TryPlanCornerFoot(leg, desired, hip, normal, out face, out anchor))
            return true;

        return FindFootPlacement(leg, desired, hip, normal, true, out anchor) &&
            ReadFootFace(anchor, normal, out face, out anchor);
    }

    private bool TryPlanCornerFoot(Leg leg, Vector3 desired, Vector3 hip, Vector3 normal, out Surface face, out Vector3 anchor)
    {
        Vector3 outward = Vector3.ProjectOnPlane(desired - hip, normal).normalized;
        Vector3 side = Vector3.ProjectOnPlane(transform.right * Mathf.Sign(leg.home.x), normal).normalized;
        return TryCornerFace(leg, desired, hip, normal, outward, side, out face, out anchor)
            || (Vector3.Dot(outward, side) < .96f && TryCornerFace(leg, desired, hip, normal, side, side, out face, out anchor));
    }

    private bool TryLandOnFace(Leg leg, Vector3 hip, Surface face, out Vector3 anchor)
    {
        anchor = face.point + face.normal * FootClearance;
        float reach = leg.femurLength + leg.tibiaLength - FootReachMargin;
        float minimum = Mathf.Abs(leg.femurLength - leg.tibiaLength) + FootReachMargin;
        float distance = (anchor - hip).sqrMagnitude;
        return distance <= reach * reach && distance >= minimum * minimum && !IsPlantedFootBlocked(anchor);
    }

    private bool TryCornerFace(Leg leg, Vector3 desired, Vector3 hip, Vector3 normal, Vector3 outward,
        Vector3 legSide, out Surface face, out Vector3 anchor)
    {
        face = default;
        anchor = desired;
        if (outward.sqrMagnitude < .1f)
            return false;

        Vector3 outside = ProjectToSurface(desired, gripSurface);
        float span = Mathf.Clamp(Vector3.Dot(desired - hip, outward) + .28f, .56f, 1.85f);
        Vector3 inside = outside - outward * span;
        if (HasMainFace(outside, normal) || !HasMainFace(inside, normal))
            return false;

        // Locate the lip along this leg's reach. Then probe back towards the
        // solid from beyond the lip, at shallow depths down the adjacent face.
        for (int sample = 0; sample < 5; sample++)
        {
            Vector3 middle = (inside + outside) * .5f;
            if (HasMainFace(middle, normal))
                inside = middle;
            else
                outside = middle;
        }

        Vector3 edge = (inside + outside) * .5f;
        for (int sample = 0; sample < 3; sample++)
        {
            Vector3 origin = edge + outward * .48f - normal * (.22f + sample * .14f);
            if (SurfaceRay(origin, -outward, .77f, outward, .46f, out Surface candidate) &&
                Mathf.Abs(Vector3.Dot(candidate.normal, normal)) < .79f && Vector3.Dot(candidate.normal, legSide) > .55f &&
                SharesClimbFrame(candidate) &&
                Mathf.Abs(Vector3.Dot(candidate.point - edge, outward)) < .25f &&
                TryLandOnFace(leg, hip, candidate, out anchor))
            {
                face = candidate;
                return true;
            }
        }
        return false;
    }

    private bool HasMainFace(Vector3 point, Vector3 normal)
        => SurfaceRay(point + normal * .24f, -normal, .54f, normal, .86f, out Surface face) &&
            Mathf.Abs(Vector3.Dot(face.point - gripSurface.point, normal)) < .23f;

    private bool PlanWallStep(int index, Vector3 lead, Vector3 normal)
    {
        Leg leg = legs[index];
        SurfaceFoot foot = surfaceFeet[index];
        Vector3 desired = transform.TransformPoint(leg.home) + lead;
        foot.hasGoal = TryPlanClimbFoot(leg, desired, leg.femur.position + lead * .70f, normal, out foot.placement, out foot.goal);
        if (!foot.hasGoal)
            return false;

        SetFootTakeoff(foot, leg, normal);
        return true;
    }

    private static void SetFootTakeoff(SurfaceFoot foot, Leg leg, Vector3 normal)
    {
        foot.takeoff = leg.solvedFoot;
        foot.takeoffNormal = foot.hold.collider == null ? normal : foot.hold.normal;
    }

    private bool TryRecoverHangingFoot(Vector3 normal)
    {
        for (int i = 0; i < legs.Length; i++)
        {
            Leg leg = legs[i];
            SurfaceFoot foot = surfaceFeet[i];
            if (ReadClimbFoot(foot, leg.solvedFoot, normal, out _, out Vector3 support) &&
                (leg.solvedFoot - support).sqrMagnitude < .115f * .115f)
                continue;

            Vector3 desired = transform.TransformPoint(leg.home);
            if (!TryPlanCornerFoot(leg, desired, leg.femur.position, normal, out Surface placement, out Vector3 goal) ||
                (leg.solvedFoot - goal).sqrMagnitude < .045f * .045f)
                continue;

            foreach (SurfaceFoot candidate in surfaceFeet)
                candidate.hasGoal = false;

            foot.hasGoal = true;
            foot.placement = placement;
            foot.goal = goal;
            SetFootTakeoff(foot, leg, normal);
            wallSwing = leg.tripod;
            wallStepTime = 0f;
            return true;
        }
        return false;
    }

    private Vector3 ClimbFootSwing(SurfaceFoot foot, float t)
    {
        Vector3 from = foot.takeoff;
        Vector3 to = foot.goal;
        Vector3 first = foot.takeoffNormal;
        Vector3 second = foot.placement.normal;
        float agreement = Vector3.Dot(first, second);
        if (Mathf.Abs(agreement) >= .86f)
        {
            Vector3 step = Vector3.Lerp(from, to, Ease(t)) + second * (.17f * Mathf.Sin(Mathf.PI * t));
            return t < 1f ? ClearFootSwing(step, second, true) : to;
        }

        // Project onto the intersection of the two planes, then move the
        // waypoint outside both faces so the sole travels around the corner.
        Vector3 center = (from + to) * .5f;
        float a = Vector3.Dot(from - center, first);
        float b = Vector3.Dot(to - center, second);
        float denominator = 1f - agreement * agreement;
        Vector3 lip = center + first * ((a - agreement * b) / denominator)
            + second * ((b - agreement * a) / denominator);
        Vector3 clearance = lip + (first + second).normalized * .16f;
        return t < .45f ? Vector3.Lerp(from, clearance, Ease(t / .45f))
            : Vector3.Lerp(clearance, to, Ease((t - .45f) / .55f));
    }
}
