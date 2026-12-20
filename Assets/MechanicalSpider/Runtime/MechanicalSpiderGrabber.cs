using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(60)]
[DisallowMultipleComponent]
[RequireComponent(typeof(MechanicalSpiderAim), typeof(MechanicalSpiderToolSelection))]
public sealed class MechanicalSpiderGrabber : MonoBehaviour
{
    internal const float GripDepth = .33f;
    internal const float MaxForearmExtension = 1.5f;

    private const float ReachTime = .30f;
    private const float CloseTime = .14f;
    private const float GrabSettleTime = .30f;
    private const float LiftTime = .26f;
    private const float PlaceTime = .44f;
    private const float PlaceSettleTime = .18f;
    private const float PositionTolerance = .20f;
    private const float ThrowWindup = .09f;
    private const float ThrowDuration = .20f;
    private const float ThrowClearanceTime = .24f;

    [SerializeField] private Transform claw;
    [SerializeField] private Transform leftJaw;
    [SerializeField] private Transform rightJaw;
    [SerializeField, Min(.1f)] private float grabRange = 1.5f;
    [SerializeField, Min(.05f)] private float placementRange = 1.5f;
    [SerializeField, Min(1f)] private float throwSpeed = 20f;

    private enum State { Idle, Reaching, Closing, Carrying, Placing, Throwing, Recovering }

    private MechanicalSpiderAim aim;
    private MechanicalSpiderToolSelection selection;
    private MechanicalSpiderContacts contacts;
    private CharacterController controller;
    private Quaternion leftRest, rightRest;
    private State state;
    private float time, jawAngle, poseWeight, recoveryWeight, carryFromWeight;
    private Vector3 posePoint, poseApproach, recoveryPoint, recoveryApproach;
    private Vector3 placementStart, throwStart, throwDirection;
    private Rigidbody thrownBody;
    private float throwClearanceRemaining;
    private CollisionDetectionMode originalThrowCollision;
    private Vector3 localContactNormal, grabRangeOrigin;
    private Rigidbody target, heldBody, highlightedBody;
    private readonly List<(Renderer renderer, int submeshes)> highlightParts = new();
    private Vector3 localContact, originalContactOffset, originalBoundsOffset, originalBoundsExtents;
    private Quaternion gripRotation, originalRotation, placementStartRotation;
    private Vector3 supportLocalPoint, supportLocalNormal;
    private Collider support;
    private Collider[] heldShapes;
    private readonly List<(Collider claw, Collider item)> clawIgnores = new();
    private readonly List<(Collider spider, Collider item)> throwIgnores = new();
    private readonly List<Collider> throwContactShapes = new();
    private bool originalGravity, originalDetectCollisions;
    private RigidbodyInterpolation originalInterpolation;

    internal static MechanicalSpiderGrabber HighlightSource { get; private set; }
    internal Camera HighlightCamera => aim != null ? aim.ViewCamera : null;
    internal IReadOnlyList<(Renderer renderer, int submeshes)> HighlightParts => highlightParts;

    internal Transform LeftJaw => leftJaw;
    internal Transform RightJaw => rightJaw;
    internal bool SuppressClawAim => heldBody != null;
    internal float PoseWeight => poseWeight;
    internal Vector3 PosePoint => posePoint;
    internal Vector3 PoseApproach => poseApproach;
    private Vector3 GripPoint => claw.TransformPoint(Vector3.down * GripDepth);

    private void Awake()
    {
        aim = GetComponent<MechanicalSpiderAim>();
        selection = GetComponent<MechanicalSpiderToolSelection>();
        contacts = GetComponent<MechanicalSpiderContacts>();
        controller = GetComponent<CharacterController>();
        if (claw == null || leftJaw == null || rightJaw == null || contacts == null || controller == null)
        {
            enabled = false;
            return;
        }

        leftRest = leftJaw.localRotation;
        rightRest = rightJaw.localRotation;
    }

