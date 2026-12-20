using UnityEngine;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(-90)]
[DisallowMultipleComponent]
public sealed class MechanicalSpiderCameraFollow : MonoBehaviour
{
    [SerializeField] private Transform target;
    [SerializeField, Min(0.01f)] private float degreesPerPixel = 0.18f;
    [SerializeField, Min(1f)] private float orbitResponse = 16f;
    [SerializeField, Min(1f)] private float surfaceTurnResponse = 9f;
    [SerializeField, Min(1f)] private float maximumDistanceMultiplier = 5f;
    [SerializeField, Min(0.01f)] private float zoomSpeedPerNotch = 1.8f;
    [SerializeField, Min(0.01f)] private float zoomStopTime = 0.30f;
    [SerializeField, Range(-35f, 70f)] private float minimumPitch = -12f;
    [SerializeField, Range(20f, 85f)] private float maximumPitch = 72f;

    private float radius, baseRadius, pivotHeight;
    private float logarithmicZoom, zoomSpeedOnInput, timeSinceScroll;
    private float yaw, pitch, desiredYaw, desiredPitch;
    private Quaternion surfaceFrame = Quaternion.identity;
    private Quaternion displayedFrame = Quaternion.identity;
    private readonly RaycastHit[] obstructionHits = new RaycastHit[16];
    private Camera orbitCamera;
    private float baseFieldOfView;
    private MechanicalSpiderLocomotion locomotion;
    private MechanicalSpiderContacts contactPhysics;
    private CursorLockMode savedLock;
    private bool savedVisibility, dragging;

    private void Awake()
    {
        if (target == null)
        {
            enabled = false;
            return;
        }

        orbitCamera = GetComponent<Camera>();
        if (orbitCamera != null)
            baseFieldOfView = orbitCamera.fieldOfView;

        locomotion = target.GetComponent<MechanicalSpiderLocomotion>();
        contactPhysics = target.GetComponent<MechanicalSpiderContacts>();

        Vector3 aim = transform.forward;
        Vector3 planarAim = Vector3.ProjectOnPlane(aim, Vector3.up);
        Vector3 offset = target.position - transform.position;
        radius = Mathf.Max(0.1f, Vector3.Dot(offset, planarAim.normalized) / Mathf.Max(0.01f, planarAim.magnitude));
        baseRadius = radius;
        pivotHeight = (transform.position + aim * radius - target.position).y;
        Vector3 angles = transform.eulerAngles;
        desiredYaw = yaw = angles.y;
        desiredPitch = pitch = Mathf.DeltaAngle(0f, angles.x);
    }

    private void Update()
    {
        Mouse mouse = Mouse.current;
        bool rightHeld = mouse != null && mouse.rightButton.isPressed;
        if (rightHeld && !dragging)
        {
            dragging = true;
            savedLock = Cursor.lockState;
            savedVisibility = Cursor.visible;
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
        }
        else if (!rightHeld)
        {
            EndDrag();
        }

        if (rightHeld)
        {
            Vector2 delta = mouse.delta.ReadValue();
            desiredYaw = Mathf.Repeat(desiredYaw + delta.x * degreesPerPixel, 360f);
            desiredPitch = Mathf.Clamp(desiredPitch - delta.y * degreesPerPixel, minimumPitch, maximumPitch);
        }

        float dt = Time.unscaledDeltaTime;
        float wheel = mouse == null ? 0f : mouse.scroll.ReadValue().y;
        if (InputSystem.settings.scrollDeltaBehavior == InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange &&
            (Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.WindowsPlayer))
        {
            wheel /= 120f;
        }

        UpdateZoom(wheel, dt);
        float smoothing = 1f - Mathf.Exp(-orbitResponse * dt);
        yaw = Mathf.LerpAngle(yaw, desiredYaw, smoothing);
        pitch = Mathf.Lerp(pitch, desiredPitch, smoothing);
    }

    private void UpdateZoom(float wheel, float dt)
    {
        float speedBefore = ZoomSpeed();
        if (Mathf.Abs(wheel) > 0.001f)
        {
            float impulse = -wheel * zoomSpeedPerNotch;
            if (speedBefore * impulse < 0f)
            {
                StopZoom();
                return;
            }

            zoomSpeedOnInput = speedBefore + impulse;
            timeSinceScroll = 0f;
            speedBefore = zoomSpeedOnInput;
        }

        if (zoomSpeedOnInput == 0f || dt <= 0f)
            return;

        // Integrate a linear glide only over its remaining time, including a
        // frame that crosses the exact stopping point.
        float travelTime = Mathf.Min(dt, zoomStopTime - timeSinceScroll);
        timeSinceScroll += travelTime;
        float limit = Mathf.Log(maximumDistanceMultiplier);
        logarithmicZoom = Mathf.Clamp(logarithmicZoom + (speedBefore + ZoomSpeed()) * 0.5f * travelTime, 0f, limit);
        radius = baseRadius * Mathf.Exp(logarithmicZoom);

        if (timeSinceScroll >= zoomStopTime || logarithmicZoom <= 0f || logarithmicZoom >= limit)
            StopZoom();
    }

