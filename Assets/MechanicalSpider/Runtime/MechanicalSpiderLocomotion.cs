using System;
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
[RequireComponent(typeof(CharacterController))]
public sealed partial class MechanicalSpiderLocomotion : MonoBehaviour
{
    [Serializable]
    private sealed class Leg
    {
        [SerializeField] internal Transform coxa;
        [SerializeField] internal Transform femur;
        [SerializeField] internal Transform tibia;
        [SerializeField] internal Vector3 footLocal;
        [SerializeField] internal int tripod;

        internal Quaternion coxaRest, femurRest, tibiaRest;
        internal Vector3 home, kneeAxis, footAxis, bend;
        internal Vector3 plant, liftOff, landing, solvedFoot, requestedFoot;
        internal Vector3 clearanceFoot, previousPole, previousAim, solvedPole, solvedAim;
        internal Quaternion previousFemur, previousTibia;
        internal float clearanceBend, swivel, solvedSwivel, poleRelaxation;
        internal int clearanceStep;
        internal bool hasClearancePose, clearanceLimited;
        internal Vector3 jumpStart, impact, recovery, sprintFrom, hopPlant;
        internal bool hasHopPlant;
        internal float femurLength, tibiaLength;
    }

    [SerializeField] private Leg[] legs = new Leg[6];
    [SerializeField, Min(0.1f)] private float speed = 4.10f;
    [SerializeField, Min(0.1f)] private float acceleration = 20f;
    [SerializeField, Min(0.05f)] private float swingDuration = 0.13f;
    [SerializeField, Min(0f)] private float stepHeight = 0.221f;
    [SerializeField, Min(0.01f)] private float stepThreshold = 0.208f;
    [SerializeField] private LayerMask groundLayers = ~0;
    [SerializeField, Min(1f)] private float sprintMultiplier = 3f;
    [SerializeField, Min(0.03f)] private float sprintContactTime = 0.072f;
    [SerializeField, Min(0.04f)] private float sprintAirTime = 0.13f;
    [SerializeField, Min(0f)] private float sprintHopHeight = 0.29f;
    [SerializeField, Range(0f, 15f)] private float walkLeanAngle = 7.5f;
    [SerializeField, Min(1f)] private float walkLeanResponse = 9f;


    [SerializeField] private Transform chassis;
    [SerializeField, Min(30f)] private float turnSpeed = 225f;
    [SerializeField, Min(0.1f)] private float jumpHeight = 6f;
    [SerializeField, Min(0.1f)] private float jumpDistance = 12f;
    [SerializeField, Min(0.1f)] private float directionalJumpHeight = 2.40f;
    [SerializeField, Min(0.05f)] private float windupDuration = 0.24f;
    [SerializeField, Min(0.05f)] private float landingDuration = 0.32f;
    [SerializeField, Min(0f)] private float windupDepth = 0.22f;
    [SerializeField, Min(0f)] private float landingDepth = 0.27f;

    private enum MotionPhase { Ground, Windup, Flight, Landing }
    private enum SprintPhase { Inactive, Contact, Bound }

    private const float MaxForwardPlant = 0.624f;
    private const float StopThreshold = 0.08f;
    private const float MoveThreshold = 0.09f;
    private const float FootClearance = .022f;
    private const float FootReachMargin = .025f;
    private const float SprintEnergyPerSecond = .10f;
    private const float JumpEnergyCost = .15f;
    private const float EnergyRechargeDelay = 1f;
    private const float EnergyRechargePerSecond = 1f / 20f;

    private float energy = 1f;
    private float rechargeDelayRemaining;
    private bool sprintExhausted;
    private MechanicalSpiderStatusDisplay statusDisplay;
    private CharacterController controller;
    private MechanicalSpiderContacts contactPhysics;
    private Vector3 commandVelocity;
    private float verticalSpeed;
    private float swingTime;
    private float swingRemainder;
    private int swinging = -1;
    private int nextTripod;
    private bool forceGaitStep;
    private SprintPhase sprintPhase;
    private float sprintTime;
    private int sprintSupport;
    private Camera viewCamera;
    private MechanicalSpiderCameraFollow cameraFollow;
    private MotionPhase phase;
    private float phaseTime, jumpBuffer, flightDuration;
    private Vector3 jumpDirection, jumpUp = Vector3.up, jumpVelocity, landingVelocity, bodyRestOffset;
    private bool jumpFromWall, wallHop;
    private float airFootReach;
    private Quaternion turnFrom, turnTo, bodyRestRotation;
    private float bodyLift, impactLift, windupLift;
    private Vector3 bodyLean, windupLean, impactLean;