    private void LateUpdate()
    {
        if (selection.Selected == MechanicalSpiderToolSelection.Tool.Claw)
        {
            if (Keyboard.current?.fKey.wasPressedThisFrame == true && state == State.Carrying && heldBody != null)
                BeginPlacement();
            else if (Mouse.current?.leftButton.wasPressedThisFrame == true && !ClickedInterface())
                UseClaw();
        }

        float dt = Time.deltaTime;
        if (throwClearanceRemaining > 0f && (throwClearanceRemaining -= dt) <= 0f)
            RestoreThrowContacts();

        time += dt;
        switch (state)
        {
            case State.Reaching:
            case State.Closing:
                UpdateGrab();
                break;
            case State.Carrying:
                if (heldBody == null)
                    BeginRecovery();
                else
                {
                    posePoint = transform.TransformPoint(recoveryPoint);
                    poseApproach = transform.TransformDirection(recoveryApproach);
                    poseWeight = carryFromWeight * (1f - Smooth(time / LiftTime));
                    FollowGrip(claw.rotation * gripRotation);
                }
                break;
            case State.Placing:
                UpdatePlacement();
                break;
            case State.Throwing:
                UpdateThrow();
                break;
            case State.Recovering:
                posePoint = transform.TransformPoint(recoveryPoint);
                poseApproach = transform.TransformDirection(recoveryApproach);
                poseWeight = recoveryWeight * (1f - Smooth(time / LiftTime));
                if (time >= LiftTime)
                    ChangeState(State.Idle);
                break;
        }

        float desiredAngle = state == State.Reaching || (state == State.Throwing && time >= ThrowDuration - .04f) ? -24f :
            state == State.Closing || heldBody != null ? 10f : 0f;
        jawAngle = Mathf.MoveTowards(jawAngle, desiredAngle, 235f * dt);
        leftJaw.localRotation = leftRest * Quaternion.AngleAxis(jawAngle, Vector3.forward);
        rightJaw.localRotation = rightRest * Quaternion.AngleAxis(-jawAngle, Vector3.forward);
        UpdateHighlight();
    }

    private void UseClaw()
    {
        if (state == State.Carrying && heldBody != null)
        {
            BeginThrow();
            return;
        }

        if (!TryGetGrabbableAim(out RaycastHit targetHit))
            return;

        target = targetHit.rigidbody;
        IgnoreClawContacts(target);
        localContact = target.transform.InverseTransformPoint(targetHit.point);
        localContactNormal = target.transform.InverseTransformDirection(targetHit.normal);
        grabRangeOrigin = transform.InverseTransformPoint(GripPoint);
        posePoint = targetHit.point;
        poseApproach = -targetHit.normal;
        ChangeState(State.Reaching);
    }

    private void IgnoreClawContacts(Rigidbody body)
    {
        Collider[] shapes = body.GetComponentsInChildren<Collider>();
        Transform joint = claw;
        for (int part = 0; part < 3; part++, joint = joint.parent)
        {
            if (!contacts.TryGetPoseProxy(joint, out Collider toolShape, out _, out _) || !toolShape.enabled)
                continue;

            foreach (Collider shape in shapes)
            {
                if (shape.attachedRigidbody != body || !shape.enabled || shape.isTrigger ||
                    Physics.GetIgnoreCollision(toolShape, shape))
                    continue;

                Physics.IgnoreCollision(toolShape, shape, true);
                clawIgnores.Add((toolShape, shape));
            }
        }
    }

    private void RestoreClawContacts()
    {
        foreach (var pair in clawIgnores)
            if (pair.claw != null && pair.item != null && pair.claw.enabled && pair.item.enabled &&
                pair.claw.gameObject.activeInHierarchy && pair.item.gameObject.activeInHierarchy)
                Physics.IgnoreCollision(pair.claw, pair.item, false);
        clawIgnores.Clear();
    }

    private bool TryGetGrabbableAim(out RaycastHit hit)
    {
        hit = default;
        return state == State.Idle && selection.Selected == MechanicalSpiderToolSelection.Tool.Claw &&
            aim.TryGetAimHit(out hit) && CanGrab(hit.rigidbody, hit.point, GripPoint);
    }

    private void UpdateHighlight()
    {
        Rigidbody body = TryGetGrabbableAim(out RaycastHit hit) ? hit.rigidbody : null;
        if (ReferenceEquals(body, highlightedBody))
            return;

        ClearHighlight();
        if (body == null)
            return;

        highlightedBody = body;
        foreach (Renderer part in body.GetComponentsInChildren<Renderer>(true))
        {
            if (part.GetComponentInParent<Rigidbody>() != body)
                continue;

            Mesh mesh = part is SkinnedMeshRenderer skinned ? skinned.sharedMesh :
                part.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null;
            if (mesh != null)
                highlightParts.Add((part, mesh.subMeshCount));
        }

        if (highlightParts.Count > 0)
            HighlightSource = this;
    }

