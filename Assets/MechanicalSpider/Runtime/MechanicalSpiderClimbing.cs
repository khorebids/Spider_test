using System;
using UnityEngine;

public sealed partial class MechanicalSpiderLocomotion
{
    [Header("Surface traversal")]
    [SerializeField, Min(0.1f)] private float climbSpeed = 2.6f;
    [SerializeField, Min(0.2f)] private float gripReach = 1.18f;
    [SerializeField, Min(0.2f)] private float transferDuration = 0.54f;
    [SerializeField, Min(0.05f)] private float reachDuration = 0.17f;
    [SerializeField, Range(.2f, 1f)] private float airborneTransferTimeScale = .52f;

    private enum SurfaceState { Floor, Reach, Transfer, Crawl, Falling }

    private struct Surface
    {
        public Collider collider;
        public Vector3 point, normal;
        public Vector3 bodyPosition;
        public Quaternion bodyRotation;
    }

    private sealed class SurfaceFoot
    {
        public Vector3 start, goal, takeoff, takeoffNormal;
        public Surface hold, placement;
        public int order;
        public bool first, hasGoal;
    }

    private sealed class ToolFold
    {
        public Transform a, b, c, extension;
        public Quaternion restA, restB, restC;
        public Vector3 axisA, axisB, axisC, wristRest, settledWrist;
        public Bounds boundsA, boundsB, boundsC;
        public float side, amount, previousAmount, reachSwivel;
        public Vector3 bias, previousBias;
        public Quaternion settledA, settledB, settledC;
        public bool hasSettledPose;
    }

    private const float SurfaceClearance = 0.018f;
    private readonly RaycastHit[] surfaceHits = new RaycastHit[24];
    private readonly Collider[] toolOverlaps = new Collider[24];
    private SurfaceFoot[] surfaceFeet;
    private const float ToolAimTransition = .5f;

    private ToolFold[] foldingTools;
    private MechanicalSpiderGrabber grabber;
    private MechanicalSpiderBlade blade;
    private Vector3 toolAimTarget, toolAimLocal;
    private bool hasToolAimTarget, toolAiming;
    private float toolAimFrom, toolAimElapsed, toolAimBlend;
    private SurfaceState surfaceState, reachFallback;
    private Surface gripSurface, transferSurface;
    private Vector3 transferFromCenter, transferToCenter, transferRoot, sourceUp;
    private Vector3 climbVelocity, fallVelocity;
    private Quaternion transferFromRotation, transferRotation;
    private float surfaceTime, wallStepTime, airGripRetry;
    private int wallSwing = -1, nextWallTripod, wallRestSteps;
    private bool outsideEdge, airborneTransfer;

    private bool TraversingSurface => surfaceState != SurfaceState.Floor && surfaceState != SurfaceState.Falling;
    public Vector3 CameraSurfaceUp => TraversingSurface || jumpFromWall ? transform.up : Vector3.up;

    private void InitializeSurfaceTraversal()
    {
        surfaceFeet = new SurfaceFoot[legs.Length];
        for (int i = 0; i < surfaceFeet.Length; i++)
            surfaceFeet[i] = new SurfaceFoot();

        grabber = GetComponent<MechanicalSpiderGrabber>();
        blade = GetComponent<MechanicalSpiderBlade>();
        foldingTools = new[] { GetToolFold("Claw", -1f), GetToolFold("Drill", 1f) };
    }

    private ToolFold GetToolFold(string kind, float side)
    {
        var a = chassis.Find("Tool_" + kind + "_01_Coxa");
        var b = a == null ? null : a.Find("Tool_" + kind + "_02_Link");
        var c = b == null ? null : b.Find("Tool_" + kind + "_03_" + kind);
        if (c == null)
            return default;

        return new ToolFold
        {
            a = a, b = b, c = c, side = side,
            wristRest = c.localPosition,
            extension = b.Find("Tool_Claw_Extension"),
            restA = a.localRotation, restB = b.localRotation, restC = c.localRotation,
            axisA = a.InverseTransformDirection((b.position - a.position).normalized),
            axisB = b.InverseTransformDirection((c.position - b.position).normalized),
            axisC = c.InverseTransformDirection((-transform.forward - transform.up * .24f + transform.right * (side * .14f)).normalized),
            boundsA = ToolBounds(a), boundsB = ToolBounds(b), boundsC = ToolTipBounds(c)
        };
    }

    private static Bounds ToolBounds(Transform part)
    {
        var filter = part.GetComponent<MeshFilter>();
        return filter != null && filter.sharedMesh != null ? filter.sharedMesh.bounds : default;
    }

    private static Bounds ToolTipBounds(Transform part)
    {
        Bounds bounds = ToolBounds(part);
        foreach (Transform child in part)
            if (child.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null)
                bounds.Encapsulate(WorldBounds(Matrix4x4.TRS(child.localPosition, child.localRotation, child.localScale),
                    filter.sharedMesh.bounds));
        return bounds;
    }

    internal void SetToolAimTarget(bool hasTarget, Vector3 point)
    {
        hasToolAimTarget = hasTarget;
        toolAimTarget = point;
    }