    private float ZoomSpeed() => zoomSpeedOnInput * Mathf.Clamp01(1f - timeSinceScroll / zoomStopTime);

    private void StopZoom()
    {
        zoomSpeedOnInput = 0f;
        timeSinceScroll = 0f;
    }

    internal Vector3 MovementHeading(Vector3 up)
        => FrameOnSurface(up) * (Quaternion.Euler(0f, yaw, 0f) * Vector3.forward);

    private Quaternion FrameOnSurface(Vector3 up)
    {
        Vector3 previousUp = surfaceFrame * Vector3.up;
        Quaternion bend = Vector3.Dot(previousUp, up) < -.9999f
            ? Quaternion.FromToRotation(-previousUp, up) * Quaternion.AngleAxis(180f, surfaceFrame * Vector3.right)
            : Quaternion.FromToRotation(previousUp, up);
        return bend * surfaceFrame;
    }

    private void LateUpdate()
    {
        if (target == null)
            return;

        Vector3 up = locomotion == null ? Vector3.up : locomotion.CameraSurfaceUp;
        surfaceFrame = FrameOnSurface(up);
        float smoothing = 1f - Mathf.Exp(-surfaceTurnResponse * Time.unscaledDeltaTime);
        displayedFrame = Quaternion.Slerp(displayedFrame, surfaceFrame, smoothing);
        Quaternion orbit = displayedFrame * Quaternion.Euler(pitch, yaw, 0f);
        Vector3 direction = orbit * Vector3.back;
        Vector3 pivot = target.position + up * pivotHeight;
        float distance = GetClearDistance(pivot, direction, out Vector3 obstructionNormal);

        // When the planned view looks through the climbing surface, keep the
        // tangent of the orbit and place the camera on the spider's side.
        if (up.y < .90f && distance < radius * .65f && Vector3.Dot(up, obstructionNormal) > .70f)
        {
            Vector3 side = Vector3.ProjectOnPlane(direction, obstructionNormal);
            Vector3 alternate = (side + obstructionNormal * .62f).normalized;
            float alternateDistance = GetClearDistance(pivot, alternate, out _);
            if (alternateDistance > distance)
            {
                distance = alternateDistance;
                direction = alternate;
                orbit = Quaternion.LookRotation(-alternate, displayedFrame * Vector3.up);
            }
        }

        transform.SetPositionAndRotation(pivot + direction * distance, orbit);
        UpdateObstructedFraming(up, distance);
    }

    private void UpdateObstructedFraming(Vector3 up, float distance)
    {
        if (orbitCamera == null || orbitCamera.orthographic)
            return;

        float wall = Mathf.InverseLerp(.98f, .78f, up.y);
        float halfAngle = Mathf.Tan(baseFieldOfView * .5f * Mathf.Deg2Rad);
        float widened = 2f * Mathf.Atan(halfAngle * radius / Mathf.Max(.1f, distance)) * Mathf.Rad2Deg;
        float desired = Mathf.Lerp(baseFieldOfView, Mathf.Clamp(widened, baseFieldOfView, 105f), wall);
        float response = desired > orbitCamera.fieldOfView ? 19f : 9f;
        orbitCamera.fieldOfView = Mathf.Lerp(orbitCamera.fieldOfView, desired, 1f - Mathf.Exp(-response * Time.unscaledDeltaTime));
    }

    private float GetClearDistance(Vector3 pivot, Vector3 direction, out Vector3 obstructionNormal)
    {
        int count = Physics.SphereCastNonAlloc(pivot, .16f, direction, obstructionHits, radius,
            Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        float distance = radius;
        obstructionNormal = Vector3.zero;
        for (int i = 0; i < count; i++)
        {
            RaycastHit hit = obstructionHits[i];
            if (hit.distance >= distance || hit.collider.transform.IsChildOf(target) ||
                (contactPhysics != null && contactPhysics.Owns(hit.collider)) ||
                (hit.rigidbody != null && !hit.rigidbody.isKinematic &&
                    (contactPhysics == null || !contactPhysics.IsHeavy(hit.rigidbody))))
                continue;

            distance = Mathf.Max(.05f, hit.distance - .06f);
            obstructionNormal = hit.normal;
        }
        return distance;
    }

    private void OnApplicationFocus(bool focused)
    {
        if (!focused)
        {
            EndDrag();
            StopZoom();
        }
    }

    private void OnDisable()
    {
        EndDrag();
        StopZoom();
    }

    private void EndDrag()
    {
        if (!dragging)
            return;
        dragging = false;
        Cursor.lockState = savedLock;
        Cursor.visible = savedVisibility;
    }
}