    private void ClearHighlight()
    {
        if (HighlightSource == this)
            HighlightSource = null;

        highlightedBody = null;
        highlightParts.Clear();
    }

    private bool CanGrab(Rigidbody body, Vector3 point, Vector3 origin)
    {
        if (body == null || body.isKinematic || !body.detectCollisions || contacts.IsHeavy(body))
            return false;

        return (point - origin).sqrMagnitude <= grabRange * grabRange &&
            Vector3.Dot(point - transform.position, -transform.forward) > .02f;
    }

    private void UpdateGrab()
    {
        if (target == null || selection.Selected != MechanicalSpiderToolSelection.Tool.Claw)
        {
            BeginRecovery();
            return;
        }

        posePoint = target.transform.TransformPoint(localContact);
        poseApproach = -target.transform.TransformDirection(localContactNormal);
        // The wrist may initially tuck back to take the longer, unobstructed route.
        if (!CanGrab(target, posePoint, transform.TransformPoint(grabRangeOrigin)))
        {
            BeginRecovery();
            return;
        }

        poseWeight = state == State.Reaching ? Smooth(time / ReachTime) : 1f;
        if (state == State.Reaching && time >= ReachTime)
            ChangeState(State.Closing);
        else if (state == State.Closing && time >= CloseTime)
        {
            if ((GripPoint - posePoint).sqrMagnitude <= PositionTolerance * PositionTolerance)
                HoldTarget();
            else if (time >= CloseTime + GrabSettleTime)
                BeginRecovery();
        }
    }

    private void HoldTarget()
    {
        heldBody = target;
        target = null;
        heldShapes = heldBody.GetComponentsInChildren<Collider>();
        originalRotation = heldBody.rotation;
        originalContactOffset = heldBody.position - posePoint;
        gripRotation = Quaternion.Inverse(claw.rotation) * originalRotation;

        Bounds bounds = new Bounds(heldBody.worldCenterOfMass, Vector3.zero);
        foreach (Collider shape in heldShapes)
            if (shape.enabled && !shape.isTrigger && shape.attachedRigidbody == heldBody)
                bounds.Encapsulate(shape.bounds);
        originalBoundsOffset = bounds.center - heldBody.position;
        originalBoundsExtents = bounds.extents;
        originalGravity = heldBody.useGravity;
        originalDetectCollisions = heldBody.detectCollisions;
        originalInterpolation = heldBody.interpolation;

        heldBody.linearVelocity = Vector3.zero;
        heldBody.angularVelocity = Vector3.zero;
        heldBody.useGravity = false;
        heldBody.detectCollisions = false;
        heldBody.interpolation = RigidbodyInterpolation.None;
        heldBody.isKinematic = true;
        ResumeCarry();
    }

    private void FollowGrip(Quaternion rotation)
    {
        heldBody.transform.SetPositionAndRotation(GripPoint + GripOffset(rotation), rotation);
    }

    private Vector3 GripOffset(Quaternion rotation)
        => rotation * (Quaternion.Inverse(originalRotation) * originalContactOffset);

    private void ResumeCarry()
    {
        recoveryPoint = transform.InverseTransformPoint(posePoint);
        recoveryApproach = transform.InverseTransformDirection(poseApproach);
        carryFromWeight = poseWeight;
        gripRotation = Quaternion.Inverse(claw.rotation) * heldBody.transform.rotation;
        support = null;
        ChangeState(State.Carrying);
    }

    private void BeginPlacement()
    {
        if (!TryFindSupport(out RaycastHit hit))
            return;

        support = hit.collider;
        supportLocalPoint = support.transform.InverseTransformPoint(hit.point);
        supportLocalNormal = support.transform.InverseTransformDirection(hit.normal);
        placementStartRotation = heldBody.transform.rotation;
        placementStart = transform.InverseTransformPoint(GripPoint);
        ChangeState(State.Placing);
    }