    private void Awake()
    {
        controller = GetComponent<CharacterController>();
        contactPhysics = GetComponent<MechanicalSpiderContacts>();
        viewCamera = Camera.main;
        cameraFollow = viewCamera == null ? null : viewCamera.GetComponent<MechanicalSpiderCameraFollow>();
        if (chassis == null)
            chassis = transform.Find("Model/Chassis");
        if (chassis == null)
        {
            Debug.LogError("MechanicalSpiderLocomotion needs the chassis transform for jump poses.", this);
            enabled = false;
            return;
        }
        bodyRestOffset = chassis.localPosition;
        bodyRestRotation = chassis.localRotation;
        if (legs == null || legs.Length != 6)
        {
            Debug.LogError("MechanicalSpiderLocomotion requires six leg bindings.", this);
            enabled = false;
            return;
        }

        int firstTripodSize = 0;
        foreach (Leg leg in legs)
        {
            if (leg == null || leg.coxa == null || leg.femur == null || leg.tibia == null ||
                leg.femur.parent != leg.coxa || leg.tibia.parent != leg.femur ||
                leg.tripod < 0 || leg.tripod > 1)
            {
                Debug.LogError("A spider leg needs a coxa, femur, tibia and a tripod assignment.", this);
                enabled = false;
                return;
            }

            if (leg.tripod == 0)
                firstTripodSize++;

            Vector3 hip = leg.femur.position;
            Vector3 knee = leg.tibia.position;
            Vector3 foot = leg.tibia.TransformPoint(leg.footLocal);
            Vector3 upper = knee - hip;
            Vector3 lower = foot - knee;
            leg.femurLength = upper.magnitude;
            leg.tibiaLength = lower.magnitude;
            if (leg.femurLength < 0.01f || leg.tibiaLength < 0.01f)
            {
                Debug.LogError("A spider leg segment has a degenerate length.", this);
                enabled = false;
                return;
            }

            leg.coxaRest = leg.coxa.localRotation;
            leg.femurRest = leg.femur.localRotation;
            leg.tibiaRest = leg.tibia.localRotation;
            leg.home = transform.InverseTransformPoint(foot);
            leg.kneeAxis = leg.femur.InverseTransformDirection(upper.normalized);
            leg.footAxis = leg.tibia.InverseTransformDirection(lower.normalized);
            leg.bend = transform.InverseTransformDirection(
                Vector3.ProjectOnPlane(upper, foot - hip).normalized);
            leg.plant = OnGround(foot);
            leg.solvedFoot = leg.requestedFoot = leg.plant;
        }

        if (firstTripodSize != 3)
        {
            Debug.LogError("The spider gait needs three legs in each tripod.", this);
            enabled = false;
            return;
        }

        InitializeSurfaceTraversal();
        statusDisplay = GetComponentInChildren<MechanicalSpiderStatusDisplay>(true);
        statusDisplay?.SetEnergy(energy);
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        if (dt <= 0f)
            return;

        var keyboard = Keyboard.current;
        Vector2 input = keyboard == null ? Vector2.zero : new Vector2(
            KeyValue(keyboard.dKey.isPressed) - KeyValue(keyboard.aKey.isPressed),
            KeyValue(keyboard.wKey.isPressed) - KeyValue(keyboard.sKey.isPressed));

        input = Vector2.ClampMagnitude(input, 1f);
        bool sprintHeld = keyboard != null && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);
        if (keyboard != null && keyboard.spaceKey.wasPressedThisFrame && energy >= JumpEnergyCost)
            jumpBuffer = 0.14f;

        Vector3 wish = ReadMovement(input, out Vector3 turnDirection);

        int substeps = Mathf.Max(1, Mathf.CeilToInt(dt / 0.025f));
        for (int step = 0; step < substeps; step++)
            StepMotion(wish, turnDirection, sprintHeld, dt / substeps);

