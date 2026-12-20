using System;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class MechanicalSpiderLocomotion
{
    private sealed class LimbClearanceProfile
    {
        internal Transform part;
        internal Vector3[] vertices;
        internal Bounds localBounds;
        internal Collider proxy;
        internal Vector3 proxyOffset;
        internal Quaternion proxyRotation;
    }

    private struct ClearanceObstacle
    {
        public Collider collider;
        public Bounds bounds;
        public Matrix4x4 inverse;
        public Quaternion rotation;
        public Vector3 center, halfSize, scale;
        public bool box, floor;
    }

    private struct ClearanceContact
    {
        public Vector3 normal;
        public float depth;

        public void Add(Vector3 direction, float distance)
        {
            if (distance <= depth)
                return;

            normal = direction;
            depth = distance;
        }
    }

    private const float PoseClearance = .015f;
    private const float PoseTolerance = .002f;
    private static readonly float[] KneeAvoidanceAngles = { 9f, -9f, 20f, -20f, 36f, -36f, 60f, -60f, 95f, -95f, 145f, -145f, 180f };
    private readonly Collider[] clearanceOverlaps = new Collider[48];
    private readonly ClearanceObstacle[] clearanceObstacles = new ClearanceObstacle[48];
    private readonly Dictionary<Transform, LimbClearanceProfile> clearanceByPart = new();
    private readonly List<LimbClearanceProfile> bodyClearance = new();
    private int obstacleCount, poseClearanceStep;
    private float poseClearanceDt;
    private bool clearanceInitialized;

    private void RefreshPoseClearance(float dt)
    {
        poseClearanceStep++;
        poseClearanceDt = dt;
        if (!clearanceInitialized)
        {
            clearanceInitialized = true;
            foreach (MeshFilter filter in GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh mesh = filter.sharedMesh;
                if (mesh == null)
                    continue;

                var profile = new LimbClearanceProfile
                {
                    part = filter.transform, localBounds = mesh.bounds,
                    vertices = mesh.isReadable ? SolidVertices(mesh) : BoundsCorners(mesh.bounds)
                };
                if (contactPhysics != null)
                    contactPhysics.TryGetPoseProxy(profile.part, out profile.proxy, out profile.proxyOffset, out profile.proxyRotation);
                clearanceByPart.Add(profile.part, profile);
                if (!profile.part.name.StartsWith("Leg_", StringComparison.Ordinal) &&
                    !profile.part.name.StartsWith("Tool_", StringComparison.Ordinal))
                    bodyClearance.Add(profile);
            }
        }

        obstacleCount = 0;
        int count = Physics.OverlapSphereNonAlloc(transform.TransformPoint(controller.center), 3.9f,
            clearanceOverlaps, groundLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
        {
            Collider collider = clearanceOverlaps[i];
            if (!IsExternalSurface(collider, false))
                continue;

            Bounds bounds = collider.bounds;
            bool floor = collider is MeshCollider && bounds.size.y < .002f && bounds.size.x > .1f && bounds.size.z > .1f;
            var obstacle = new ClearanceObstacle { collider = collider, bounds = bounds, floor = floor };
            if (collider is BoxCollider box)
            {
                Transform frame = box.transform;
                Vector3 scale = frame.lossyScale;
                obstacle.box = true;
                obstacle.inverse = frame.worldToLocalMatrix;
                obstacle.rotation = frame.rotation;
                obstacle.center = box.center;
                obstacle.halfSize = box.size * .5f;
                obstacle.scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            }
            clearanceObstacles[obstacleCount++] = obstacle;
        }
    }

    private static Vector3[] SolidVertices(Mesh mesh)
    {
        var unique = new HashSet<Vector3>(mesh.vertices);
        var vertices = new Vector3[unique.Count];
        unique.CopyTo(vertices);
        return vertices;
    }

    private static Vector3[] BoundsCorners(Bounds bounds)
    {
        var corners = new Vector3[8];
        for (int i = 0; i < corners.Length; i++)
            corners[i] = new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x,
                (i & 2) == 0 ? bounds.min.y : bounds.max.y,
                (i & 4) == 0 ? bounds.min.z : bounds.max.z);
        return corners;
    }

    private static Bounds WorldBounds(Matrix4x4 matrix, Bounds local)
    {
        Vector3 x = matrix.MultiplyVector(Vector3.right * local.extents.x);
        Vector3 y = matrix.MultiplyVector(Vector3.up * local.extents.y);
        Vector3 z = matrix.MultiplyVector(Vector3.forward * local.extents.z);
        Vector3 extents = new Vector3(Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
            Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
            Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
        return new Bounds(matrix.MultiplyPoint3x4(local.center), extents * 2f);
    }

    private void CheckPartClearance(Transform part, ref ClearanceContact result)
    {
        if (!clearanceByPart.TryGetValue(part, out LimbClearanceProfile profile))
            return;

        Matrix4x4 pose = part.localToWorldMatrix;
        Bounds renderBounds = WorldBounds(pose, profile.localBounds);
        renderBounds.Expand(PoseClearance * 2f);
        for (int i = 0; i < obstacleCount; i++)
        {
            ClearanceObstacle obstacle = clearanceObstacles[i];
            if (obstacle.floor)
            {
                Bounds floor = obstacle.bounds;
                if (renderBounds.min.y > floor.max.y || renderBounds.max.x < floor.min.x || renderBounds.min.x > floor.max.x ||
                    renderBounds.max.z < floor.min.z || renderBounds.min.z > floor.max.z)
                    continue;

                if (renderBounds.min.x >= floor.min.x && renderBounds.max.x <= floor.max.x &&
                    renderBounds.min.z >= floor.min.z && renderBounds.max.z <= floor.max.z)
                {
                    float lowest = float.PositiveInfinity;
                    foreach (Vector3 vertex in profile.vertices)
                        lowest = Mathf.Min(lowest, pose.m10 * vertex.x + pose.m11 * vertex.y + pose.m12 * vertex.z + pose.m13);
                    result.Add(Vector3.up, floor.max.y + PoseClearance - lowest);
                }
                else
                {
                    foreach (Vector3 vertex in profile.vertices)
                    {
                        Vector3 point = pose.MultiplyPoint3x4(vertex);
                        if (point.x >= floor.min.x && point.x <= floor.max.x && point.z >= floor.min.z && point.z <= floor.max.z)
                            result.Add(Vector3.up, floor.max.y + PoseClearance - point.y);
                    }
                }
            }
            else if (renderBounds.Intersects(obstacle.bounds))
            {
                if (obstacle.box)
                {
                    Matrix4x4 local = obstacle.inverse * pose;
                    foreach (Vector3 vertex in profile.vertices)
                        CheckBoxSample(obstacle, local.MultiplyPoint3x4(vertex) - obstacle.center, ref result);
                }
                else if (profile.proxy != null && Physics.ComputePenetration(profile.proxy,
                    pose.MultiplyPoint3x4(profile.proxyOffset), part.rotation * profile.proxyRotation, obstacle.collider,
                    obstacle.collider.transform.position, obstacle.collider.transform.rotation, out Vector3 normal, out float depth))
                {
                    result.Add(normal, depth + PoseClearance);
                }
            }
        }
    }

    private static void CheckBoxSample(ClearanceObstacle box, Vector3 point, ref ClearanceContact result)
    {
        Vector3 gap = Vector3.Scale(box.halfSize - new Vector3(Mathf.Abs(point.x), Mathf.Abs(point.y), Mathf.Abs(point.z)), box.scale);
        float shallow = Mathf.Min(gap.x, Mathf.Min(gap.y, gap.z));
        if (shallow + PoseClearance <= result.depth)
            return;

        Vector3 axis = shallow == gap.x ? Vector3.right * Mathf.Sign(point.x) :
            shallow == gap.y ? Vector3.up * Mathf.Sign(point.y) : Vector3.forward * Mathf.Sign(point.z);
        result.Add(box.rotation * axis, shallow + PoseClearance);
    }

    private void ResolveBodyClearance()
    {
        for (int i = 0; i < 5; i++)
        {
            ClearanceContact contact = default;
            foreach (LimbClearanceProfile part in bodyClearance)
                CheckPartClearance(part.part, ref contact);

            // At a tight corner a hip can run out of room even with the knee
            // folded. Ease the whole rig out of the obstacle in that case.
            if (contact.depth <= PoseTolerance)
                foreach (Leg leg in legs)
                {
                    ClearanceContact limb = LegClearance(leg);
                    contact.Add(limb.normal, limb.depth);
                }

            if (contact.depth <= PoseTolerance)
                break;

            Vector3 start = transform.position;
            controller.Move(contact.normal * (contact.depth + PoseTolerance));
            if ((transform.position - start).sqrMagnitude < .000001f)
                break;

            foreach (Leg leg in legs)
                SolveLeg(leg, leg.requestedFoot);
        }
    }

    private ClearanceContact LegClearance(Leg leg)
    {
        ClearanceContact contact = default;
        CheckPartClearance(leg.coxa, ref contact);
        CheckPartClearance(leg.femur, ref contact);
        CheckPartClearance(leg.tibia, ref contact);
        return contact;
    }

    private bool IsPlantedFootBlocked(Vector3 point)
    {
        ClearanceContact contact = default;
        for (int i = 0; i < obstacleCount; i++)
        {
            ClearanceObstacle obstacle = clearanceObstacles[i];
            if (obstacle.floor)
            {
                Bounds floor = obstacle.bounds;
                if (point.x >= floor.min.x && point.x <= floor.max.x && point.z >= floor.min.z &&
                    point.z <= floor.max.z && point.y < floor.max.y + .006f)
                    return true;
            }
            else if (obstacle.box)
            {
                CheckBoxSample(obstacle, obstacle.inverse.MultiplyPoint3x4(point) - obstacle.center, ref contact);
            }
        }
        return contact.depth > .009f;
    }

    private Vector3 StopToeAtSurface(Leg leg, Vector3 desired)
    {
        if (obstacleCount == 0)
            return desired;

        for (int pass = 0; pass < 2; pass++)
        {
            ClearanceContact contact = default;
            for (int i = 0; i < obstacleCount; i++)
            {
                ClearanceObstacle obstacle = clearanceObstacles[i];
                if (obstacle.box)
                    CheckBoxSample(obstacle, obstacle.inverse.MultiplyPoint3x4(desired) - obstacle.center, ref contact);
            }
            if (contact.depth <= PoseTolerance)
                break;

            desired += contact.normal * (contact.depth + .012f);
        }

        Vector3 travel = desired - leg.solvedFoot;
        float distance = travel.magnitude;
        if (distance <= .025f || !SurfaceRay(leg.solvedFoot, travel / distance, distance,
            -travel / distance, .23f, out Surface hit))
            return desired;

        Vector3 stop = hit.point + hit.normal * (PoseClearance + .010f);
        Vector3 slide = Vector3.ProjectOnPlane(desired - stop, hit.normal);
        distance = slide.magnitude;
        if (distance > .025f && SurfaceRay(stop, slide / distance, distance,
            -slide / distance, .23f, out Surface edge))
            return edge.point + edge.normal * (PoseClearance + .010f);
        return stop + slide;
    }

    private void SolveLeg(Leg leg, Vector3 foot)
    {
        // Body clearance can solve the same joint several times in one tick.
        // Only the first pass is allowed to relax the previous correction.
        float dt = leg.clearanceStep == poseClearanceStep ? 0f : poseClearanceDt;
        leg.clearanceStep = poseClearanceStep;
        leg.poleRelaxation = dt * 150f;
        Vector3 follow = Vector3.ClampMagnitude(foot - leg.requestedFoot, dt * 13f);
        leg.requestedFoot = foot;

        Vector3 nominal = StopToeAtSurface(leg, foot);
        bool hadPose = leg.hasClearancePose;
        bool carryPose = hadPose && (leg.clearanceLimited || (nominal - foot).sqrMagnitude > .035f * .035f);
        Vector3 previousFoot = leg.clearanceFoot;
        float previousBend = leg.clearanceBend;
        Vector3 carriedFoot = carryPose ? StopToeAtSurface(leg, previousFoot + follow) : nominal;
        Vector3 target = Vector3.MoveTowards(carriedFoot, nominal, dt * 2.6f);
        float bend = Mathf.DeltaAngle(0f, Mathf.MoveTowardsAngle(previousBend, 0f, dt * 105f));

        SolveLegPose(leg, target, bend);
        ClearanceContact best = LegClearance(leg);
        if (best.depth <= PoseTolerance)
        {
            RememberLegClearance(leg, target, bend, foot);
            return;
        }

        Vector3 bestFoot = target;
        float bestBend = bend;

        // A failed release keeps the established bend when it still fits.
        // This avoids choosing a different knee solution at a stationary corner.
        if (hadPose)
        {
            // Try the same target without changing the established twist.
            leg.poleRelaxation = 0f;
            SolveLegPose(leg, bestFoot, bestBend);
            best = LegClearance(leg);
            if (best.depth > PoseTolerance)
                TryLegPose(leg, carriedFoot, previousBend, ref bestFoot, ref bestBend, ref best);
            if (best.depth > PoseTolerance)
                TryLegPose(leg, previousFoot, previousBend, ref bestFoot, ref bestBend, ref best);
        }

        for (int pass = 0; pass < 3 && best.depth > PoseTolerance; pass++)
        {
            Vector3 pushed = bestFoot + best.normal * (best.depth + .018f);
            TryLegPose(leg, pushed, bestBend, ref bestFoot, ref bestBend, ref best);
        }

        float searchAround = bestBend;
        foreach (float offset in KneeAvoidanceAngles)
        {
            if (best.depth <= PoseTolerance)
                break;
            float alternate = Mathf.DeltaAngle(0f, searchAround + offset);
            TryLegPose(leg, bestFoot, alternate, ref bestFoot, ref bestBend, ref best);
        }

        if (best.depth > PoseTolerance)
        {
            Vector3 diagonallyClear = Vector3.Lerp(bestFoot, leg.femur.position, .10f)
                + best.normal * (best.depth + .04f) + Vector3.up * .08f;
            TryLegPose(leg, diagonallyClear, bestBend, ref bestFoot, ref bestBend, ref best);
        }

        for (int i = 0; i < 4 && best.depth > PoseTolerance; i++)
        {
            Vector3 inward = Vector3.Lerp(bestFoot, leg.femur.position, .24f);
            Vector3 tucked = inward + best.normal * (best.depth + .035f);
            TryLegPose(leg, tucked, bestBend, ref bestFoot, ref bestBend, ref best);
            TryLegPose(leg, tucked, -bestBend, ref bestFoot, ref bestBend, ref best);
        }

        SolveLegPose(leg, bestFoot, bestBend);
        RememberLegClearance(leg, bestFoot, bestBend, foot);
    }

    private void RememberLegClearance(Leg leg, Vector3 target, float bend, Vector3 requested)
    {
        Quaternion actorInverse = Quaternion.Inverse(transform.rotation);
        leg.previousPole = actorInverse * leg.solvedPole;
        leg.previousAim = actorInverse * leg.solvedAim;
        leg.previousFemur = actorInverse * leg.femur.rotation;
        leg.previousTibia = actorInverse * leg.tibia.rotation;
        leg.swivel = leg.solvedSwivel;
        leg.clearanceFoot = target;
        leg.clearanceBend = bend;
        leg.hasClearancePose = true;
        leg.clearanceLimited = Mathf.Abs(bend) > .1f || (target - requested).sqrMagnitude > .0025f * .0025f;
    }

    private void TryLegPose(Leg leg, Vector3 target, float bend, ref Vector3 bestFoot, ref float bestBend, ref ClearanceContact best)
    {
        SolveLegPose(leg, target, bend);
        ClearanceContact contact = LegClearance(leg);
        if (contact.depth >= best.depth)
            return;

        best = contact;
        bestFoot = target;
        bestBend = bend;
    }

    private static readonly float[] ClawElbowAngles = { -50f, 50f, -100f, 100f, -150f, 150f, 0f };

    private ClearanceContact CheckToolClearance(ToolFold tool)
    {
        ClearanceContact hit = default;
        CheckPartClearance(tool.a, ref hit);
        CheckPartClearance(tool.b, ref hit);
        if (HasBlade(tool))
        {
            CheckPartClearance(blade.Housing, ref hit);
            CheckPartClearance(blade.MainBlade, ref hit);
            CheckPartClearance(blade.FoldingTip, ref hit);
        }
        else
        {
            CheckPartClearance(tool.c, ref hit);
            if (tool.side < 0f && grabber != null && grabber.isActiveAndEnabled)
            {
                CheckPartClearance(grabber.LeftJaw, ref hit);
                CheckPartClearance(grabber.RightJaw, ref hit);
            }
        }
        if (tool.extension != null && (tool.c.localPosition - tool.wristRest).sqrMagnitude > .0001f)
            CheckPartClearance(tool.extension, ref hit);
        return hit;
    }

    private void ResolveToolClearance()
    {
        foreach (ToolFold tool in foldingTools)
        {
            if (tool == null)
                continue;

            if (obstacleCount > 0)
                FitToolClearance(tool);
            SettleToolPose(tool);
            if (tool.extension != null && contactPhysics != null)
                contactPhysics.SetLinkExtension(tool.b, tool.c.localPosition - tool.wristRest);
        }
    }

    private void FitToolClearance(ToolFold tool)
    {
        ClearanceContact hit = CheckToolClearance(tool);
        if (hit.depth <= PoseTolerance)
            return;

        if (IsClawReaching(tool) || IsBladeStriking(tool))
        {
            float bestSwivel = tool.reachSwivel;
            foreach (float angle in ClawElbowAngles)
            {
                if (angle == tool.reachSwivel)
                    continue;

                tool.reachSwivel = angle;
                ApplyToolPose(tool, tool.amount, tool.bias);
                ClearanceContact pose = CheckToolClearance(tool);
                if (pose.depth < hit.depth)
                {
                    bestSwivel = angle;
                    hit = pose;
                    if (hit.depth <= PoseTolerance)
                        break;
                }
            }

            tool.reachSwivel = bestSwivel;
            ApplyToolPose(tool, tool.amount, tool.bias);
            if (hit.depth <= PoseTolerance)
                return;
        }

        float bestAmount = tool.amount;
        Vector3 bestBias = tool.bias;
        ApplyToolPose(tool, tool.previousAmount, tool.previousBias);
        ClearanceContact previous = CheckToolClearance(tool);
        if (previous.depth < hit.depth)
        {
            hit = previous;
            bestAmount = tool.previousAmount;
            bestBias = tool.previousBias;
        }

        for (float amount = Mathf.Min(1f, bestAmount + .12f); hit.depth > PoseTolerance;
            amount = Mathf.Min(1f, amount + .12f))
        {
            ApplyToolPose(tool, amount, bestBias);
            ClearanceContact posed = CheckToolClearance(tool);
            if (posed.depth < hit.depth)
            {
                hit = posed;
                bestAmount = amount;
            }
            if (amount >= 1f)
                break;
        }

        if (hit.depth > PoseTolerance)
        {
            Vector3 bias = bestBias + hit.normal * 1.2f;
            ApplyToolPose(tool, 1f, bias);
            ClearanceContact posed = CheckToolClearance(tool);
            if (posed.depth < hit.depth)
            {
                bestAmount = 1f;
                bestBias = bias;
            }
        }

        tool.amount = bestAmount;
        tool.bias = bestBias;
        ApplyToolPose(tool, bestAmount, bestBias);
    }

    private void SettleToolPose(ToolFold tool)
    {
        Quaternion idealA = tool.a.localRotation;
        Quaternion idealB = tool.b.localRotation;
        Quaternion idealC = tool.c.localRotation;
        Vector3 idealWrist = tool.c.localPosition;
        if (tool.hasSettledPose)
        {
            float turnRate = IsBladeStriking(tool) ? 1200f : IsClawReaching(tool) ? 950f : 420f;
            float travel = poseClearanceDt * turnRate;
            tool.a.localRotation = Quaternion.RotateTowards(tool.settledA, idealA, travel);
            tool.b.localRotation = Quaternion.RotateTowards(tool.settledB, idealB, travel);
            tool.c.localRotation = Quaternion.RotateTowards(tool.settledC, idealC, travel);
            tool.c.localPosition = Vector3.MoveTowards(tool.settledWrist, idealWrist, poseClearanceDt * 6f);
            UpdateClawExtensionMesh(tool);
            if (obstacleCount > 0 && CheckToolClearance(tool).depth > PoseTolerance)
            {
                tool.a.localRotation = idealA;
                tool.b.localRotation = idealB;
                tool.c.localRotation = idealC;
                tool.c.localPosition = idealWrist;
                UpdateClawExtensionMesh(tool);
            }
        }

        tool.settledA = tool.a.localRotation;
        tool.settledB = tool.b.localRotation;
        tool.settledC = tool.c.localRotation;
        tool.settledWrist = tool.c.localPosition;
        tool.hasSettledPose = true;
    }
}