    private void BeginThrow()
    {
        Vector3 forward = -transform.forward;
        Vector3 direction = aim.TryGetAimHit(out RaycastHit hit) ? hit.point - GripPoint :
            aim.ViewCamera != null ? aim.ViewCamera.transform.forward : forward;
        if (direction.sqrMagnitude < .0025f || Vector3.Dot(direction.normalized, forward) < -.15f)
            direction = forward;

        Vector3 horizontal = Vector3.ProjectOnPlane(direction.normalized, Vector3.up);
        if (horizontal.sqrMagnitude < .04f)
            horizontal = Vector3.ProjectOnPlane(forward, Vector3.up);
        if (horizontal.sqrMagnitude < .04f)
            horizontal = Vector3.ProjectOnPlane(aim.ViewCamera != null ? aim.ViewCamera.transform.forward : transform.up, Vector3.up);

        throwDirection = (horizontal.normalized + Vector3.up * Mathf.Clamp(direction.normalized.y, .20f, .90f)).normalized;
        throwStart = transform.InverseTransformPoint(GripPoint);
        ChangeState(State.Throwing);
    }

    private void UpdateThrow()
    {
        if (heldBody == null)
        {
            BeginRecovery();
            return;
        }

        Vector3 start = transform.TransformPoint(throwStart);
        Vector3 back = start - throwDirection * .27f + transform.up * .14f;
        poseApproach = throwDirection;
        posePoint = time < ThrowWindup
            ? Vector3.Lerp(start, back, Smooth(time / ThrowWindup))
            : Vector3.Lerp(back, start + throwDirection * .68f, Smooth((time - ThrowWindup) / (ThrowDuration - ThrowWindup)));
        poseWeight = Smooth(time / ThrowWindup);
        FollowGrip(claw.rotation * gripRotation);
        if (time < ThrowDuration)
            return;

        Rigidbody projectile = heldBody;
        Collider[] shapes = heldShapes;
        Vector3 velocity = throwDirection * throwSpeed + controller.velocity * .3f;
        Release(velocity);
        IgnoreThrowContacts(projectile, shapes);
        projectile.angularVelocity = Vector3.Cross(Vector3.up, throwDirection).normalized * 7f;
    }

    private void IgnoreThrowContacts(Rigidbody projectile, Collider[] shapes)
    {
        RestoreThrowContacts();
        thrownBody = projectile;
        originalThrowCollision = projectile.collisionDetectionMode;
        projectile.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        throwClearanceRemaining = ThrowClearanceTime;
        contacts.GetContactShapes(throwContactShapes);
        foreach (Collider own in throwContactShapes)
        {
            if (own == null || !own.enabled || !own.gameObject.activeInHierarchy)
                continue;

            foreach (Collider item in shapes)
            {
                if (item == null || !item.enabled || item.isTrigger || item.attachedRigidbody != projectile ||
                    Physics.GetIgnoreCollision(own, item))
                    continue;

                Physics.IgnoreCollision(own, item, true);
                throwIgnores.Add((own, item));
            }
        }
    }

    private void RestoreThrowContacts()
    {
        foreach (var pair in throwIgnores)
            if (pair.spider != null && pair.item != null && pair.spider.enabled && pair.item.enabled &&
                pair.spider.gameObject.activeInHierarchy && pair.item.gameObject.activeInHierarchy)
                Physics.IgnoreCollision(pair.spider, pair.item, false);
        throwIgnores.Clear();
        if (thrownBody != null && !thrownBody.isKinematic &&
            thrownBody.collisionDetectionMode == CollisionDetectionMode.ContinuousDynamic)
            thrownBody.collisionDetectionMode = originalThrowCollision;
        thrownBody = null;
        throwClearanceRemaining = 0f;
    }

    private bool TryFindSupport(out RaycastHit best)
    {
        Bounds bounds = new Bounds(heldBody.transform.position + originalBoundsOffset, originalBoundsExtents * 2f);
        Vector3 start = bounds.center + Vector3.up * .06f;
        if (FindSupportAt(start, bounds.extents.y, out best))
            return true;

        Vector3 closer = transform.TransformPoint(new Vector3(-.37f, 0f, -1.25f));
        closer.y = start.y;
        return FindSupportAt(Vector3.MoveTowards(start, closer, .55f), bounds.extents.y, out best);
    }