        statusDisplay?.SetEnergy(energy);
    }

    private Vector3 ReadMovement(Vector2 input, out Vector3 turnDirection)
    {
        bool onWall = surfaceState == SurfaceState.Crawl;
        bool wallAxes = TraversingSurface || jumpFromWall;
        Vector3 up = onWall ? gripSurface.normal : wallAxes ? transform.up : Vector3.up;
        Vector3 forward = Vector3.ProjectOnPlane(-transform.forward, up).normalized;

        if (input.y > 0f && viewCamera != null && (onWall || !wallAxes))
        {
            if (cameraFollow != null && cameraFollow.isActiveAndEnabled)
            {
                forward = cameraFollow.MovementHeading(up);
            }
            else
            {
                Vector3 cameraHeading = Vector3.ProjectOnPlane(viewCamera.transform.forward, Vector3.up);
                if (cameraHeading.sqrMagnitude > .001f)
                    forward = Quaternion.FromToRotation(Vector3.up, up) * cameraHeading.normalized;
            }
        }

        turnDirection = input.y > 0f ? forward : Vector3.zero;
        return forward * input.y + Vector3.Cross(up, forward) * input.x;
    }

    private void StepMotion(Vector3 wish, Vector3 turnDirection, bool sprintHeld, float dt)
    {
        UpdateEnergyRecharge(dt);
        if (!sprintHeld)
            sprintExhausted = false;
        if (energy < JumpEnergyCost)
            jumpBuffer = 0f;

        FollowMovingSupport();
        RefreshPoseClearance(dt);
        AdvanceMotion(wish, turnDirection, sprintHeld, dt);

        ResolveBodyClearance();
        ResolveToolClearance();
        if (blade != null && blade.isActiveAndEnabled)
            blade.CapturePose();
        RecordGroundSupport();
    }

    private void AdvanceMotion(Vector3 wish, Vector3 turnDirection, bool sprintHeld, float dt)
    {
        UpdateToolFold(phase == MotionPhase.Flight ? jumpDirection : wish, dt);
        if ((phase == MotionPhase.Ground || surfaceState == SurfaceState.Reach) && StepSurfaceTraversal(wish, turnDirection, dt))
        {
            jumpBuffer = Mathf.Max(0f, jumpBuffer - dt);
            return;
        }
        if (phase == MotionPhase.Ground && jumpBuffer > 0f && controller.isGrounded)
            BeginWindup(wish, turnDirection);
        jumpBuffer = Mathf.Max(0f, jumpBuffer - dt);

        switch (phase)
        {
            case MotionPhase.Windup: UpdateWindup(dt); break;
            case MotionPhase.Flight: UpdateFlight(wish, dt); break;
            case MotionPhase.Landing: UpdateLanding(dt); break;
            default: MoveAndStep(wish, turnDirection, sprintHeld, dt); break;
        }
    }

    private void MoveAndStep(Vector3 wish, Vector3 turnDirection, bool sprintHeld, float dt)
    {
        Quaternion steerTo = transform.rotation;
        bool requestSprint = sprintHeld && !sprintExhausted && energy > 0f && wish.sqrMagnitude > 0.001f;
        float easedSpeed = speed * (requestSprint ? sprintMultiplier : 1f);
        if (turnDirection.sqrMagnitude > 0.001f)
        {
            easedSpeed *= TurnToward(turnDirection, Vector3.up, dt, out steerTo);
        }
        else if (wish.sqrMagnitude > 0.001f)
        {
            commandVelocity = Vector3.Project(commandVelocity, wish);
        }
        bool changingSprintSpeed = requestSprint || commandVelocity.sqrMagnitude > speed * speed;
        float response = acceleration * (changingSprintSpeed ? sprintMultiplier : 1f);
        commandVelocity = Vector3.MoveTowards(commandVelocity, easedSpeed * wish, response * dt);

        Vector3 start = transform.position;
        MoveOnGround(commandVelocity, dt);
        Vector3 actualVelocity = Vector3.ProjectOnPlane((transform.position - start) / dt, Vector3.up);
        if (requestSprint && actualVelocity.sqrMagnitude > MoveThreshold * MoveThreshold)
        {
            SpendEnergy(SprintEnergyPerSecond * dt);
            // Wait for a fresh sprint press after emptying the reserve.
            sprintExhausted = energy <= 0f;
        }

        bool sprinting = requestSprint && actualVelocity.sqrMagnitude > speed * speed * 1.21f;
        if (!sprinting && sprintPhase == SprintPhase.Contact)
            EndSprintGait();
        if (sprinting && sprintPhase == SprintPhase.Inactive)
            BeginSprintGait();

        float leanAngle = sprintPhase == SprintPhase.Inactive ? walkLeanAngle : walkLeanAngle + 4f;
        Vector3 desiredLean = Vector3.ClampMagnitude(actualVelocity / speed, 1f) * leanAngle;
        float leanBlend = 1f - Mathf.Exp(-walkLeanResponse * dt);
        Vector3 lean = Vector3.Lerp(bodyLean, desiredLean, leanBlend);
        if (sprintPhase == SprintPhase.Inactive)
        {
            SetBodyPose(Mathf.Lerp(bodyLift, 0f, leanBlend), lean);
            UpdateGait(actualVelocity, steerTo, dt);
        }
        else
        {
            UpdateSprintGait(actualVelocity, steerTo, lean, dt);
        }
    }

    private void SpendEnergy(float amount)
    {
        energy = Mathf.Max(0f, energy - amount);
        rechargeDelayRemaining = EnergyRechargeDelay;
    }

    private void UpdateEnergyRecharge(float dt)
    {
        float rechargeTime = Mathf.Max(0f, dt - rechargeDelayRemaining);
        rechargeDelayRemaining = Mathf.Max(0f, rechargeDelayRemaining - dt);
        energy = Mathf.MoveTowards(energy, 1f, EnergyRechargePerSecond * rechargeTime);
    }

    private void MoveOnGround(Vector3 velocity, float dt)
    {
        if (controller.isGrounded && verticalSpeed < 0f)
            verticalSpeed = -1.5f;
        verticalSpeed = Mathf.Max(verticalSpeed + Physics.gravity.y * dt, -18f);
        var hits = controller.Move((velocity + Vector3.up * verticalSpeed) * dt);
        if ((hits & CollisionFlags.Below) != 0 && verticalSpeed < 0f)
            verticalSpeed = -1.5f;
    }

    private static Quaternion Facing(Vector3 direction) => Facing(direction, Vector3.up);

    private static Quaternion Facing(Vector3 direction, Vector3 up) => Quaternion.LookRotation(-direction, up);

    private float TurnToward(Vector3 direction, Vector3 up, float dt, out Quaternion target)
    {
        target = Facing(direction, up);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, target, turnSpeed * dt);
        float alignment = Mathf.InverseLerp(115f, 25f, Quaternion.Angle(transform.rotation, target));
        return Mathf.Lerp(.32f, 1f, alignment);
    }

    private static float Ease(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    private void BeginWindup(Vector3 wish, Vector3 turnDirection)
    {
        jumpFromWall = surfaceState == SurfaceState.Crawl;
        wallHop = false;
        jumpUp = jumpFromWall ? gripSurface.normal : Vector3.up;
        phase = MotionPhase.Windup;
        phaseTime = 0f;
        jumpBuffer = 0f;
        sprintPhase = SprintPhase.Inactive;
        forceGaitStep = false;
        swinging = -1;
        swingRemainder = 0f;
        commandVelocity = Vector3.zero;
        Vector3 tangent = Vector3.ProjectOnPlane(wish, jumpUp);
        jumpDirection = tangent.sqrMagnitude > 0.001f ? tangent.normalized : Vector3.zero;
        turnFrom = transform.rotation;
        windupLean = bodyLean;
        windupLift = bodyLift;
        turnTo = turnDirection.sqrMagnitude > .001f ? Facing(turnDirection, jumpUp) : turnFrom;
        climbVelocity = Vector3.zero;
        wallSwing = -1;
        foreach (Leg leg in legs)
            leg.jumpStart = transform.InverseTransformPoint(leg.solvedFoot);
    }

    private void UpdateWindup(float dt)
    {
        phaseTime += dt;
        float p = Mathf.Clamp01(phaseTime / windupDuration);
        float gather = Ease(p);
        transform.rotation = Quaternion.Slerp(turnFrom, turnTo, gather);
        if (jumpFromWall)
        {
            if (!HasWallContact(jumpUp))
            {
                BeginSurfaceFall(jumpUp * .35f);
                return;
            }
        }
        else
        {
            MoveOnGround(Vector3.zero, dt);
        }

        SetBodyPose(Mathf.Lerp(windupLift, -windupDepth, gather), Vector3.Lerp(windupLean, jumpDirection * 9f, gather));
        foreach (Leg leg in legs)
        {
            Vector3 start = transform.TransformPoint(leg.jumpStart);
            Vector3 compressed = JumpFootTarget(leg, CrouchedFoot(leg, 0.82f, -0.13f), jumpFromWall);
            Vector3 foot = Vector3.Lerp(start, compressed, gather);
            float lift = Mathf.Sin(Mathf.PI * p);
            foot += jumpUp * (0.05f * lift * lift);
            SolveLeg(leg, foot);
        }

        if (p < 1f)
            return;

        foreach (Leg leg in legs)
            leg.jumpStart = transform.InverseTransformPoint(leg.solvedFoot);
        float gravity = Mathf.Max(0.1f, -Physics.gravity.y);
        float height = jumpDirection == Vector3.zero ? jumpHeight : directionalJumpHeight;
        float push = Mathf.Sqrt(2f * gravity * height);
        flightDuration = 2f * push / gravity;
        float tangentSpeed = jumpDistance / flightDuration;
        float hopDistance = 0f;
        wallHop = jumpFromWall && jumpDirection != Vector3.zero && TryPlanWallHop(out hopDistance);
        if (wallHop)
        {
            float scale = Mathf.Sqrt(hopDistance / jumpDistance);
            push *= scale;
            flightDuration *= scale;
            tangentSpeed = hopDistance / flightDuration;
            PlanHopFeet(transform.position + jumpDirection * hopDistance);
        }
        SpendEnergy(JumpEnergyCost);
        jumpVelocity = jumpUp * push + jumpDirection * tangentSpeed;
        phase = MotionPhase.Flight;
        phaseTime = 0f;
        airFootReach = 0f;
        hasPredictedLanding = false;
        airGripRetry = 0f;
        if (jumpFromWall)
            surfaceState = SurfaceState.Floor;
    }

    private void UpdateFlight(Vector3 wish, float dt)
    {
        if (phaseTime >= .045f && (jumpFromWall ? TryCatchDuringWallJump(jumpVelocity, dt) :
            TryBeginAirGrip(jumpDirection != Vector3.zero ? jumpDirection : wish, dt)))
            return;

        float travelTime = wallHop ? Mathf.Min(dt, flightDuration - phaseTime) : dt;
        Vector3 gravity = wallHop ? jumpUp * Physics.gravity.y : Physics.gravity;
        bool descending = jumpVelocity.y + gravity.y * travelTime <= 0f;
        Vector3 motion = MoveAirborne(ref jumpVelocity, gravity, travelTime, out CollisionFlags hits);
        phaseTime += travelTime;

        float elapsed = Mathf.Clamp01(phaseTime / flightDuration);
        airFootReach = PrepareForLanding(travelTime);
        if (jumpFromWall && !wallHop && airFootReach > 0f)
            RotateTowardGround(dt);

        PoseInFlight(airFootReach);

        if (wallHop && elapsed >= 1f)
        {
            if (TryLandWallHop())
                return;

            // If the hold is gone, keep the current velocity under world gravity.
            wallHop = false;
        }

        if (descending && (hits & CollisionFlags.Below) != 0 && (!wallHop || HasGroundBelowHop()))
        {
            if (jumpFromWall)
                RotateTowardGround(180f / turnSpeed);
            surfaceState = SurfaceState.Floor;
            BeginLanding(false, motion);
        }
    }

    private Vector3 MoveAirborne(ref Vector3 velocity, Vector3 gravity, float dt, out CollisionFlags hits)
    {
        Vector3 start = transform.position;
        hits = controller.Move((velocity + gravity * (.5f * dt)) * dt);
        velocity += gravity * dt;
        if (gravity == Physics.gravity && (hits & CollisionFlags.Above) != 0 && velocity.y > 0f)
            velocity.y = 0f;
        return dt > 0f ? (transform.position - start) / dt : Vector3.zero;
    }

    private float WalkableNormalY => Mathf.Cos(controller.slopeLimit * Mathf.Deg2Rad) - .01f;

    private Quaternion GroundLandingRotation()
    {
        Vector3 forward = Vector3.ProjectOnPlane(-transform.forward, Vector3.up);
        if (forward.sqrMagnitude < .01f)
            forward = Vector3.ProjectOnPlane(-transform.up, Vector3.up);
        return Facing(forward);
    }

    private void RotateTowardGround(float dt)
    {
        Vector3 center = transform.TransformPoint(controller.center);
        Quaternion rotation = Quaternion.RotateTowards(transform.rotation, GroundLandingRotation(), turnSpeed * dt);
        transform.SetPositionAndRotation(center - rotation * controller.center, rotation);
    }

    private void BeginLanding(bool wall = false, Vector3 velocity = default)
    {
        wallHop = false;
        jumpFromWall = false;
        landingVelocity = wall ? Vector3.zero : Vector3.ProjectOnPlane(velocity, Vector3.up);
        phase = MotionPhase.Landing;
        phaseTime = 0f;
        verticalSpeed = wall ? 0f : -1.5f;
        impactLift = bodyLift;
        impactLean = bodyLean;
        foreach (Leg leg in legs)
        {
            leg.jumpStart = leg.solvedFoot;
            leg.impact = JumpFootTarget(leg, ImpactFootLocal(leg, transform.rotation), wall);
            leg.recovery = wall ? JumpFootTarget(leg, leg.home, true) :
                OnGround(transform.TransformPoint(leg.home) + landingVelocity * (landingDuration * .5f));
        }
    }

    private void UpdateLanding(float dt)
    {
        phaseTime += dt;
        float p = Mathf.Clamp01(phaseTime / landingDuration);
        bool wall = surfaceState == SurfaceState.Crawl;
        Vector3 up = wall ? gripSurface.normal : Vector3.up;
        if (wall)
        {
            if (!HasWallContact(up))
            {
                BeginSurfaceFall(up * .35f);
                return;
            }
        }
        else
        {
            MoveOnGround(landingVelocity * (1f - Ease(p)), dt);
        }
        const float contact = 0.28f;
        float absorb = Ease(p / contact);
        float recover = Ease((p - contact) / (1f - contact));
        SetBodyPose(Mathf.Lerp(Mathf.Lerp(impactLift, -landingDepth, absorb), 0f, recover),
            Vector3.Lerp(Vector3.Lerp(impactLean, Vector3.ProjectOnPlane(jumpDirection, up) * 10f, absorb), Vector3.zero, recover));
        foreach (Leg leg in legs)
        {
            Vector3 foot = Vector3.Lerp(Vector3.Lerp(leg.jumpStart, leg.impact, absorb), leg.recovery, recover);
            float lift = Mathf.Sin(Mathf.PI * recover);
            foot += up * (0.035f * lift * lift);
            SolveLeg(leg, foot);
        }

        if (p < 1f)
            return;

        phase = MotionPhase.Ground;
        commandVelocity = Vector3.zero;
        landingVelocity = Vector3.zero;
        SetBodyPose(0f, Vector3.zero);
        foreach (Leg leg in legs)
            leg.plant = leg.recovery;
    }

    private Vector3 JumpFootTarget(Leg leg, Vector3 local, bool wall)
    {
        Vector3 desired = transform.TransformPoint(local);
        if (!wall)
            return OnGround(desired);

        return FindFootPlacement(leg, desired, leg.femur.position, transform.up, true, out Vector3 support)
            ? support : leg.solvedFoot;
    }

    private Vector3 CrouchedFoot(Leg leg, float scale, float directionOffset)
    {
        Vector3 offset = new Vector3(leg.home.x * scale, leg.home.y, leg.home.z * scale);
        return offset + transform.InverseTransformDirection(jumpDirection) * directionOffset;
    }

    private void SetBodyPose(float height, Vector3 lean)
    {
        bodyLift = height;
        bodyLean = lean;
        Transform parent = chassis.parent;
        Vector3 up = transform.up;
        chassis.localPosition = bodyRestOffset + parent.InverseTransformVector(up * height);
        Quaternion neutral = parent.rotation * bodyRestRotation;
        Vector3 axis = Vector3.Cross(up, lean);
        chassis.rotation = axis.sqrMagnitude > 0.0001f
            ? Quaternion.AngleAxis(lean.magnitude, axis.normalized) * neutral : neutral;
    }

    private static float KeyValue(bool pressed) => pressed ? 1f : 0f;

    private void UpdateGait(Vector3 velocity, Quaternion steerTo, float dt)
    {
        bool moving = velocity.sqrMagnitude > MoveThreshold * MoveThreshold;
        foreach (Leg leg in legs)
            if (leg.tripod != swinging && TryReadFootContact(leg.plant, Vector3.up, false, out Vector3 support))
                leg.plant = support;

        if (swinging < 0)
        {
            float threshold = moving ? stepThreshold : StopThreshold;
            int group = nextTripod;
            if (!forceGaitStep && !NeedsStep(group, threshold) && !moving)
                group = 1 - group;

            if (forceGaitStep || NeedsStep(group, threshold))
            {
                forceGaitStep = false;
                swinging = group;
                nextTripod = 1 - group;
                swingTime = swingRemainder / swingDuration;
                float horizon = swingDuration * 1.425f;
                Vector3 lead = moving ? Vector3.ClampMagnitude(velocity * horizon, MaxForwardPlant) : Vector3.zero;
                Quaternion forecast = Quaternion.RotateTowards(transform.rotation, steerTo,
                    Mathf.Min(34f, turnSpeed * horizon));
                Quaternion headingAhead = forecast * Quaternion.Inverse(transform.rotation);
                foreach (Leg leg in legs)
                {
                    if (leg.tripod != group)
                        continue;

                    Vector3 homeOffset = transform.TransformVector(leg.home);
                    leg.liftOff = leg.solvedFoot;
                    Vector3 desired = transform.position + headingAhead * homeOffset + lead;
                    leg.landing = FindFootPlacement(leg, desired, leg.femur.position + lead * .70f,
                        Vector3.up, false, out Vector3 touchdown) ? touchdown : desired + Vector3.up * .10f;
                }
            }
        }

        float elapsed = swingTime + dt / swingDuration;
        swingRemainder = swinging < 0 ? 0f : Mathf.Max(0f, (elapsed - 1f) * swingDuration);
        swingTime = swinging < 0 ? 0f : Mathf.Min(1f, elapsed);
        float blend = swingTime * swingTime * (3f - 2f * swingTime);
        float height = Mathf.Sin(swingTime * Mathf.PI);
        foreach (Leg leg in legs)
        {
            Vector3 target = leg.plant;
            if (leg.tripod == swinging)
            {
                target = Vector3.Lerp(leg.liftOff, leg.landing, blend);
                target.y += height * height * stepHeight;
                if (swingTime < 1f)
                    target = ClearFootSwing(target, Vector3.up, false);
                if (swingTime >= 1f)
                    leg.plant = leg.landing;
            }
            SolveLeg(leg, target);
        }

        if (swingTime >= 1f)
            swinging = -1;
    }


    private void BeginSprintGait()
    {
        sprintPhase = SprintPhase.Contact;
        sprintTime = 0f;
        sprintSupport = swinging < 0 ? nextTripod : 1 - swinging;
        swinging = -1;
        swingRemainder = 0f;
        forceGaitStep = false;
        foreach (Leg leg in legs)
            leg.sprintFrom = leg.solvedFoot;
    }

    private void EndSprintGait()
    {
        sprintPhase = SprintPhase.Inactive;
        nextTripod = 1 - sprintSupport;
        forceGaitStep = true;
        foreach (Leg leg in legs)
            leg.plant = leg.solvedFoot;
    }

    private void UpdateSprintGait(Vector3 velocity, Quaternion steerTo, Vector3 lean, float dt)
    {
        sprintTime += dt;
        Vector3 heading = velocity.sqrMagnitude > 0.01f ? velocity.normalized : -transform.forward;
        if (sprintPhase == SprintPhase.Contact)
        {
            float push = Mathf.Clamp01(sprintTime / sprintContactTime);
            SetBodyPose(-0.115f * Mathf.Sin(push * Mathf.PI), lean);
            foreach (Leg leg in legs)
            {
                Vector3 foot = leg.tripod == sprintSupport
                    ? leg.plant : Vector3.Lerp(leg.sprintFrom, SprintTuck(leg, heading), Ease(push));
                SolveLeg(leg, foot);
            }

            if (push >= 1f)
            {
                sprintTime -= sprintContactTime;
                sprintPhase = SprintPhase.Bound;
                sprintSupport = 1 - sprintSupport;
                foreach (Leg leg in legs)
                    leg.sprintFrom = leg.solvedFoot;
            }

            return;
        }

        float flight = Mathf.Clamp01(sprintTime / sprintAirTime);
        float arch = Mathf.Sin(Mathf.PI * flight);
        float remaining = Mathf.Max(0f, sprintAirTime - sprintTime);
        Quaternion future = Quaternion.RotateTowards(transform.rotation, steerTo, turnSpeed * remaining);
        Quaternion forecast = future * Quaternion.Inverse(transform.rotation);
        Vector3 lead = velocity * (remaining + sprintContactTime * 0.5f);
        SetBodyPose(sprintHopHeight * arch, lean);

        foreach (Leg leg in legs)
        {
            Vector3 tuck = SprintTuck(leg, heading);
            Vector3 foot = Vector3.Lerp(leg.sprintFrom, tuck, Ease(flight / 0.53f));
            if (leg.tripod == sprintSupport)
            {
                Vector3 touchdown = OnGround(transform.position + forecast * transform.TransformVector(leg.home) + lead);
                foot = Vector3.Lerp(foot, touchdown, Ease((flight - 0.42f) / 0.58f));
                if (flight >= 1f)
                    leg.plant = touchdown;
            }
            foot.y += 0.16f * arch;
            SolveLeg(leg, foot);
        }

        if (flight >= 1f)
        {
            sprintTime -= sprintAirTime;
            sprintPhase = SprintPhase.Contact;
            foreach (Leg leg in legs)
                leg.sprintFrom = leg.solvedFoot;
        }
    }

    private Vector3 SprintTuck(Leg leg, Vector3 heading)
    {
        Vector3 tucked = new Vector3(leg.home.x * 0.79f, leg.home.y + 0.19f, leg.home.z * 0.82f);
        return transform.TransformPoint(tucked) - heading * 0.24f;
    }

    private bool NeedsStep(int tripod, float distance)
    {
        float limit = distance * distance;
        foreach (Leg leg in legs)
        {
            if (leg.tripod != tripod)
                continue;
            Vector3 drift = leg.plant - transform.TransformPoint(leg.home);
            drift.y = 0f;
            if (drift.sqrMagnitude > limit || !TryReadFootContact(leg.plant, Vector3.up, false, out _))
                return true;
        }
        return false;
    }

    private Vector3 OnGround(Vector3 point)
        => TryProbeFoot(point, Vector3.up, false, .80f, 1f, out Vector3 contact) ? contact : point;

    private bool FindFootPlacement(Leg leg, Vector3 desired, Vector3 hip, Vector3 up, bool wall, out Vector3 contact)
    {
        float reach = leg.femurLength + leg.tibiaLength - FootReachMargin;
        float minReach = Mathf.Abs(leg.femurLength - leg.tibiaLength) + FootReachMargin;
        Vector3 inward = Vector3.ProjectOnPlane(hip - desired, up);
        Vector3 lateral = Vector3.Cross(up, inward.normalized) * .24f;
        return TryReachableFoot(desired, hip, up, wall, reach, minReach, out contact) ||
            TryReachableFoot(desired + inward * .24f, hip, up, wall, reach, minReach, out contact) ||
            TryReachableFoot(desired + lateral, hip, up, wall, reach, minReach, out contact) ||
            TryReachableFoot(desired - lateral, hip, up, wall, reach, minReach, out contact) ||
            TryReachableFoot(desired + inward * .50f, hip, up, wall, reach, minReach, out contact);
    }

    private bool TryReachableFoot(Vector3 sample, Vector3 hip, Vector3 up, bool wall, float reach, float minReach,
        out Vector3 contact)
    {
        if (!TryProbeFoot(sample, up, wall, .80f, 1f, out contact) || IsPlantedFootBlocked(contact))
            return false;

        float distance = (contact - hip).sqrMagnitude;
        return distance <= reach * reach && distance >= minReach * minReach;
    }

    private bool TryReadFootContact(Vector3 point, Vector3 up, bool wall, out Vector3 contact)
        => TryProbeFoot(point, up, wall, .17f, .20f, out contact);

    private bool TryProbeFoot(Vector3 sample, Vector3 up, bool wall, float rise, float drop, out Vector3 contact)
    {
        if (SurfaceRay(sample + up * rise, -up, rise + drop, up, wall ? .65f : .55f, out Surface hit, !wall))
        {
            contact = hit.point + up * FootClearance;
            return true;
        }
        contact = sample;
        return false;
    }

    private Vector3 ClearFootSwing(Vector3 point, Vector3 up, bool wall)
    {
        if (TryProbeFoot(point, up, wall, .56f, .08f, out Vector3 contact) && Vector3.Dot(contact - point, up) > 0f)
            return contact + up * .035f;
        return point;
    }

    private void SolveLegPose(Leg leg, Vector3 foot, float clearanceBend)
    {
        Quaternion coxaBase = leg.coxa.parent.rotation * leg.coxaRest;
        Vector3 up = transform.up;
        Vector3 nominal = Vector3.ProjectOnPlane(transform.TransformPoint(leg.home) - leg.coxa.position, up);
        Vector3 actual = Vector3.ProjectOnPlane(foot - leg.coxa.position, up);
        float swivel = Mathf.Clamp(Vector3.SignedAngle(nominal, actual, up), -29f, 29f);
        leg.solvedSwivel = leg.hasClearancePose ? Mathf.MoveTowards(leg.swivel, swivel, leg.poleRelaxation * 3.3f) : swivel;
        leg.coxa.rotation = Quaternion.AngleAxis(leg.solvedSwivel, up) * coxaBase;

        Vector3 hip = leg.femur.position;
        Vector3 displacement = foot - hip;
        float distance = displacement.magnitude;
        Vector3 direction = distance > 0.0001f ? displacement / distance : Vector3.down;
        float upper = leg.femurLength;
        float lower = leg.tibiaLength;
        float reach = Mathf.Clamp(distance, Mathf.Abs(upper - lower) + 0.001f, upper + lower - 0.001f);

        Vector3 neutralPole = Vector3.ProjectOnPlane(transform.TransformDirection(leg.bend), direction);
        if (leg.hasClearancePose)
        {
            // Transport the pole across a straight-leg pose, where projecting
            // the rest pole alone can flip the knee to the opposite side.
            Vector3 previousAim = transform.TransformDirection(leg.previousAim);
            Vector3 previousPole = transform.TransformDirection(leg.previousPole);
            Vector3 carriedPole = Quaternion.FromToRotation(previousAim, direction) * previousPole;
            float confidence = Mathf.InverseLerp(.12f, .50f, neutralPole.magnitude);
            float twist = Vector3.SignedAngle(carriedPole, neutralPole, direction);
            neutralPole = Quaternion.AngleAxis(Mathf.Clamp(twist, -leg.poleRelaxation * confidence,
                leg.poleRelaxation * confidence), direction) * carriedPole;
        }
        if (neutralPole.sqrMagnitude < .0001f)
            neutralPole = Vector3.ProjectOnPlane(up, direction);
        if (neutralPole.sqrMagnitude < .0001f)
            neutralPole = Vector3.ProjectOnPlane(transform.forward, direction);
        neutralPole.Normalize();

        leg.solvedPole = neutralPole;
        leg.solvedAim = direction;
        Vector3 bend = Quaternion.AngleAxis(clearanceBend, direction) * neutralPole;

        float projection = (upper * upper - lower * lower + reach * reach) / (2f * reach);
        float height = Mathf.Sqrt(Mathf.Max(0f, upper * upper - projection * projection));
        Vector3 knee = hip + direction * projection + bend * height;
        Quaternion femurBase = leg.coxa.rotation * leg.femurRest;
        leg.femur.rotation = OrientLegSegment(leg, femurBase, leg.previousFemur, leg.kneeAxis, knee - hip);

        Vector3 reachableFoot = hip + direction * reach;
        leg.solvedFoot = reachableFoot;
        Quaternion tibiaBase = leg.femur.rotation * leg.tibiaRest;
        leg.tibia.rotation = OrientLegSegment(leg, tibiaBase, leg.previousTibia, leg.footAxis, reachableFoot - leg.tibia.position);
    }

    private Quaternion OrientLegSegment(Leg leg, Quaternion rest, Quaternion previousLocal, Vector3 axis, Vector3 aim)
    {
        Quaternion nominal = Quaternion.FromToRotation(rest * axis, aim) * rest;
        if (!leg.hasClearancePose)
            return nominal;

        Quaternion previous = transform.rotation * previousLocal;
        Quaternion carried = Quaternion.FromToRotation(previous * axis, aim) * previous;
        return Quaternion.RotateTowards(carried, nominal, leg.poleRelaxation);
    }
}
