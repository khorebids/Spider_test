using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

[DefaultExecutionOrder(55)]
[DisallowMultipleComponent]
[RequireComponent(typeof(MechanicalSpiderToolSelection))]
public sealed class MechanicalSpiderBlade : MonoBehaviour
{
    [SerializeField] private Transform wrist;
    [SerializeField] private MeshRenderer clawPalm;
    [SerializeField] private Transform clawLeftJaw;
    [SerializeField] private Transform clawRightJaw;
    [SerializeField] private Transform housing;
    [SerializeField] private Transform mainBlade;
    [SerializeField] private Transform foldingTip;
    [SerializeField] private Material sweepMaterial;
    [SerializeField] private Texture2D icon;

    [SerializeField, Min(.05f)] private float windupTime = .27f;
    [SerializeField, Min(.05f)] private float cutTime = .21f;
    [SerializeField, Min(.05f)] private float recoveryTime = .31f;

    private enum Stroke { Idle, Windup, Cut, Recovery }

    private const float TrailLifetime = .25f;
    private const float TrailSampleInterval = .006f;
    private const int TrailCapacity = 32;
    private const float SweepRadius = .085f;
    private const float GripDepth = MechanicalSpiderGrabber.GripDepth;

    private struct Sample
    {
        public Vector3 heel, tip;
        public float timestamp;
    }

    private MechanicalSpiderToolSelection selection;
    private MechanicalSpiderGrabber grabber;
    private MechanicalSpiderContacts contacts;
    private bool equipped, nextLeftToRight = true;
    private Stroke stroke;
    private float strokeTime, startSide, weight, lastTrailSample;
    private Vector3 wristLocal, axisLocal, planeLocal;
    private Mesh trail;
    private readonly Sample[] samples = new Sample[TrailCapacity];
    private int firstSample, sampleCount;
    private readonly List<Vector3> vertices = new(TrailCapacity * 2);
    private readonly List<Vector2> uvs = new(TrailCapacity * 2);
    private readonly List<Color32> colors = new(TrailCapacity * 2);
    private readonly List<int> triangles = new((TrailCapacity - 1) * 6);
    private readonly Collider[] sweepOverlaps = new Collider[24];
    private readonly RaycastHit[] sweepHits = new RaycastHit[24];
    private readonly HashSet<Rigidbody> struck = new();

    internal bool IsEquipped => equipped;
    internal float PoseWeight => weight;
    internal Vector3 PoseApproach => transform.TransformDirection(axisLocal);
    internal Vector3 PosePoint => transform.TransformPoint(wristLocal) + PoseApproach * GripDepth;
    internal Vector3 PosePlane => transform.TransformDirection(planeLocal);
    internal Transform Housing => housing;
    internal Transform MainBlade => mainBlade;
    internal Transform FoldingTip => foldingTip;
    internal Texture2D Icon => icon;

    private void Awake()
    {
        selection = GetComponent<MechanicalSpiderToolSelection>();
        grabber = GetComponent<MechanicalSpiderGrabber>();
        contacts = GetComponent<MechanicalSpiderContacts>();
        if (wrist == null || clawPalm == null || clawLeftJaw == null || clawRightJaw == null ||
            housing == null || mainBlade == null || foldingTip == null)
        {
            enabled = false;
            return;
        }

        trail = new Mesh { name = "Spider Blade Sweep", hideFlags = HideFlags.HideAndDontSave };
        trail.MarkDynamic();
    }

    private void OnEnable()
    {
        selection.Changed += ChangeTool;
        ChangeTool(selection.Selected);
    }

    private void Start() => SetMount(equipped);

    private void ChangeTool(MechanicalSpiderToolSelection.Tool selected)
    {
        bool active = selected == MechanicalSpiderToolSelection.Tool.Blade;
        if (active == equipped)
            return;

        if (active && grabber != null)
            grabber.EmptyClawForBlade();

        equipped = active;
        stroke = Stroke.Idle;
        strokeTime = 0f;
        weight = 0f;
        firstSample = sampleCount = 0;
        struck.Clear();
        Deploy(0f);
        SetMount(active);
    }