    private bool FindSupportAt(Vector3 start, float halfHeight, out RaycastHit best)
    {
        best = default;
        float distance = float.PositiveInfinity;
        RaycastHit[] hits = Physics.RaycastAll(start, Vector3.down, halfHeight + placementRange + .06f,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        foreach (RaycastHit hit in hits)
        {
            Collider shape = hit.collider;
            if (hit.distance >= distance || hit.normal.y < .65f || OwnsHeldShape(shape) ||
                shape.transform.IsChildOf(transform) || contacts.Owns(shape))
                continue;

            if (shape.attachedRigidbody != null && !shape.attachedRigidbody.isKinematic &&
                !contacts.IsHeavy(shape.attachedRigidbody))
                continue;

            GetSetDownPose(hit.point, hit.normal, out Vector3 position, out Quaternion rotation, out Bounds bounds);
            Vector3 grip = position - GripOffset(rotation);
            float reach = Vector3.Distance(claw.parent.parent.position, claw.parent.position)
                + Vector3.Distance(claw.parent.position, claw.position) + GripDepth + MaxForearmExtension;
            if ((grip - claw.parent.parent.position).sqrMagnitude > reach * reach || !PlacementIsClear(position, rotation, bounds))
                continue;

            best = hit;
            distance = hit.distance;
        }
        return best.collider != null;
    }

    private void GetSetDownPose(Vector3 point, Vector3 normal, out Vector3 position, out Quaternion rotation, out Bounds bounds)
    {
        Vector3 forward = Vector3.ProjectOnPlane(originalRotation * Vector3.forward, normal);
        if (forward.sqrMagnitude < .01f)
            forward = Vector3.Cross(originalRotation * Vector3.right, normal);
        rotation = Quaternion.LookRotation(forward, normal);

        Transform item = heldBody.transform;
        Quaternion delta = rotation * Quaternion.Inverse(item.rotation);
        bounds = new Bounds(Vector3.zero, Vector3.zero);
        float bottom = 0f;
        foreach (Collider shape in heldShapes)
        {
            if (shape == null || !shape.enabled || shape.isTrigger || shape.attachedRigidbody != heldBody)
                continue;

            Bounds local = LocalColliderBounds(shape);
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = new Vector3((i & 1) == 0 ? local.min.x : local.max.x,
                    (i & 2) == 0 ? local.min.y : local.max.y, (i & 4) == 0 ? local.min.z : local.max.z);
                Vector3 relative = delta * (shape.transform.TransformPoint(corner) - item.position);
                bottom = Mathf.Min(bottom, Vector3.Dot(relative, normal));
                bounds.Encapsulate(relative);
            }
        }

        position = point - Vector3.ProjectOnPlane(bounds.center, normal) + normal * (.008f - bottom);
    }

    private static Bounds LocalColliderBounds(Collider shape)
    {
        if (shape is BoxCollider box)
            return new Bounds(box.center, box.size);
        if (shape is SphereCollider sphere)
            return new Bounds(sphere.center, Vector3.one * (2f * sphere.radius));
        if (shape is CapsuleCollider capsule)
        {
            Vector3 size = Vector3.one * (2f * capsule.radius);
            size[capsule.direction] = Mathf.Max(size[capsule.direction], capsule.height);
            return new Bounds(capsule.center, size);
        }
        if (shape is MeshCollider mesh && mesh.sharedMesh != null)
            return mesh.sharedMesh.bounds;

        Bounds world = shape.bounds;
        Bounds local = new Bounds(shape.transform.InverseTransformPoint(world.center), Vector3.zero);
        for (int i = 0; i < 8; i++)
        {
            Vector3 corner = new Vector3((i & 1) == 0 ? world.min.x : world.max.x,
                (i & 2) == 0 ? world.min.y : world.max.y, (i & 4) == 0 ? world.min.z : world.max.z);
            local.Encapsulate(shape.transform.InverseTransformPoint(corner));
        }
        return local;
    }

