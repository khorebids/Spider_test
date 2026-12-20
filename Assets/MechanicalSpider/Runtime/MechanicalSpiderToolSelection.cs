using System;
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
public sealed class MechanicalSpiderToolSelection : MonoBehaviour
{
    public enum Tool { Drill, Claw, Blade, Scythe, RocketSalvo, Laser, Flamethrower, Lightning, Gravity }

    public const int SlotCount = (int)Tool.Gravity + 1;

    private static readonly Key[] NumberKeys =
    {
        Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5,
        Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9
    };

    private static readonly Key[] NumpadKeys =
    {
        Key.Numpad1, Key.Numpad2, Key.Numpad3, Key.Numpad4, Key.Numpad5,
        Key.Numpad6, Key.Numpad7, Key.Numpad8, Key.Numpad9
    };

    [SerializeField] private Transform drill;
    [SerializeField] private Transform claw;
    [SerializeField] private Tool selected = Tool.Drill;

    public event Action<Tool> Changed;
    public Tool Selected => selected;

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (keyboard == null)
            return;

        for (int i = 0; i < SlotCount; i++)
        {
            if (keyboard[NumberKeys[i]].wasPressedThisFrame || keyboard[NumpadKeys[i]].wasPressedThisFrame)
            {
                Select((Tool)i);
                return;
            }
        }

        int direction = (keyboard.eKey.wasPressedThisFrame ? 1 : 0) - (keyboard.qKey.wasPressedThisFrame ? 1 : 0);
        if (direction != 0)
            Select((Tool)(((int)selected + direction + SlotCount) % SlotCount));
    }

    public void Select(Tool tool)
    {
        int slot = (int)tool;
        if (slot < 0 || slot >= SlotCount || selected == tool)
            return;

        if ((tool == Tool.Drill && drill == null) || (tool == Tool.Claw && claw == null))
            return;

        selected = tool;
        Changed?.Invoke(selected);
    }
}
