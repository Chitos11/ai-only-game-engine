See the [general engine roadmap](general-engine-roadmap.md) for the overall goals and plan.

# Windows engine milestones

Each milestone runs on the development branch before the same commit is promoted to main. The existing issue review process is separate.

| Stage | Acceptance test |
| --- | --- |
| Agent tools | Implemented in `describe`, `verify`, `report` and versioned save slots. |
| 2D gameplay | Implemented in the 2D camera, tile map, sprite clip and box and circle bodies. |
| Windows presentation | Sprite drawing, UI, viewport mapping, WAV playback, input recording and PNG capture are available. |
| 2D v1.0.0 | [2D milestone](https://github.com/Chitos11/ai-only-game-engine/tree/7adcbb3d5a5e92b896b5779010b88f5b841b8638) includes two finished games and three standalone templates. |
| Basic 3D v1.1.0 | [SKYWAY](3d.md) exercises depth-tested triangles, a perspective camera, kinematic box collisions and sphere triggers. Package checks cover three games and four standalone templates. |
| 3D performance v1.1.1 | SIMD rasterization falls back to scalar code. SKYWAY skips back faces. Tests cover winding, clipping, occlusion and widths that need a scalar remainder. |
| Windows shaders v1.2.0 | SKYWAY runs editable HLSL on Direct3D 11 hardware or WARP. The SDK tests both shader variants and diagnostics. Recorded play preserves inputs after a managed failure. |
