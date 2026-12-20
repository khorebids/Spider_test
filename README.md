# Spider Test

A Unity prototype of an articulated mechanical spider with a procedural six-legged gait, wall crawling, momentum-based jumps, and interchangeable front-arm tools.

![Mechanical spider concept render](ArtSource/MechanicalSpider/MechanicalSpider.png)

## Run the prototype

1. Open this repository as a Unity project in Unity Hub with Unity 6.3 LTS (`6000.3.14f1`).
2. Let Unity resolve the packages, then open [`SampleScene.unity`](Assets/Scenes/SampleScene.unity) and enter Play Mode.

## Controls

| Input | Action |
| --- | --- |
| **WASD** | Walk on floors and climbable surfaces |
| **Shift** | Sprint while energy is available |
| **Space** | Jump, with optional direction from WASD |
| **Right mouse button + move** | Orbit the camera |
| **Mouse wheel** | Zoom |
| **1–9** or **Q / E** | Select or cycle tool slots |
| **2 + left click** | Grab a light object or throw the object already held |
| **F** with the claw selected | Set the held object down on a reachable surface |
| **3 + left click** | Unfold the blade and swing, alternating sweep direction |

The target reticle projects onto scene geometry. The spider carries a rear display with an energy ring and separate health and ammo indicators. Arena surfaces use a world-space triplanar material.

The Blender source is in [`ArtSource/MechanicalSpider`](ArtSource/MechanicalSpider). The Unity model, prefab, tool art, shaders, and runtime scripts are in [`Assets/MechanicalSpider`](Assets/MechanicalSpider).
