# SoftBodySnake apple asset

Prepared in Blender 5.2 LTS from the downloaded Blendkit
`Apple (Photorealistic, Optimized)` scan by
`tools/blender/prepare_downloaded_apple.py`.

- `apple_model.blend` — clean editable gameplay asset.
- `apple_model.fbx` — Unity-oriented export.
- `apple_model.glb` — portable PBR export.
- `apple_preview.blend` — preview lighting and cameras.
- `textures/apple_albedo_red.png` — red albedo remapped from the packed scan.
- `renders/apple_downloaded_v2_hero.png` — three-quarter material check.
- `renders/apple_downloaded_v2_game.png` — top game-camera check.
- `renders/apple_downloaded_v2_game_scale.png` — silhouette check at gameplay size.

The original downloaded `.blend` remains unchanged. The runtime asset uses the
scan's smooth 1,824-face body and normal map, an opaque waxy red PBR material,
and separate stem and leaf meshes. The stem attachment is derived from the
actual geometric dimple rather than the bounding-box center.