    private void UpdateToolAim(float dt)
    {
        bool inFront = hasToolAimTarget && Vector3.Dot(-transform.forward, toolAimTarget - chassis.position) > .02f;
        if (inFront)
        {
            Vector3 target = transform.InverseTransformPoint(toolAimTarget);
            toolAimLocal = toolAimBlend == 0f
                ? target : Vector3.Lerp(toolAimLocal, target, 1f - Mathf.Exp(-18f * dt));
        }

        if (toolAiming != inFront)
        {
            toolAiming = inFront;
            toolAimFrom = toolAimBlend;
            toolAimElapsed = 0f;
        }

        toolAimElapsed = Mathf.Min(ToolAimTransition, toolAimElapsed + dt);
        toolAimBlend = Mathf.Lerp(toolAimFrom, toolAiming ? 1f : 0f, Ease(toolAimElapsed / ToolAimTransition));
    }

    private void UpdateToolFold(Vector3 wish, float dt)
    {
        UpdateToolAim(dt);
        if (blade != null && blade.isActiveAndEnabled)
            blade.Advance(dt);
        bool transferring = surfaceState == SurfaceState.Reach || surfaceState == SurfaceState.Transfer;
        Vector3 velocity = surfaceState == SurfaceState.Crawl ? climbVelocity : commandVelocity;
        if (phase == MotionPhase.Flight)
            velocity = jumpVelocity;
        Vector3 travel = Vector3.ClampMagnitude(velocity * .17f + wish * .20f, 1.9f);
        foreach (ToolFold tool in foldingTools)
        {
            if (tool == null)
                continue;

            bool reaching = IsClawReaching(tool) || IsBladeStriking(tool);
            if (!reaching)
                tool.reachSwivel = 0f;
            bool blocked = transferring || (!reaching && ToolRestIsBlocked(tool, travel));
            tool.previousAmount = tool.amount;
            tool.previousBias = tool.bias;
            tool.amount = Mathf.MoveTowards(tool.amount, blocked ? 1f : 0f, dt * (blocked ? 13f : 4.5f));
            tool.bias = Vector3.MoveTowards(tool.bias, Vector3.zero, dt * 3f);
            ApplyToolPose(tool, tool.amount, tool.bias);
        }
    }

    private bool HasBlade(ToolFold tool)
        => tool.side < 0f && blade != null && blade.isActiveAndEnabled && blade.IsEquipped;

    private bool IsBladeStriking(ToolFold tool) => HasBlade(tool) && blade.PoseWeight > 0f;

    private bool IsClawReaching(ToolFold tool)
        => tool.side < 0f && !HasBlade(tool) && grabber != null && grabber.isActiveAndEnabled && grabber.PoseWeight > 0f;

    private void ApplyToolPose(ToolFold tool, float amount, Vector3 bias)
    {
        tool.c.localPosition = tool.wristRest;
        Vector3 up = transform.up;
        Vector3 heading = -transform.forward;
        Vector3 side = transform.right * tool.side;
        Vector3 target = transform.TransformPoint(toolAimLocal);
        bool grabClaw = tool.side < 0f && grabber != null && grabber.isActiveAndEnabled;
        float aimBlend = grabClaw && grabber.SuppressClawAim ? 0f : toolAimBlend;
        AimTool(tool.a, tool.restA, tool.axisA, side * .75f - heading * .43f + up * .55f + bias, amount,
            target, tool.axisA, 22f, aimBlend);
        AimTool(tool.b, tool.restB, tool.axisB, -side * .24f - heading * .58f + up * .78f + bias, amount,
            target, tool.axisB, 38f, aimBlend);
        AimTool(tool.c, tool.restC, tool.axisC, -heading * .91f + side * .17f + up * .38f + bias, amount,
            target, Vector3.down, 180f, aimBlend);
        if (amount < 1f)
        {
            if (IsBladeStriking(tool))
                ReachWithClaw(tool, blade.PosePoint, blade.PoseApproach,
                    blade.PoseWeight * (1f - amount), blade.PosePlane);
            else if (IsClawReaching(tool))
                ReachWithClaw(tool, grabber.PosePoint, grabber.PoseApproach, grabber.PoseWeight * (1f - amount));
        }
        UpdateClawExtensionMesh(tool);
    }

    private bool ToolRestIsBlocked(ToolFold tool, Vector3 travel)
    {
        Matrix4x4 a = tool.a.parent.localToWorldMatrix * Matrix4x4.TRS(tool.a.localPosition, tool.restA, tool.a.localScale);
        Matrix4x4 b = a * Matrix4x4.TRS(tool.b.localPosition, tool.restB, tool.b.localScale);
        Matrix4x4 c = b * Matrix4x4.TRS(tool.c.localPosition, tool.restC, tool.c.localScale);
        return ToolVolumeIsBlocked(tool.boundsC, c, travel) || ToolVolumeIsBlocked(tool.boundsB, b, travel) ||
            ToolVolumeIsBlocked(tool.boundsA, a, travel);
    }

