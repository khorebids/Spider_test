using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Events;

[DisallowMultipleComponent]
[RequireComponent(typeof(CanvasRenderer))]
public sealed class MechanicalSpiderToolPanel : MaskableGraphic
{
    [SerializeField] private MechanicalSpiderToolSelection tools;
    [SerializeField] private Button drillSlot;
    [SerializeField] private Button clawSlot;
    [SerializeField] private Button[] additionalSlots;

    private const int CornerSegments = 7;
    private const int PointsPerContour = 4 * (CornerSegments + 1);
    private static readonly float[] Insets = { -3f, -0.45f, 1.15f, 2.55f, 4.6f, 6.3f };
    private static readonly Color32[] Colors =
    {
        new Color32(255, 64, 5, 0),
        new Color32(255, 83, 9, 84),
        new Color32(255, 145, 30, 255),
        new Color32(255, 185, 65, 252),
        new Color32(255, 94, 12, 72),
        new Color32(255, 60, 4, 0)
    };

    private float selectionTime;
    private readonly UnityAction[] clickHandlers = new UnityAction[MechanicalSpiderToolSelection.SlotCount];

    protected override void OnEnable()
    {
        base.OnEnable();
        if (!Application.isPlaying || tools == null)
            return;

        for (int i = 0; i < clickHandlers.Length; i++)
        {
            Button slot = SlotAt(i);
            if (slot == null)
                continue;

            var tool = (MechanicalSpiderToolSelection.Tool)i;
            clickHandlers[i] = () => tools.Select(tool);
            slot.onClick.AddListener(clickHandlers[i]);
        }
        var blade = tools.GetComponent<MechanicalSpiderBlade>();
        Button bladeSlot = SlotAt((int)MechanicalSpiderToolSelection.Tool.Blade);
        if (blade != null && blade.Icon != null && bladeSlot != null)
        {
            RawImage icon = bladeSlot.GetComponentInChildren<RawImage>(true);
            if (icon != null)
            {
                icon.texture = blade.Icon;
                icon.uvRect = new Rect(0f, 0f, 1f, 1f);
            }
        }

        tools.Changed += ShowSelection;
        ShowSelection(tools.Selected);
    }

    protected override void OnDisable()
    {
        if (tools != null)
            tools.Changed -= ShowSelection;
        for (int i = 0; i < clickHandlers.Length; i++)
        {
            Button slot = SlotAt(i);
            if (slot != null && clickHandlers[i] != null)
                slot.onClick.RemoveListener(clickHandlers[i]);
            clickHandlers[i] = null;
        }
        base.OnDisable();
    }

    private Button SlotAt(int index)
    {
        if (index == 0)
            return drillSlot;
        if (index == 1)
            return clawSlot;
        int additional = index - 2;
        return additionalSlots != null && additional >= 0 && additional < additionalSlots.Length
            ? additionalSlots[additional] : null;
    }

    private void ShowSelection(MechanicalSpiderToolSelection.Tool tool)
    {
        Button slot = SlotAt((int)tool);
        if (slot == null)
            return;

        rectTransform.SetParent(slot.transform, false);
        rectTransform.anchorMin = Vector2.zero;
        rectTransform.anchorMax = Vector2.one;
        rectTransform.offsetMin = Vector2.zero;
        rectTransform.offsetMax = Vector2.zero;
        rectTransform.SetAsLastSibling();
        selectionTime = Time.unscaledTime;
        SetVerticesDirty();
    }

    private void Update()
    {
        float elapsed = Time.unscaledTime - selectionTime;
        float wave = 0.5f + 0.5f * Mathf.Cos(elapsed * (2f * Mathf.PI / 1.3f));
        canvasRenderer.SetAlpha(Mathf.Lerp(0.46f, 1f, wave));
    }

    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        mesh.Clear();
        Rect area = GetPixelAdjustedRect();
        float radius = Mathf.Min(area.width, area.height) * 0.115f;
        if (radius <= Insets[Insets.Length - 1])
            return;

        for (int band = 0; band < Insets.Length; band++)
        {
            float inset = Insets[band];
            float cornerRadius = radius - inset;
            for (int corner = 0; corner < 4; corner++)
            {
                bool right = corner == 0 || corner == 3;
                bool top = corner < 2;
                float x = right ? area.xMax - radius : area.xMin + radius;
                float y = top ? area.yMax - radius : area.yMin + radius;
                for (int step = 0; step <= CornerSegments; step++)
                {
                    float a = (corner + (float)step / CornerSegments) * Mathf.PI * 0.5f;
                    Vector3 p = new Vector3(x + cornerRadius * Mathf.Cos(a), y + cornerRadius * Mathf.Sin(a));
                    mesh.AddVert(p, Colors[band], Vector2.zero);
                }
            }
        }

        for (int band = 0; band < Insets.Length - 1; band++)
        {
            int outer = band * PointsPerContour;
            int inner = outer + PointsPerContour;
            for (int p = 0; p < PointsPerContour; p++)
            {
                int next = (p + 1) % PointsPerContour;
                mesh.AddTriangle(outer + p, inner + p, outer + next);
                mesh.AddTriangle(outer + next, inner + p, inner + next);
            }
        }
    }
}
