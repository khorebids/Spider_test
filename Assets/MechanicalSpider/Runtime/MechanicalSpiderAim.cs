using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

[DefaultExecutionOrder(50)]
[DisallowMultipleComponent]
[RequireComponent(typeof(MechanicalSpiderLocomotion))]
public sealed class MechanicalSpiderAim : MonoBehaviour
{
    private static readonly int CenterId = Shader.PropertyToID("_AimCenter");
    private static readonly int NormalRadiusId = Shader.PropertyToID("_AimNormalRadius");
    private static readonly Color ReticleColor = new(1f, .83f, .80f);
    private static readonly Color ReticleOutline = new(.07f, .02f, .02f, .92f);
    private static readonly Color ReticleDot = new(1f, .25f, .20f);

    [SerializeField] private Material projectionMaterial;

    private Camera view;
    private UniversalAdditionalCameraData depthCamera;
    private CameraOverrideOption previousDepthOption;
    private MechanicalSpiderLocomotion locomotion;
    private MechanicalSpiderContacts contactPhysics;
    private MechanicalSpiderGrabber grabber;
    private RaycastHit aimHit;
    private RaycastHit[] hits = new RaycastHit[24];
    private Mesh quad;
    private MaterialPropertyBlock properties;

    private void Awake()
    {
        useGUILayout = false;
        locomotion = GetComponent<MechanicalSpiderLocomotion>();
        contactPhysics = GetComponent<MechanicalSpiderContacts>();
        grabber = GetComponent<MechanicalSpiderGrabber>();
        if (projectionMaterial == null)
            return;

        quad = new Mesh { name = "Aim Projection Quad", hideFlags = HideFlags.HideAndDontSave };
        quad.vertices = new[]
        {
            new Vector3(-.5f, -.5f, 0f), new Vector3(.5f, -.5f, 0f),
            new Vector3(.5f, .5f, 0f), new Vector3(-.5f, .5f, 0f)
        };
        quad.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        quad.UploadMeshData(true);
        properties = new MaterialPropertyBlock();
    }

    private void LateUpdate()
    {
        if (view == null || !view.isActiveAndEnabled)
            BindCamera(Camera.main);

        if (view == null || !view.isActiveAndEnabled)
        {
            aimHit = default;
            locomotion.SetToolAimTarget(false, default);
            return;
        }

        Ray ray = view.ViewportPointToRay(new Vector3(.5f, .5f, 0f));
        bool hitSurface = TryGetSurface(ray, view.farClipPlane, out aimHit);
        locomotion.SetToolAimTarget(hitSurface, aimHit.point);
        if (hitSurface && quad != null)
            DrawProjection(aimHit);
    }

    private void BindCamera(Camera camera)
    {
        if (view == camera && depthCamera != null)
            return;

        RestoreDepthOption();
        view = camera;
        if (quad != null && view != null && view.TryGetComponent(out depthCamera))
        {
            previousDepthOption = depthCamera.requiresDepthOption;
            depthCamera.requiresDepthOption = CameraOverrideOption.On;
        }
    }

    internal Camera ViewCamera => view;

    internal bool TryGetAimHit(out RaycastHit hit)
    {
        hit = aimHit;
        return isActiveAndEnabled && hit.collider != null;
    }

    private bool TryGetSurface(Ray ray, float distance, out RaycastHit nearest)
    {
        int count = Physics.RaycastNonAlloc(ray, hits, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        while (count == hits.Length)
        {
            // NonAlloc hits are unordered, so an overflowing buffer can omit the closest surface.
            Array.Resize(ref hits, hits.Length * 2);
            count = Physics.RaycastNonAlloc(ray, hits, distance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        }

        nearest = default;
        float closestDistance = float.PositiveInfinity;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = hits[i];
            if (hit.distance >= closestDistance || hit.collider.transform.IsChildOf(transform) ||
                (contactPhysics != null && contactPhysics.Owns(hit.collider)) ||
                (grabber != null && grabber.OwnsHeldShape(hit.collider)))
                continue;

            closestDistance = hit.distance;
            nearest = hit;
        }

        return nearest.collider != null;
    }

    private void DrawProjection(RaycastHit hit)
    {
        float depth = Vector3.Dot(hit.point - view.transform.position, view.transform.forward);
        float radius = Mathf.Clamp(depth * .030f, .16f, .85f);
        float size = radius * 3f;
        properties.SetVector(CenterId, hit.point);
        properties.SetVector(NormalRadiusId, new Vector4(hit.normal.x, hit.normal.y, hit.normal.z, radius));
        var render = new RenderParams(projectionMaterial)
        {
            camera = view,
            worldBounds = new Bounds(hit.point, Vector3.one * size * 1.5f),
            matProps = properties,
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = false
        };
        Graphics.RenderMesh(render, quad, 0,
            Matrix4x4.TRS(hit.point, view.transform.rotation, new Vector3(size, size, 1f)));
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint || view == null || !view.isActiveAndEnabled)
            return;

        Vector2 center = view.pixelRect.center;
        center = new Vector2(Mathf.Round(center.x), Mathf.Round(Screen.height - center.y));
        Color previous = GUI.color;
        DrawStroke(new Rect(center.x - 10f, center.y - 1f, 6f, 2f));
        DrawStroke(new Rect(center.x + 4f, center.y - 1f, 6f, 2f));
        DrawStroke(new Rect(center.x - 1f, center.y - 10f, 2f, 6f));
        DrawStroke(new Rect(center.x - 1f, center.y + 4f, 2f, 6f));
        GUI.color = ReticleDot;
        GUI.DrawTexture(new Rect(center.x - 1f, center.y - 1f, 2f, 2f), Texture2D.whiteTexture);
        GUI.color = previous;
    }

    private static void DrawStroke(Rect rect)
    {
        GUI.color = ReticleOutline;
        GUI.DrawTexture(new Rect(rect.x - 1f, rect.y - 1f, rect.width + 2f, rect.height + 2f), Texture2D.whiteTexture);
        GUI.color = ReticleColor;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
    }

    private void OnDisable()
    {
        RestoreDepthOption();
        view = null;
        aimHit = default;
        if (locomotion != null)
            locomotion.SetToolAimTarget(false, default);
    }

    private void RestoreDepthOption()
    {
        if (depthCamera != null && depthCamera.requiresDepthOption == CameraOverrideOption.On)
            depthCamera.requiresDepthOption = previousDepthOption;
        depthCamera = null;
    }

    private void OnDestroy()
    {
        if (quad != null)
            Destroy(quad);
    }
}
