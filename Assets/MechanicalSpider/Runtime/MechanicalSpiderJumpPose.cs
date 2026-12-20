using UnityEngine;

public sealed partial class MechanicalSpiderLocomotion
{
    private const float LandingLeadTime = .50f;
    private const float KickExtensionTime = .095f;
    private const float KickHoldTime = .025f;
    private const float TuckTime = .31f;

    private Vector3 predictedLandingRoot;
    private Quaternion predictedLandingRotation;
    private bool hasPredictedLanding;

    private float PrepareForLanding(float dt)
    {
        float remaining;
        if (wallHop)
        {
            remaining = Mathf.Max(0f, flightDuration - phaseTime);
        }
        else if (TryPredictFloorLanding(out remaining))
        {
            hasPredictedLanding = true;
        }
        else
        {
            remaining = LandingLeadTime;
        }

        float anticipate = Ease(1f - remaining / LandingLeadTime);
        // Give the initial push room to read when a landing is very close.
        anticipate *= Ease(phaseTime / .075f);
        return Mathf.MoveTowards(airFootReach, anticipate, 10f * dt);
    }

    private bool TryPredictFloorLanding(out float remaining)
    {
        remaining = LandingLeadTime;
        const int segments = 5;
        const float interval = LandingLeadTime / segments;
        Vector3 center = transform.TransformPoint(controller.center);
        float radius = Mathf.Max(.05f, controller.radius - controller.skinWidth * .5f);
        Vector3 soleSphere = center - Vector3.up * (controller.height * .5f - radius);
        Vector3 start = soleSphere;
        Vector3 gravity = Physics.gravity;
        float normalY = WalkableNormalY;

        // Follow the bottom of the controller along the ballistic path. A ray
        // directly below the spider would miss raised or forward landings.
        for (int segment = 1; segment <= segments; segment++)
        {
            float t = segment * interval;
            Vector3 end = soleSphere + jumpVelocity * t + gravity * (.5f * t * t);
            Vector3 travel = end - start;
            float length = travel.magnitude;
            if (travel.y < 0f && length > .001f)
            {
                int count = Physics.SphereCastNonAlloc(start, radius, travel / length, surfaceHits, length,
                    groundLayers, QueryTriggerInteraction.Ignore);
                float nearest = float.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    RaycastHit hit = surfaceHits[i];
                    if (hit.distance < nearest && hit.normal.y >= normalY && IsExternalSurface(hit.collider, true))
                        nearest = hit.distance;
                }

                if (nearest < float.PositiveInfinity)
                {
                    remaining = t - interval + interval * (nearest / length);
                    predictedLandingRotation = jumpFromWall ? GroundLandingRotation() : transform.rotation;
                    Vector3 impactCenter = center + jumpVelocity * remaining + gravity * (.5f * remaining * remaining);
                    predictedLandingRoot = impactCenter - predictedLandingRotation * controller.center;
                    return true;
                }
            }
            start = end;
        }
        return false;
    }

    private void PoseInFlight(float prepare)
    {
        float extensionTime = Mathf.Min(KickExtensionTime, flightDuration * .22f);
        float tuckStart = extensionTime + KickHoldTime;
        float tuckEnd = Mathf.Max(tuckStart + .055f, Mathf.Min(TuckTime, flightDuration * .56f));
        float extension = Ease(phaseTime / extensionTime);
        float tuck = Ease((phaseTime - tuckStart) / (tuckEnd - tuckStart));
        float accent = extension * (1f - tuck) * (1f - prepare);

        SetBodyPose(Mathf.Lerp(-windupDepth, 0f, extension) + accent * .085f,
            jumpDirection * Mathf.Lerp(Mathf.Lerp(9f, -8f, extension), 8f, prepare));

        Vector3 direction = transform.InverseTransformDirection(jumpDirection);
        foreach (Leg leg in legs)
        {
            Vector3 start = transform.TransformPoint(leg.jumpStart);
            Vector3 pushed = tuck >= 1f ? start : KickFootTarget(leg);
            float trailing = Mathf.Lerp(.32f, .62f,
                Mathf.InverseLerp(.95f, -1.05f, Vector3.Dot(leg.home, direction)));
            Vector3 tucked = transform.TransformPoint(CrouchedFoot(leg, .77f, -trailing) + Vector3.up * .40f);
            Vector3 airborne = Vector3.Lerp(Vector3.Lerp(start, pushed, extension), tucked, tuck);
            SolveLeg(leg, prepare > 0f ? Vector3.Lerp(airborne, ExpectedLandingFoot(leg), prepare) : airborne);
        }
    }

    private Vector3 KickFootTarget(Leg leg)
    {
        Vector3 hip = leg.femur.position;
        Vector3 outward = Vector3.ProjectOnPlane(transform.TransformPoint(leg.home) - hip, jumpUp).normalized;
        Vector3 pushDirection = (-jumpUp + outward * .32f - jumpDirection * .74f).normalized;
        Vector3 tip = hip + pushDirection * ((leg.femurLength + leg.tibiaLength) * .975f);
        if (TryProbeFoot(tip, jumpUp, jumpFromWall, .82f, .13f, out Vector3 support))
        {
            // A straight shin turns the sole sideways. Leave room for the
            // thickness of that mesh while the body is still clearing the floor.
            float clearance = Vector3.Dot(support - tip, jumpUp) + .065f;
            tip += jumpUp * Mathf.Max(0f, clearance);
        }
        return tip;
    }

    private Vector3 ExpectedLandingFoot(Leg leg)
    {
        if (wallHop && leg.hasHopPlant)
            return leg.hopPlant;

        if (!wallHop && hasPredictedLanding)
            return OnGround(predictedLandingRoot + predictedLandingRotation * ImpactFootLocal(leg, predictedLandingRotation));

        return transform.TransformPoint(ImpactFootLocal(leg, transform.rotation));
    }

    private Vector3 ImpactFootLocal(Leg leg, Quaternion frame)
        => new Vector3(leg.home.x * .79f, leg.home.y, leg.home.z * .79f)
            - (Quaternion.Inverse(frame) * jumpDirection) * .08f;
}
