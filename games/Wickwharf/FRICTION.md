# Making Wickwharf

Counts recorded during authoring. A lookup is one focused document or generated-template reading pass, or one CLI query for discovery. Routine builds, checks and replay runs do not count as lookups. A retry is a correction after a failed attempt in that stage. Engine reads count implementation sources consulted to build the game. The generated SKYWAY project is part of the public kit.

| Stage | Retries | Document or template lookups | CLI lookups | Engine reads |
|---|---:|---:|---:|---:|
| Brief | 0 | 2 | 0 | 0 |
| Setup | 0 | 6 | 4 | 0 |
| Models | 0 | 2 | 2 | 0 |
| Rules | 3 | 0 | 8 | 0 |
| Checks | 3 | 2 | 8 | 0 |
| View | 2 | 0 | 2 | 0 |
| Window | 2 | 2 | 3 | 0 |

## Notes

- The generated guide led to the public API browser. The spelling in C# is [AssetReference], but the query needs AssetReferenceAttribute. The drive guide mentions input --keys without an argument. The command needed a value, so I used input --keys Pad.A.
- The first host build needed Engine.Core for Recording. A generated project's Windows-only SKYWAY view uses the flight types. The game project excludes those two legacy hosts and retains the original SDL DLLs on both desktops.
- Before rendering, frame3d found 38 foam streaks outside the view, nine behind the pier and two hidden posts. Only decoration was affected. All four lanterns had at least 1,749 pixels. The boot and flipper groups are separate from the coat.
- Two types share the name SceneProfile. The API query needed Engine.Models.SceneProfile<TGame>. FramePixels.DrawCalls is the 2D batch count. Use the model primitive inventory and number of scene instances to count the submitted 3D primitives separately.
- On the first PNGs the hat hid most of the eyes, and the win screen used a plural after one hit. I moved the brim back, lifted the face and adjusted the result text. Alpha holes in the fern and the held lamp's long shadow are only visible in the render.
- The first display-free audit finished the rules checks, then needed SDL_VIDEO_DRIVER=offscreen to create the Vulkan device. The CLI reported the JSON field and entity but omitted the scene filename in validation errors. The game host now adds the basename to the original error JSON.
- The SDL host expects a restart binding even when the game handles another round with its action key. Omitting it produced Unknown button. An empty binding also failed. R and Pad.Y now provide the host action.
- The PNG during lowering revealed the old path crossing the keeper's cap. The lantern now travels in an arc to one of four separate slots flanking the pad.
- The frame query needs a fresh model load and CPU visibility pass for each tick. I sampled at one-second intervals and added action, turn, stun and lowering ticks. The image check decodes the engine's unfiltered RGBA8 output to separate pixel differences from PNG compression.
