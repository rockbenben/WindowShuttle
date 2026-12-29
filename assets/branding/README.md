# WindowShuttle branding

The contrasting yellow primary monitor and blue active monitor are deliberately different sizes; the overlap distinguishes this from two identical stacked windows. The dark ground preserves their contrast on light and dark taskbars. Avoid interior detail (reads as a minus sign), equal/side-by-side screens (look like stacked windows or leave the square sparse), tilted cards, and eye-shaped shuttle marks.

`windowshuttle.svg` is the editable master; `icon-frames/16.svg`, `20.svg`, `24.svg`, and `32.svg` are native small-size artwork. Generate committed Windows assets using HTML Shot 1.4.1+ (from the repository root; `$skill` is its installed path):

```powershell
$out = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
New-Item -ItemType Directory -Path $out | Out-Null
node "$skill/icons.mjs" assets/branding/windowshuttle.svg $out --preset electron --only ico --offline `
  --ico-frame 16=assets/branding/icon-frames/16.svg --ico-frame 20=assets/branding/icon-frames/20.svg `
  --ico-frame 24=assets/branding/icon-frames/24.svg --ico-frame 32=assets/branding/icon-frames/32.svg `
  --ico-frame 40=assets/branding/windowshuttle.svg --ico-frame 48=assets/branding/windowshuttle.svg `
  --ico-frame 64=assets/branding/windowshuttle.svg --ico-frame 128=assets/branding/windowshuttle.svg `
  --ico-frame 256=assets/branding/windowshuttle.svg
node "$skill/inspect.mjs" --icon --ico-sizes 16,20,24,32,40,48,64,128,256 "$out/icon.ico"
node "$skill/render.mjs" assets/branding/windowshuttle.svg "$out/logo-256.png" --width 256 --height 256 --transparent --offline
```

Review actual-size light/dark frames before copying `icon.ico` as `windowshuttle.ico` and `logo-256.png` to this directory. Normal builds consume the committed files; no image tooling is required. If the master artwork changes, `python tools/branding/make_branding.py` redraws only the product-specific monitor-map social card and uses the committed master PNG.
