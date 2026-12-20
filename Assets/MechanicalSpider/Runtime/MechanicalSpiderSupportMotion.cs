using UnityEngine;

public sealed partial class MechanicalSpiderLocomotion
{
    private struct SupportMotion
    {
        public Vector3 before, after;
        public Quaternion rotation;

        public Vector3 Point(Vector3 point) => after + rotation * (point - before);
    }

    private Surface groundSupport, transferSource;

    private bool ReadSupportMotion(ref Surface surface, out SupportMotion motion)
    {
        motion = default;
        Collider shape = surface.collider;
        if (shape == null || !shape.enabled || !shape.gameObject.activeInHierarchy)
            return false;

        Rigidbody body = shape.attachedRigidbody;
        if (body == null || !IsExternalSurface(shape, false))
            return false;

        Transform frame = body.transform;
        Vector3 position = frame.position;
        Quaternion rotation = frame.rotation;
        motion.before = surface.bodyPosition;
        motion.after = position;
        motion.rotation = rotation * Quaternion.Inverse(surface.bodyRotation);
        bool changed = !position.Equals(surface.bodyPosition) || !rotation.Equals(surface.bodyRotation);
        surface.bodyPosition = position;
        surface.bodyRotation = rotation;
        if (changed)
        {
            surface.point = motion.Point(surface.point);
            surface.normal = motion.rotation * surface.normal;
        }
        return changed;
    }

    private void FollowMovingSupport()
    {
        switch (surfaceState)
        {
            case SurfaceState.Floor:
                if (phase != MotionPhase.Flight && ReadSupportMotion(ref groundSupport, out SupportMotion ground))
                    CarryActor(ground, true);
                break;
            case SurfaceState.Crawl:
                if (ReadSupportMotion(ref gripSurface, out SupportMotion grip))
                {
                    CarryActor(grip, false);
                    foreach (SurfaceFoot foot in surfaceFeet)
                    {
                        foot.takeoff = grip.Point(foot.takeoff);
                        foot.takeoffNormal = grip.rotation * foot.takeoffNormal;
                        foot.goal = grip.Point(foot.goal);
                        if (foot.hold.collider != null)
                        {
                            foot.hold.point = grip.Point(foot.hold.point);
                            foot.hold.normal = grip.rotation * foot.hold.normal;
                        }
                        if (foot.placement.collider != null)
                        {
                            foot.placement.point = grip.Point(foot.placement.point);
                            foot.placement.normal = grip.rotation * foot.placement.normal;
                        }
                    }
                }
                break;
            case SurfaceState.Reach:
            case SurfaceState.Transfer:
                FollowMovingTransition();
                break;
        }
    }

    private void FollowMovingTransition()
    {
        if (ReadSupportMotion(ref transferSource, out SupportMotion source))
        {
            sourceUp = source.rotation * sourceUp;
            transferFromCenter = source.Point(transferFromCenter);
            transferFromRotation = source.rotation * transferFromRotation;
            foreach (SurfaceFoot foot in surfaceFeet)
                foot.start = source.Point(foot.start);

            if (surfaceState == SurfaceState.Reach)
                CarryActor(source, reachFallback == SurfaceState.Floor);
        }

        if (ReadSupportMotion(ref transferSurface, out SupportMotion destination))
        {
            transferRoot = destination.Point(transferRoot);
            transferToCenter = destination.Point(transferToCenter);
            transferRotation = destination.rotation * transferRotation;
            foreach (SurfaceFoot foot in surfaceFeet)
                if (foot.first || foot.hasGoal)
                    foot.goal = destination.Point(foot.goal);
        }
    }

    private void CarryActor(SupportMotion motion, bool upright)
    {
        Vector3 destination = motion.Point(transform.position);
        Quaternion rotation = motion.rotation * transform.rotation;
        if (upright)
        {
            Vector3 forward = Vector3.ProjectOnPlane(rotation * Vector3.back, Vector3.up);
            if (forward.sqrMagnitude > .001f)
                rotation = Facing(forward);
            else
                rotation = transform.rotation;
        }

        Quaternion actorRotation = rotation * Quaternion.Inverse(transform.rotation);
        transform.rotation = rotation;
        controller.Move(destination - transform.position);
        climbVelocity = motion.rotation * climbVelocity;
        bodyLean = actorRotation * bodyLean;
        if (phase == MotionPhase.Windup)
        {
            turnFrom = actorRotation * turnFrom;
            turnTo = actorRotation * turnTo;
            jumpDirection = actorRotation * jumpDirection;
            if (jumpFromWall)
                jumpUp = actorRotation * jumpUp;
            windupLean = actorRotation * windupLean;
        }

        foreach (Leg leg in legs)
        {
            leg.plant = motion.Point(leg.plant);
            leg.liftOff = motion.Point(leg.liftOff);
            leg.landing = motion.Point(leg.landing);
            leg.solvedFoot = motion.Point(leg.solvedFoot);
            leg.requestedFoot = motion.Point(leg.requestedFoot);
            leg.clearanceFoot = motion.Point(leg.clearanceFoot);
            leg.sprintFrom = motion.Point(leg.sprintFrom);
            if (phase == MotionPhase.Landing)
            {
                leg.jumpStart = motion.Point(leg.jumpStart);
                leg.impact = motion.Point(leg.impact);
                leg.recovery = motion.Point(leg.recovery);
            }
        }
    }

    private void RecordGroundSupport()
    {
        if (surfaceState != SurfaceState.Floor || phase == MotionPhase.Flight)
        {
            groundSupport = default;
            return;
        }

        Vector3 origin = transform.TransformPoint(controller.center) + Vector3.up * .12f;
        if (SurfaceRay(origin, Vector3.down, controller.height * .5f + .28f,
            Vector3.up, WalkableNormalY, out Surface surface, true) &&
            surface.collider.attachedRigidbody != null && IsExternalSurface(surface.collider, false))
        {
            groundSupport = surface;
            return;
        }

        groundSupport = default;
    }
}
