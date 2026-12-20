using UnityEngine;

[ExecuteAlways]
[DisallowMultipleComponent]
[RequireComponent(typeof(MeshRenderer))]
public sealed class MechanicalSpiderStatusDisplay : MonoBehaviour
{
    private static readonly int EnergyId = Shader.PropertyToID("_Energy");
    private static readonly int HealthId = Shader.PropertyToID("_Health");
    private static readonly int AmmoId = Shader.PropertyToID("_Ammo");

    [SerializeField, Range(0f, 1f)] private float energy = 1f;
    [SerializeField, Range(0f, 1f)] private float health = .875f;
    [SerializeField, Range(0f, 1f)] private float ammo = .625f;

    private MeshRenderer screen;
    private MaterialPropertyBlock properties;
    private bool refresh;

    private void OnEnable() => ApplyLevels();

    private void OnValidate() => refresh = true;

    private void Update()
    {
        if (refresh)
            ApplyLevels();
    }

    public void SetLevels(float energy, float health, float ammo)
    {
        this.energy = Mathf.Clamp01(energy);
        this.health = Mathf.Clamp01(health);
        this.ammo = Mathf.Clamp01(ammo);
        ApplyLevels();
    }

    public void SetEnergy(float value)
    {
        value = Mathf.Clamp01(value);
        if (energy == value)
            return;

        energy = value;
        ApplyLevels();
    }

    private void ApplyLevels()
    {
        if (screen == null)
            screen = GetComponent<MeshRenderer>();
        properties ??= new MaterialPropertyBlock();
        screen.GetPropertyBlock(properties);
        properties.SetFloat(EnergyId, energy);
        properties.SetFloat(HealthId, health);
        properties.SetFloat(AmmoId, ammo);
        screen.SetPropertyBlock(properties);
        refresh = false;
    }
}