    private bool PlacementIsClear(Vector3 position, Quaternion rotation, Bounds bounds)
    {
        Collider[] nearby = Physics.OverlapBox(position + bounds.center, bounds.extents + Vector3.one * .01f,
            Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        Transform bodyTransform = heldBody.transform;
        Quaternion delta = rotation * Quaternion.Inverse(bodyTransform.rotation);
        foreach (Collider other in nearby)
        {
            if (OwnsHeldShape(other) || clawIgnores.Exists(pair => pair.claw == other))
                continue;

            foreach (Collider shape in heldShapes)
            {
                if (shape == null || !shape.enabled || shape.isTrigger || shape.attachedRigidbody != heldBody)
                    continue;

                Vector3 shapePosition = position + delta * (shape.transform.position - bodyTransform.position);
                Quaternion shapeRotation = delta * shape.transform.rotation;
                if (Physics.ComputePenetration(shape, shapePosition, shapeRotation, other, other.transform.position,
                    other.transform.rotation, out _, out float depth) && depth > .012f)
                    return false;
            }
        }
        return true;
    }

    private void UpdatePlacement()
    {
        if (heldBody == null)
        {
            BeginRecovery();
            return;
        }
        if (support == null || !support.enabled || !support.gameObject.activeInHierarchy)
        {
            ResumeCarry();
            return;
        }

        Vector3 normal = support.transform.TransformDirection(supportLocalNormal);
        if (normal.y < .65f)
        {
            ResumeCarry();
            return;
        }

        GetSetDownPose(support.transform.TransformPoint(supportLocalPoint), normal,
            out Vector3 position, out Quaternion rotation, out Bounds bounds);
        Vector3 finalGrip = position - GripOffset(rotation);
        float progress = Smooth(time / PlaceTime);
        posePoint = Vector3.Lerp(transform.TransformPoint(placementStart), finalGrip, progress);
        poseApproach = -normal;
        poseWeight = Smooth(time / .16f);
        FollowGrip(Quaternion.Slerp(placementStartRotation, rotation, progress));
        if (time < PlaceTime)
            return;

        bool canPlace = (GripPoint - finalGrip).sqrMagnitude <= PositionTolerance * PositionTolerance &&
            PlacementIsClear(position, rotation, bounds);
        if (canPlace)
            Release(Vector3.zero, true, position, rotation);
        else if (time >= PlaceTime + PlaceSettleTime)
            ResumeCarry();
    }

    private void Release(Vector3 velocity, bool place = false, Vector3 position = default, Quaternion rotation = default)
    {
        if (heldBody != null)
        {
            heldBody.position = place ? position : heldBody.transform.position;
            heldBody.rotation = place ? rotation : heldBody.transform.rotation;
            heldBody.isKinematic = false;
            heldBody.useGravity = originalGravity;
            heldBody.detectCollisions = originalDetectCollisions;
            heldBody.interpolation = originalInterpolation;
            heldBody.linearVelocity = velocity;
            heldBody.angularVelocity = Vector3.zero;
            heldBody.WakeUp();
        }

        heldBody = null;
        heldShapes = null;
        support = null;
        BeginRecovery();
    }

    internal void EmptyClawForBlade()
    {
        if (heldBody != null)
            Release(controller != null ? controller.velocity : Vector3.zero);
        else if (target != null)
            BeginRecovery();

        ClearHighlight();
        poseWeight = 0f;
        state = State.Idle;
    }

    internal bool OwnsHeldShape(Collider shape)
        => heldBody != null && shape != null && shape.attachedRigidbody == heldBody;

    private void BeginRecovery()
    {
        RestoreClawContacts();
        target = null;
        recoveryPoint = transform.InverseTransformPoint(posePoint);
        recoveryApproach = transform.InverseTransformDirection(poseApproach);
        recoveryWeight = poseWeight;
        ChangeState(State.Recovering);
    }

    private void ChangeState(State next)
    {
        state = next;
        time = 0f;
    }

    private static float Smooth(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    private static bool ClickedInterface()
    {
        EventSystem system = EventSystem.current;
        return Cursor.lockState != CursorLockMode.Locked && system != null && system.IsPointerOverGameObject();
    }

    private void OnDisable()
    {
        ClearHighlight();
        RestoreThrowContacts();
        Release(controller != null ? controller.velocity : Vector3.zero);
        state = State.Idle;
        poseWeight = 0f;
        jawAngle = 0f;
        if (leftJaw != null)
            leftJaw.localRotation = leftRest;
        if (rightJaw != null)
            rightJaw.localRotation = rightRest;
    }
}
