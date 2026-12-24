# Windows engine milestones

Each milestone runs on the development branch before the same commit is promoted to main. The existing issue review process is separate.

| Stage | Acceptance test |
| --- | --- |
| Agent tools | Discover data formats, verify multiple ticks in one pass, detect a wrong result and reject incompatible saves. |
| 2D gameplay | Resolve rectangular contacts, move and zoom a camera, animate sprites, and verify level data without opening a window. |
| Windows presentation | Load sprites, draw UI, map input through the viewport, play optional sound effects, and produce an offscreen frame. |
| 2D v1.0 | Create and publish projects outside the source tree. Run two games, test winning and losing paths, verify persistence and inspect captures. |
| Basic 3D | Render depth-tested meshes with a perspective camera, test collisions, and publish a playable 3D sample with replay checks. |