    private bool ToolVolumeIsBlocked(Bounds bounds, Matrix4x4 pose, Vector3 travel)
    {
        Vector3 center = pose.MultiplyPoint3x4(bounds.center);
        Vector3 extents = Vector3.Scale(bounds.extents, pose.lossyScale) + Vector3.one * .035f;
        Quaternion rotation = pose.rotation;
        int count = Physics.OverlapBoxNonAlloc(center, extents, toolOverlaps, rotation, groundLayers,
            QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (IsExternalSurface(toolOverlaps[i], false))
                return true;

        float distance = travel.magnitude;
        if (distance <= .001f)
            return false;

        count = Physics.BoxCastNonAlloc(center, extents, travel / distance, surfaceHits, rotation, distance,
            groundLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            if (IsExternalSurface(surfaceHits[i].collider, false))
                return true;
        return false;
    }

    private static void AimTool(Transform joint, Quaternion rest, Vector3 foldAxis, Vector3 foldedDirection, float fold,
        Vector3 aimPoint, Vector3 aimAxis, float aimLimit, float aimBlend)
    {
        Quaternion baseline = joint.parent.rotation * rest;
        Quaternion folded = Quaternion.FromToRotation(baseline * foldAxis, foldedDirection) * baseline;
        Quaternion pose = baseline;
        Vector3 direction = aimPoint - joint.position;
        if (aimBlend > 0f && fold < 1f && direction.sqrMagnitude > .0001f)
        {
            Quaternion aimed = Quaternion.FromToRotation(baseline * aimAxis, direction) * baseline;
            pose = Quaternion.Slerp(baseline, Quaternion.RotateTowards(baseline, aimed, aimLimit), aimBlend);
        }

        joint.rotation = Quaternion.Slerp(pose, folded, fold);
    }

    private void ReachWithClaw(ToolFold tool, Vector3 point, Vector3 preferredApproach, float weight,
        Vector3 bladePlane = default)
    {
        Vector3 shoulder = tool.a.position;
        Vector3 offset = point - shoulder;
        float distance = offset.magnitude;
        Vector3 direct = distance > .001f ? offset / distance : -transform.forward;
        float upper = Vector3.Distance(shoulder, tool.b.position);
        float lower = tool.b.TransformVector(tool.wristRest).magnitude;
        float gripDepth = tool.c.TransformVector(Vector3.down * MechanicalSpiderGrabber.GripDepth).magnitude;
        float minReach = Mathf.Abs(upper - lower) + .025f;
        float maxReach = upper + lower - .055f;

        Vector3 approach = preferredApproach.sqrMagnitude > .001f ? preferredApproach.normalized : direct;
        float preferredReach = (offset - approach * gripDepth).magnitude;
        if (distance > .001f && (preferredReach < minReach || preferredReach > maxReach))
        {
            // Swing the wrist around the contact so even a very close object can sit between the jaws.
            float reachLimit = Mathf.Clamp(preferredReach, minReach, maxReach);
            float cosine = Mathf.Clamp((distance * distance + gripDepth * gripDepth - reachLimit * reachLimit)
                / (2f * distance * gripDepth), -1f, 1f);
            Vector3 tangent = Vector3.ProjectOnPlane(approach, direct);
            if (tangent.sqrMagnitude < .001f)
                tangent = Vector3.ProjectOnPlane(transform.up - transform.right * .45f, direct);
            if (tangent.sqrMagnitude < .001f)
                tangent = Vector3.ProjectOnPlane(transform.forward, direct);
            approach = direct * cosine + tangent.normalized * Mathf.Sqrt(Mathf.Max(0f, 1f - cosine * cosine));
        }

        Vector3 toWrist = offset - approach * gripDepth;
        float wristDistance = toWrist.magnitude;
        Vector3 direction = wristDistance > .001f ? toWrist / wristDistance : direct;
        float extension = tool.extension != null
            ? Mathf.Clamp(wristDistance - maxReach, 0f, MechanicalSpiderGrabber.MaxForearmExtension) : 0f;
        float link = lower + extension;
        float reach = Mathf.Clamp(wristDistance, Mathf.Abs(upper - link) + .005f, upper + link - .005f);
        float along = (upper * upper - link * link + reach * reach) / (2f * reach);
        float bendHeight = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
        Vector3 bend = Vector3.ProjectOnPlane(transform.up - transform.right * .57f, direction);
        if (bend.sqrMagnitude < .001f)
            bend = Vector3.ProjectOnPlane(-transform.right, direction);

        bend = Quaternion.AngleAxis(tool.reachSwivel, direction) * bend.normalized;
        Vector3 elbow = shoulder + direction * along + bend * bendHeight;
        Vector3 wrist = shoulder + direction * reach;
        Quaternion fromA = tool.a.localRotation, fromB = tool.b.localRotation, fromC = tool.c.localRotation;
        tool.a.rotation = Quaternion.FromToRotation(tool.a.TransformDirection(tool.axisA), elbow - shoulder) * tool.a.rotation;
        tool.b.rotation = Quaternion.FromToRotation(tool.b.TransformDirection(tool.axisB), wrist - tool.b.position) * tool.b.rotation;
        Vector3 plane = Vector3.ProjectOnPlane(bladePlane, approach);
        tool.c.rotation = plane.sqrMagnitude > .001f
            ? Quaternion.LookRotation(plane, -approach)
            : Quaternion.FromToRotation(tool.c.TransformDirection(Vector3.down), approach) * tool.c.rotation;

        tool.a.localRotation = Quaternion.Slerp(fromA, tool.a.localRotation, weight);
        tool.b.localRotation = Quaternion.Slerp(fromB, tool.b.localRotation, weight);
        tool.c.localRotation = Quaternion.Slerp(fromC, tool.c.localRotation, weight);
        tool.c.localPosition = tool.wristRest * (1f + extension * weight / lower);
    }

    private static void UpdateClawExtensionMesh(ToolFold tool)
    {
        if (tool.extension == null)
            return;

        Vector3 inner = tool.wristRest - tool.wristRest.normalized * .16f;
        Vector3 span = tool.c.localPosition - inner;
        tool.extension.localPosition = inner + span * .5f;
        tool.extension.localScale = new Vector3(.09f, span.magnitude * .5f, .09f);
    }

    private bool StepSurfaceTraversal(Vector3 wish, Vector3 turnDirection, float dt)
    {
        switch (surfaceState)
        {
            case SurfaceState.Reach:
                UpdateReach(dt);
                return true;
            case SurfaceState.Transfer:
                UpdateTransfer(dt);
                return true;
            case SurfaceState.Crawl:
                UpdateClimb(wish, turnDirection, dt);
                return true;
            case SurfaceState.Falling:
                UpdateSurfaceFall(dt);
                return true;
        }

        if (jumpBuffer > 0f || !controller.isGrounded || wish.sqrMagnitude < .01f)
            return false;

        return TryBeginSurfaceTransfer(wish.normalized);
    }

    private bool TryBeginAirGrip(Vector3 approach, float dt)
    {
        airGripRetry = Mathf.Max(0f, airGripRetry - dt);
        Vector3 heading = Vector3.ProjectOnPlane(approach, transform.up);
        return airGripRetry <= 0f && heading.sqrMagnitude > .01f &&
            TryBeginSurfaceTransfer(heading.normalized, true);
    }

    private bool TryPlanWallHop(out float length)
    {
        float clearance = .85f;
        foreach (Leg leg in legs)
        {
            float reachAlongWall = Vector3.Dot(transform.TransformVector(leg.home), jumpDirection);
            clearance = Mathf.Max(clearance, reachAlongWall + .24f);
        }

        Vector3 origin = transform.position;
        float boundary = jumpDistance + clearance;
        if (SurfaceRay(origin + jumpUp * .38f, jumpDirection, boundary, -jumpDirection, .48f, out Surface obstruction))
            boundary = Vector3.Dot(obstruction.point - origin, jumpDirection);

        float lastSupport = 0f;
        int samples = Mathf.Max(1, Mathf.CeilToInt(boundary / .34f));
        for (int i = 1; i <= samples; i++)
        {
            float ahead = boundary * i / samples;
            if (TryWallHopFace(origin + jumpDirection * ahead, out _))
            {
                lastSupport = ahead;
                continue;
            }

            for (int refine = 0; refine < 4; refine++)
            {
                float middle = (lastSupport + ahead) * .5f;
                if (TryWallHopFace(origin + jumpDirection * middle, out _))
                    lastSupport = middle;
                else
                    ahead = middle;
            }
            boundary = lastSupport;
            break;
        }

        length = Mathf.Clamp(boundary - clearance, 0f, jumpDistance);
        return length >= 1.15f;
    }

    private bool TryWallHopFace(Vector3 point, out Surface face)
        => SurfaceRay(point + jumpUp * .56f, -jumpUp, 1.15f, jumpUp, .91f, out face)
            && Mathf.Abs(Vector3.Dot(face.point - gripSurface.point, jumpUp)) <= .46f;

    private void PlanHopFeet(Vector3 destination)
    {
        foreach (Leg leg in legs)
        {
            Vector3 desired = destination + transform.TransformVector(ImpactFootLocal(leg, transform.rotation));
            Vector3 hip = destination + (leg.femur.position - transform.position);
            leg.hasHopPlant = FindFootPlacement(leg, desired, hip, jumpUp, true, out leg.hopPlant);
        }
    }

    private bool TryLandWallHop()
    {
        if (!TryWallHopFace(transform.position, out Surface face) || !HasWallContact(jumpUp))
            return false;

        gripSurface = face;
        surfaceState = SurfaceState.Crawl;
        BeginLanding(true);
        return true;
    }

    private bool HasGroundBelowHop()
    {
        Vector3 center = transform.TransformPoint(controller.center);
        return SurfaceRay(center, Vector3.down, controller.height * .5f + .20f,
            Vector3.up, WalkableNormalY, out Surface ground, true) && !IsLaunchFace(ground);
    }

    private bool IsLaunchFace(Surface surface)
        => Vector3.Dot(surface.normal, jumpUp) > .91f &&
            Mathf.Abs(Vector3.Dot(surface.point - gripSurface.point, jumpUp)) <= .46f;

    private bool TryCatchDuringWallJump(Vector3 velocity, float dt)
    {
        airGripRetry = Mathf.Max(0f, airGripRetry - dt);
        if (phaseTime < .085f || airGripRetry > 0f || velocity.sqrMagnitude < .01f)
            return false;

        return TryReachAlongJump(velocity.normalized);
    }

    private bool TryReachAlongJump(Vector3 heading)
    {
        Vector3 up = transform.up;
        for (int i = 0; i < 3; i++)
        {
            Vector3 origin = transform.position + up * (.18f + i * .27f);
            if (!SurfaceRay(origin, heading, gripReach, -heading, .42f, out Surface hit))
                continue;

            bool walkableFromAbove = heading.y < 0f && hit.normal.y >= WalkableNormalY;
            if (IsLaunchFace(hit) || hit.normal.y > .94f || walkableFromAbove)
                continue;

            if (BeginSurfaceReach(heading, hit, true, false))
                return true;
        }
        return false;
    }

    private bool TryBeginSurfaceTransfer(Vector3 heading, bool airborne = false)
    {
        Vector3 up = transform.up;
        if (FindInside(heading, up, gripReach, out Surface found) ||
            (!airborne && surfaceState == SurfaceState.Crawl && FindWalkableExit(heading, up, out found)))
            return BeginSurfaceReach(heading, found, airborne, false);

        return !airborne && FindOutside(heading, up, out found) && BeginSurfaceReach(heading, found, false, true);
    }

    private bool BeginSurfaceReach(Vector3 heading, Surface found, bool airborne, bool wrap)
    {
        Vector3 up = transform.up;
        outsideEdge = wrap;
        sourceUp = up;
        transferSurface = found;
        transferSource = airborne ? default : surfaceState == SurfaceState.Crawl ? gripSurface : groundSupport;
        Quaternion bend = Vector3.Dot(up, found.normal) < -.995f
            ? Quaternion.AngleAxis(180f, transform.forward)
            : Quaternion.FromToRotation(up, found.normal);
        Vector3 tangent = Vector3.ProjectOnPlane(heading, up);
        Vector3 nextHeading = tangent.sqrMagnitude > .01f
            ? Vector3.ProjectOnPlane(bend * tangent, found.normal).normalized : Vector3.zero;
        Vector3 nextFacing = Vector3.ProjectOnPlane(bend * -transform.forward, found.normal).normalized;
        transferRotation = Quaternion.LookRotation(-nextFacing, found.normal);
        float advance = airborne ? .52f : outsideEdge ? .89f : 1.09f;
        transferRoot = ProjectToSurface(transform.position, found) + nextHeading * advance;
        transferFromCenter = transform.TransformPoint(controller.center);
        transferToCenter = transferRoot + transferRotation * controller.center;
        transferFromRotation = transform.rotation;

        Vector3 lead = tangent.sqrMagnitude > .01f ? tangent : -transform.forward;
        int[] order = new int[legs.Length];
        for (int i = 0; i < order.Length; i++)
            order[i] = i;
        Array.Sort(order, (a, b) => Vector3.Dot(transform.TransformVector(legs[b].home), lead)
            .CompareTo(Vector3.Dot(transform.TransformVector(legs[a].home), lead)));

        bool anyReach = false;
        for (int rank = 0; rank < order.Length; rank++)
        {
            int i = order[rank];
            Leg leg = legs[i];
            SurfaceFoot foot = surfaceFeet[i];
            foot.order = rank;
            foot.start = leg.solvedFoot;
            foot.first = false;
            foot.hasGoal = false;
            if (rank > 1)
                continue;

            Vector3 home = transform.TransformPoint(leg.home);
            Vector3 reach = outsideEdge ? home + nextHeading * .42f : home + nextHeading * .66f;
            Vector3 goal = ProjectToSurface(reach, found);
            Vector3 hip = leg.femur.position;
            Vector3 closest = ProjectToSurface(hip, found);
            float normalDistance = Vector3.Dot(hip - closest, found.normal);
            float maxDistance = leg.femurLength + leg.tibiaLength - .10f;
            float radialReach = Mathf.Sqrt(Mathf.Max(0f, maxDistance * maxDistance - normalDistance * normalDistance));
            goal = closest + Vector3.ClampMagnitude(goal - closest, radialReach);
            if (radialReach > .04f && FindFootPlacement(leg, goal, hip, found.normal, true, out foot.goal))
            {
                foot.first = true;
                anyReach = true;
            }
        }
        if (!anyReach)
            return false;

        ResetGaitForSurface();
        reachFallback = surfaceState;
        airborneTransfer = airborne;
        surfaceState = SurfaceState.Reach;
        surfaceTime = 0f;
        return true;
    }

    private void ResetGaitForSurface()
    {
        sprintPhase = SprintPhase.Inactive;
        swinging = -1;
        swingRemainder = 0f;
        forceGaitStep = false;
        wallSwing = -1;
        wallRestSteps = 0;
        cornerRetryTime = 0f;
        commandVelocity = Vector3.zero;
        climbVelocity = Vector3.zero;
    }

    private void UpdateReach(float dt)
    {
        surfaceTime += dt;
        float t = Mathf.Clamp01(surfaceTime / (reachDuration * (airborneTransfer ? airborneTransferTimeScale : 1f)));
        SetBodyPose(Mathf.Lerp(bodyLift, 0f, dt * 12f), Vector3.Lerp(bodyLean, Vector3.zero, dt * 12f));
        bool contact = false;
        for (int i = 0; i < legs.Length; i++)
        {
            SurfaceFoot foot = surfaceFeet[i];
            Leg leg = legs[i];
            SolveLeg(leg, foot.first ? SurfaceStep(foot.start, foot.goal, t, outsideEdge) : foot.start);
            if (t >= 1f && foot.first && TryReadFootContact(foot.goal, transferSurface.normal, true, out Vector3 point) &&
                (leg.solvedFoot - point).sqrMagnitude < .15f * .15f)
                contact = true;
        }
        if (t < 1f)
            return;

        if (!contact)
        {
            surfaceState = reachFallback;
            if (surfaceState == SurfaceState.Crawl)
                gripSurface = transferSource;
            else if (!airborneTransfer)
                groundSupport = transferSource;
            if (airborneTransfer)
                airGripRetry = .16f;
            return;
        }

        for (int i = 0; i < legs.Length; i++)
        {
            SurfaceFoot foot = surfaceFeet[i];
            foot.start = legs[i].solvedFoot;
            Vector3 finalHome = transferRoot + transferRotation * legs[i].home;
            Vector3 finalHip = transferRoot + transferRotation * transform.InverseTransformPoint(legs[i].femur.position);
            foot.hasGoal = FindFootPlacement(legs[i], finalHome, finalHip, transferSurface.normal, true, out foot.goal);
        }
        if (airborneTransfer)
        {
            phase = MotionPhase.Ground;
            phaseTime = 0f;
            verticalSpeed = 0f;
        }
        surfaceState = SurfaceState.Transfer;
        surfaceTime = 0f;
    }

    private void UpdateTransfer(float dt)
    {
        Collider destination = transferSurface.collider;
        if (destination == null || !destination.enabled || !destination.gameObject.activeInHierarchy)
        {
            BeginSurfaceFall(transferSurface.normal * .35f);
            return;
        }

        surfaceTime += dt;
        float t = Mathf.Clamp01(surfaceTime / (transferDuration * (airborneTransfer ? airborneTransferTimeScale : 1f)));
        Quaternion rotation = Quaternion.Slerp(transferFromRotation, transferRotation, Ease(t));
        Vector3 up = rotation * Vector3.up;
        Vector3 center = Vector3.Lerp(transferFromCenter, transferToCenter, Ease(t))
            + up * (.16f * Mathf.Sin(t * Mathf.PI));
        Vector3 goal = center - rotation * controller.center;
        transform.rotation = rotation;
        controller.Move(goal - transform.position);
        SetBodyPose(0f, Vector3.zero);

        for (int i = 0; i < legs.Length; i++)
        {
            SurfaceFoot foot = surfaceFeet[i];
            Leg leg = legs[i];
            float begin = foot.first ? .65f : foot.order < 4 ? .13f : .37f;
            float end = foot.first ? 1f : foot.order < 4 ? .59f : .88f;
            float step = Mathf.InverseLerp(begin, end, t);
            Vector3 desired = !foot.hasGoal ? Vector3.Lerp(foot.start, transform.TransformPoint(leg.home), Ease(t))
                : SurfaceStep(foot.start, foot.goal, step, outsideEdge && !foot.first);
            SolveLeg(leg, desired);
            if (t >= 1f)
            {
                leg.plant = leg.solvedFoot;
                foot.hold = transferSurface;
            }
        }
        if (t < 1f)
            return;

        wallSwing = -1;
        surfaceTime = 0f;
        if (Vector3.Dot(transferSurface.normal, Vector3.up) > .94f)
        {
            gripSurface = default;
            groundSupport = transferSurface;
            surfaceState = SurfaceState.Floor;
            verticalSpeed = -1.5f;
            forceGaitStep = true;
        }
        else
        {
            gripSurface = transferSurface;
            surfaceState = SurfaceState.Crawl;
        }

        if (airborneTransfer && jumpFromWall)
            BeginLanding(surfaceState == SurfaceState.Crawl);
    }

    private Vector3 SurfaceStep(Vector3 from, Vector3 to, float t, bool wrap)
    {
        if (t <= 0f) return from;
        if (t >= 1f) return to;
        Vector3 n = transferSurface.normal;
        if (!wrap)
        {
            Vector3 lift = sourceUp + n;
            if (lift.sqrMagnitude < .01f)
                lift = n;
            return Vector3.Lerp(from, to, Ease(t)) + lift.normalized * (.14f * Mathf.Sin(t * Mathf.PI));
        }

        Vector3 middle = (from + to) * .5f;
        float a = Vector3.Dot(from - middle, sourceUp);
        float b = Vector3.Dot(to - middle, n);
        float d = Vector3.Dot(sourceUp, n);
        float denom = Mathf.Max(.08f, 1f - d * d);
        Vector3 edge = middle + sourceUp * ((a - b * d) / denom) + n * ((b - a * d) / denom);
        Vector3 above = edge + sourceUp * .18f;
        Vector3 outward = edge + n * .18f;
        if (t < .40f)
            return Vector3.Lerp(from, above, Ease(t / .40f));
        if (t < .60f)
            return Vector3.Lerp(above, outward, Ease((t - .40f) / .20f));
        return Vector3.Lerp(outward, to, Ease((t - .60f) / .40f));
    }

    private void UpdateClimb(Vector3 wish, Vector3 turnDirection, float dt)
    {
        Vector3 normal = gripSurface.normal;
        int supportingTripods = 0;
        for (int i = 0; i < legs.Length; i++)
        {
            Leg leg = legs[i];
            SurfaceFoot foot = surfaceFeet[i];
            int group = 1 << leg.tripod;
            bool reaching = leg.tripod == wallSwing && foot.hasGoal;
            if (!reaching && (supportingTripods & group) == 0 &&
                ReadClimbFoot(foot, leg.plant, normal, out _, out Vector3 point) &&
                (leg.solvedFoot - point).sqrMagnitude < .20f * .20f)
                supportingTripods |= group;
        }
        if (supportingTripods == 0)
        {
            BeginSurfaceFall(climbVelocity + normal * .35f);
            return;
        }

        Vector3 tangent = Vector3.ProjectOnPlane(wish, normal);
        Vector3 steer = Vector3.ProjectOnPlane(turnDirection, normal);
        if (jumpBuffer > 0f)
        {
            BeginWindup(tangent, steer);
            return;
        }

        float targetSpeed = climbSpeed;
        if (steer.sqrMagnitude > .001f)
            targetSpeed *= TurnToward(steer, normal, dt, out _);
        else if (tangent.sqrMagnitude > .001f)
            climbVelocity = Vector3.Project(climbVelocity, tangent);

        if (tangent.sqrMagnitude > .01f && TryBeginSurfaceTransfer(tangent.normalized))
            return;

        climbVelocity = Vector3.MoveTowards(climbVelocity, tangent * targetSpeed, acceleration * dt);
        if (TryProbeFoot(transform.position, normal, true, .55f, .68f, out Vector3 surfacePoint))
        {
            float correction = Vector3.Dot(surfacePoint - gripSurface.point, normal) - FootClearance;
            gripSurface.point += normal * Mathf.Clamp(correction, -2.3f * dt, 2.3f * dt);
        }
        float gap = Vector3.Dot(transform.position - gripSurface.point, normal) - SurfaceClearance;
        float adhesion = Mathf.Clamp(-gap * 14f, -3.4f, 3.4f);
        controller.Move((climbVelocity + normal * adhesion) * dt);
        UpdateClimbGait(normal, supportingTripods, dt);
    }

    private bool HasWallContact(Vector3 normal)
    {
        for (int i = 0; i < legs.Length; i++)
            if (ReadClimbFoot(surfaceFeet[i], legs[i].solvedFoot, normal, out _, out Vector3 point) &&
                (legs[i].solvedFoot - point).sqrMagnitude < .18f * .18f)
                return true;
        return false;
    }

    private void BeginSurfaceFall(Vector3 velocity)
    {
        jumpBuffer = 0f;
        fallVelocity = velocity;
        jumpFromWall = false;
        wallHop = false;
        phase = MotionPhase.Ground;
        gripSurface = default;
        surfaceState = SurfaceState.Falling;
    }

    private void UpdateClimbGait(Vector3 normal, int supportingTripods, float dt)
    {
        bool moving = climbVelocity.sqrMagnitude > .01f;
        if (moving)
            wallRestSteps = 2;

        if (wallSwing < 0 && wallRestSteps > 0)
        {
            if (!moving)
                wallRestSteps--;

            if (!TryStartWallStep(nextWallTripod, supportingTripods, normal))
                TryStartWallStep(1 - nextWallTripod, supportingTripods, normal);
        }

        cornerRetryTime -= dt;
        if (!moving && wallSwing < 0 && cornerRetryTime <= 0f)
        {
            cornerRetryTime = .18f;
            TryRecoverHangingFoot(normal);
        }

        wallStepTime += dt;
        float phase = Mathf.Clamp01(wallStepTime / .18f);
        for (int i = 0; i < legs.Length; i++)
        {
            Leg leg = legs[i];
            SurfaceFoot foot = surfaceFeet[i];
            bool reaching = leg.tripod == wallSwing && foot.hasGoal;
            Vector3 target = leg.plant;
            if (reaching)
            {
                target = ClimbFootSwing(foot, phase);
            }
            else if (ReadClimbFoot(foot, leg.plant, normal, out Surface face, out Vector3 contact))
            {
                target = leg.plant = contact;
                foot.hold = face;
            }

            SolveLeg(leg, target);
            if (reaching && phase >= 1f)
            {
                foot.hold = foot.placement;
                leg.plant = foot.goal;
                if (ReadClimbFoot(foot, leg.solvedFoot, normal, out Surface reached, out Vector3 actual) &&
                    (actual - leg.solvedFoot).sqrMagnitude < .08f * .08f)
                {
                    foot.hold = reached;
                    leg.plant = actual;
                }
            }
        }
        if (phase >= 1f)
            wallSwing = -1;
    }

    private bool TryStartWallStep(int group, int supportingTripods, Vector3 normal)
    {
        if ((supportingTripods & (1 << (1 - group))) == 0)
            return false;

        bool needed = false;
        for (int i = 0; i < legs.Length; i++)
        {
            Leg leg = legs[i];
            if (leg.tripod != group)
                continue;

            Vector3 drift = Vector3.ProjectOnPlane(leg.plant - transform.TransformPoint(leg.home), normal);
            if (drift.sqrMagnitude > .14f * .14f || !ReadClimbFoot(surfaceFeet[i], leg.plant, normal, out _, out _))
            {
                needed = true;
                break;
            }
        }
        if (!needed)
            return false;

        Vector3 lead = Vector3.ClampMagnitude(climbVelocity * .18f, .36f);
        bool any = false;
        for (int i = 0; i < legs.Length; i++)
        {
            surfaceFeet[i].hasGoal = false;
            if (legs[i].tripod == group && PlanWallStep(i, lead, normal))
                any = true;
        }
        if (!any)
            return false;

        nextWallTripod = 1 - group;
        wallSwing = group;
        wallStepTime = 0f;
        return true;
    }

    private void UpdateSurfaceFall(float dt)
    {
        RotateTowardGround(dt);
        Vector3 motion = MoveAirborne(ref fallVelocity, Physics.gravity, dt, out CollisionFlags hits);
        foreach (Leg leg in legs)
            SolveLeg(leg, transform.TransformPoint(leg.home));

        if ((hits & CollisionFlags.Below) == 0 || fallVelocity.y > 0f)
            return;

        RotateTowardGround(180f / turnSpeed);
        surfaceState = SurfaceState.Floor;
        ResetGaitForSurface();
        BeginLanding(false, motion);
    }

    private bool FindInside(Vector3 heading, Vector3 up, float distance, out Surface surface)
    {
        for (int i = 0; i < 2; i++)
        {
            Vector3 origin = transform.position + up * (i == 0 ? .34f : .68f);
            if (SurfaceRay(origin, heading, distance, -heading, .55f, out surface)
                && Mathf.Abs(Vector3.Dot(surface.normal, up)) < .76f)
                return true;
        }
        surface = default;
        return false;
    }

    private bool FindWalkableExit(Vector3 heading, Vector3 up, out Surface surface)
    {
        surface = default;
        if (up.y < .50f || up.y >= .94f || heading.y > -.20f)
            return false;

        Vector3 ahead = transform.position + heading * .78f;
        return SurfaceRay(ahead + Vector3.up * .34f, Vector3.down, .82f, Vector3.up, .94f, out surface)
            && Mathf.Abs(surface.point.y - transform.position.y) <= .60f;
    }

    private bool FindOutside(Vector3 heading, Vector3 up, out Surface surface)
    {
        Vector3 ahead = transform.position + heading * .92f;
        if (SurfaceRay(ahead + up * .27f, -up, .54f, up, .86f, out _))
        {
            surface = default;
            return false;
        }
        Vector3 over = transform.position + heading * 1.21f - up * .36f;
        if (SurfaceRay(over, -heading, 1.17f, heading, .68f, out surface))
        {
            float edgeDistance = Vector3.Dot(surface.point - transform.position, heading);
            return Mathf.Abs(Vector3.Dot(up, surface.normal)) < .76f && edgeDistance > .04f && edgeDistance <= .94f;
        }
        return false;
    }

    private static Vector3 ProjectToSurface(Vector3 point, Surface surface)
        => point + surface.normal * (SurfaceClearance - Vector3.Dot(point - surface.point, surface.normal));

    private bool SurfaceRay(Vector3 origin, Vector3 direction, float length, Vector3 normal, float agreement,
        out Surface surface, bool allowDynamic = false)
    {
        int count = Physics.RaycastNonAlloc(origin, direction, surfaceHits, length, groundLayers, QueryTriggerInteraction.Ignore);
        float nearest = float.PositiveInfinity;
        surface = default;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = surfaceHits[i];
            if (hit.distance >= nearest || Vector3.Dot(hit.normal, normal) < agreement ||
                !IsExternalSurface(hit.collider, allowDynamic))
                continue;
            nearest = hit.distance;
            surface = new Surface { collider = hit.collider, point = hit.point, normal = hit.normal };
        }

        if (surface.collider == null)
            return false;

        Rigidbody body = surface.collider.attachedRigidbody;
        if (body != null)
        {
            Transform frame = body.transform;
            surface.bodyPosition = frame.position;
            surface.bodyRotation = frame.rotation;
        }
        return true;
    }

    private bool IsExternalSurface(Collider shape, bool allowDynamic)
    {
        if (shape == null || shape.transform.IsChildOf(transform) ||
            (contactPhysics != null && contactPhysics.Owns(shape)) ||
            (grabber != null && grabber.OwnsHeldShape(shape)))
            return false;

        Rigidbody body = shape.attachedRigidbody;
        return allowDynamic || body == null || body.isKinematic || (contactPhysics != null && contactPhysics.IsHeavy(body));
    }
}