    private void SetMount(bool active)
    {
        if (housing == null)
            return;

        housing.gameObject.SetActive(active);
        clawPalm.enabled = !active;
        clawLeftJaw.gameObject.SetActive(!active);
        clawRightJaw.gameObject.SetActive(!active);
        if (contacts != null && contacts.TryGetPoseProxy(wrist, out Collider shape, out _, out _))
            shape.enabled = !active;
    }

    private void LateUpdate()
    {
        if (equipped && Mouse.current?.leftButton.wasPressedThisFrame == true && stroke == Stroke.Idle &&
            (Cursor.lockState == CursorLockMode.Locked || EventSystem.current == null ||
                !EventSystem.current.IsPointerOverGameObject()))
            BeginStroke();

        RenderSweep();
    }

    private void BeginStroke()
    {
        startSide = nextLeftToRight ? 1f : -1f;
        stroke = Stroke.Windup;
        strokeTime = 0f;
        lastTrailSample = -TrailSampleInterval;
        firstSample = sampleCount = 0;
        struck.Clear();
    }

    internal void Advance(float dt)
    {
        if (!equipped || stroke == Stroke.Idle)
            return;

        strokeTime += dt;
        if (stroke == Stroke.Windup && strokeTime >= windupTime)
        {
            strokeTime -= windupTime;
            stroke = Stroke.Cut;
            nextLeftToRight = !nextLeftToRight;
        }
        else if (stroke == Stroke.Cut && strokeTime >= cutTime)
        {
            strokeTime -= cutTime;
            stroke = Stroke.Recovery;
        }
        else if (stroke == Stroke.Recovery && strokeTime >= recoveryTime)
        {
            stroke = Stroke.Idle;
            weight = 0f;
            Deploy(0f);
            return;
        }

        float cut = 0f;
        float opening = 1f;
        if (stroke == Stroke.Windup)
        {
            weight = Smooth(strokeTime / windupTime);
            opening = weight;
        }
        else if (stroke == Stroke.Cut)
        {
            weight = 1f;
            cut = Smooth(strokeTime / cutTime);
        }
        else
        {
            cut = 1f;
            weight = 1f - Smooth(strokeTime / recoveryTime);
            opening = 1f - Smooth((strokeTime / recoveryTime - .12f) / .88f);
        }

        Vector3 start = new(startSide * .72f, 1.60f, -1.03f);
        Vector3 middle = new(-.09f, 1.24f, -1.67f);
        Vector3 end = new(-startSide * .75f, .91f, -1.43f);
        wristLocal = Vector3.Lerp(Vector3.Lerp(start, middle, cut), Vector3.Lerp(middle, end, cut), cut);

        Vector3 raised = new(startSide * .47f, .87f, -.31f);
        Vector3 forward = new(0f, .12f, -1f);
        Vector3 lowered = new(-startSide * .51f, -.27f, -.83f);
        axisLocal = cut < .5f
            ? Vector3.Slerp(raised.normalized, forward.normalized, cut * 2f)
            : Vector3.Slerp(forward.normalized, lowered.normalized, cut * 2f - 1f);
        Vector3 downAcross = new(-startSide * .80f, -.85f, -.12f);
        planeLocal = Vector3.Cross(axisLocal, downAcross).normalized;
        Deploy(opening);
    }

    private void Deploy(float value)
    {
        mainBlade.localRotation = Quaternion.AngleAxis(Mathf.Lerp(147f, 0f, value), Vector3.right);
        foldingTip.localRotation = Quaternion.AngleAxis(Mathf.Lerp(163f, 0f, Smooth((value - .22f) / .78f)), Vector3.right);
    }

