# Windows engine milestones

Each milestone runs on the development branch before the same commit is promoted to main. The existing issue review process is separate.

| Stage | Acceptance test |
| --- | --- |
| Agent tools | Implemented in `describe`, `verify`, `report` and versioned save slots. |
| 2D gameplay | Implemented in the 2D camera, tile map, sprite clip and box and circle bodies. |
| Windows presentation | Sprite drawing, UI, viewport mapping, WAV playback, input recording and PNG capture are available. |
| 2D v1.0 | Package verification runs two games, creates independent projects from all three templates and verifies the resulting builds. |
| Basic 3D | Render depth-tested meshes with a perspective camera, test collisions, and publish a playable 3D sample with replay checks. |
