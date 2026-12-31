# Offline layer render

Use Python 3.10+ on Linux with [Pillow 13.0.0](requirements.txt). This optional local tool renders a still or a short, linearly animated PNG from approved PNG layers. Keep the scene and its layers together in a private directory outside your artifact. Review each still and its rights before recording its SHA-256. Review and approve the resulting scene file separately. A digest pins bytes and cannot establish ownership.

```json
{
  "size": [640, 360],
  "frames": 20,
  "ms": 100,
  "layers": [
    { "file": "cloud.png", "sha256": "replace-with-approved-png-sha256", "from": [0, 50], "to": [120, 50] }
  ]
}
```

Use one frame for stills. The layers are listed from back to front. Coordinates specify the top left in pixels. The first frame is the poster. Each subsequent frame advances toward the final position. Frame duration is in milliseconds.

```sh
python3 -I tools/visual/render.py private/scene.json --approve "$REVIEWED_SCENE_SHA256" --out rendered
python3 -I tools/visual/test_render.py
node tools/visual/check.mjs
```

The output directory must be new. Import only the approved flattened poster, thumbnail or animation into Studio. Keep source layers private. For motion, provide a pause control and display the still when reduced motion is requested. The browser check uses the existing test/e2e Playwright install.

Limits include eight 4 MiB PNG stills, 2048 pixels per input side, 1280 per output side, 30 frames and 12 million total output pixels. The CLI caps CPU time, address space and file size. It rejects SVG and external references. Edit the bundled gallery and orbital SVGs directly as text. Never run this local tool as a service for arbitrary uploads.