    internal void CapturePose()
    {
        if (!equipped || stroke != Stroke.Cut || strokeTime - lastTrailSample < TrailSampleInterval)
            return;

        Vector3 tip = foldingTip.TransformPoint(new Vector3(-.012f, -.744f, 0f));
        Vector3 heel = mainBlade.TransformPoint(new Vector3(.02f, -.29f, 0f));
        Vector3 movement = Vector3.zero;
        if (sampleCount > 0)
        {
            Vector3 previousTip = samples[(firstSample + sampleCount - 1) % TrailCapacity].tip;
            movement = tip - previousTip;
            if (movement.sqrMagnitude < .0016f)
                return;
        }

        if (sampleCount == TrailCapacity)
        {
            firstSample = (firstSample + 1) % TrailCapacity;
            sampleCount--;
        }
        samples[(firstSample + sampleCount) % TrailCapacity] = new Sample { heel = heel, tip = tip, timestamp = Time.time };
        sampleCount++;
        lastTrailSample = strokeTime;
        SweepBodies(heel, tip, movement);
    }

    private void SweepBodies(Vector3 heel, Vector3 tip, Vector3 movement)
    {
        if (contacts == null || movement.sqrMagnitude < .0016f)
            return;

        Vector3 direction = movement.normalized;
        int count = Physics.OverlapCapsuleNonAlloc(heel, tip, SweepRadius, sweepOverlaps,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            PushBody(sweepOverlaps[i], tip, direction);

        count = Physics.SphereCastNonAlloc(tip - movement, SweepRadius, direction, sweepHits,
            movement.magnitude, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        for (int i = 0; i < count; i++)
            PushBody(sweepHits[i].collider, sweepHits[i].point, direction);
    }

    private void PushBody(Collider hit, Vector3 point, Vector3 direction)
    {
        Rigidbody body = hit != null ? hit.attachedRigidbody : null;
        if (body == null || body.isKinematic || hit.transform.IsChildOf(transform) ||
            contacts.Owns(hit) || contacts.IsHeavy(body) || !struck.Add(body))
            return;

        body.AddForceAtPosition((direction + transform.up * .18f) * 3.4f, hit.ClosestPoint(point), ForceMode.VelocityChange);
    }

    private void RenderSweep()
    {
        if (sweepMaterial == null || trail == null)
            return;

        float now = Time.time;
        while (sampleCount > 0 && now - samples[firstSample].timestamp >= TrailLifetime)
        {
            firstSample = (firstSample + 1) % TrailCapacity;
            sampleCount--;
        }

        if (sampleCount < 2)
            return;

        vertices.Clear();
        uvs.Clear();
        colors.Clear();
        triangles.Clear();
        for (int i = 0; i < sampleCount; i++)
        {
            Sample sample = samples[(firstSample + i) % TrailCapacity];
            float age = 1f - Mathf.Clamp01((now - sample.timestamp) / TrailLifetime);
            var color = new Color32(255, 255, 255, (byte)(255f * age));
            vertices.Add(sample.heel);
            vertices.Add(sample.tip);
            uvs.Add(new Vector2(0f, age));
            uvs.Add(new Vector2(1f, age));
            colors.Add(color);
            colors.Add(color);
            if (i == 0)
                continue;

            int end = i * 2;
            triangles.Add(end - 2);
            triangles.Add(end - 1);
            triangles.Add(end);
            triangles.Add(end);
            triangles.Add(end - 1);
            triangles.Add(end + 1);
        }

        trail.Clear(false);
        trail.SetVertices(vertices);
        trail.SetUVs(0, uvs);
        trail.SetColors(colors);
        trail.SetTriangles(triangles, 0);
        var options = new RenderParams(sweepMaterial)
        {
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false,
            worldBounds = trail.bounds
        };
        Graphics.RenderMesh(options, trail, 0, Matrix4x4.identity);
    }

    private static float Smooth(float time)
    {
        float t = Mathf.Clamp01(time);
        return t * t * (3f - 2f * t);
    }

    private void OnDisable()
    {
        if (selection != null)
            selection.Changed -= ChangeTool;
        if (equipped)
            SetMount(false);
        equipped = false;
        stroke = Stroke.Idle;
        weight = 0f;
        firstSample = sampleCount = 0;
    }

    private void OnDestroy()
    {
        if (trail != null)
            Destroy(trail);
    }
}
